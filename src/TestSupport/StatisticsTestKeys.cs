using System.Collections.Concurrent;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.TestSupport;

/// <summary>
/// Facility rows and surrogate keys for Statistics tests. Derived rows store <see cref="StatisticsFacility.Key"/>;
/// database tests attach the facility with <see cref="Facility"/> (the key is generated on save), pure derivation
/// tests use a stable in-memory key from <see cref="FacilityKey"/>.
/// </summary>
public static class StatisticsTestKeys
{
    private static readonly ConcurrentDictionary<Guid, short> Keys = new();
    private static int _next;
    private static int _nextKey;

    /// <summary>A stable key per facility UUID, for tests that never touch a database.</summary>
    public static short FacilityKey(Guid facilityId) =>
        Keys.GetOrAdd(facilityId, _ => (short)Interlocked.Increment(ref _next));

    /// <summary>A fresh item or configuration key, for tests that never touch a database.</summary>
    public static int NextKey() => Interlocked.Increment(ref _nextKey);

    /// <summary>
    /// The facility row for <paramref name="facilityId"/> in <paramref name="storage"/>: the tracked one, the stored one,
    /// or a new tracked one saved with the caller's next <c>SaveChanges</c>.
    /// </summary>
    public static StatisticsFacility Facility(this StatisticsDbContext storage, Guid facilityId)
    {
        var row = storage.Set<StatisticsFacility>().Local.FirstOrDefault(f => f.Id == facilityId)
            ?? storage.Set<StatisticsFacility>().FirstOrDefault(f => f.Id == facilityId);
        if (row is not null) return row;
        row = new StatisticsFacility { Id = facilityId };
        storage.Add(row);
        return row;
    }
}

/// <summary>
/// Lets Statistics tests build entries with <c>Facility = new() { Id = facilityId }</c> (or no facility at all, which
/// means <see cref="Guid.Empty"/>) and save them: before each save, added facility rows with the same UUID collapse
/// onto one tracked or stored row, so the unique facility index holds.
/// </summary>
public sealed class StatisticsFacilityTestInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
{
    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> SavingChanges(
        Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result)
    {
        Deduplicate(eventData.Context);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
        Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Deduplicate(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Deduplicate(Microsoft.EntityFrameworkCore.DbContext? context)
    {
        if (context is null) return;
        var tracker = context.ChangeTracker;
        tracker.DetectChanges();
        // Entries saved without a facility belong to Guid.Empty, as the UUID column's default did.
        foreach (var entry in tracker.Entries<StatisticsEntry>().Where(e =>
                     e.State == Microsoft.EntityFrameworkCore.EntityState.Added && e.Entity.Facility is null && e.Entity.FacilityKey == 0))
            entry.Navigation(nameof(StatisticsEntry.Facility)).CurrentValue = new StatisticsFacility { Id = Guid.Empty };
        tracker.DetectChanges();

        var facilities = tracker.Entries<StatisticsFacility>().ToList();
        foreach (var group in facilities.GroupBy(e => e.Entity.Id))
        {
            var added = group.Where(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Added).ToList();
            if (added.Count == 0) continue;
            var canonical = group.FirstOrDefault(e => e.State != Microsoft.EntityFrameworkCore.EntityState.Added)?.Entity;
            if (canonical is null)
            {
                var stored = Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(
                    context.Set<StatisticsFacility>()).FirstOrDefault(f => f.Id == group.Key);
                if (stored is not null)
                {
                    context.Attach(stored);
                    canonical = stored;
                }
            }
            canonical ??= added[0].Entity;
            var duplicates = added.Where(e => !ReferenceEquals(e.Entity, canonical)).Select(e => e.Entity).ToHashSet();
            if (duplicates.Count == 0) continue;
            foreach (var entry in tracker.Entries<StatisticsEntry>().Where(e => e.Entity.Facility is { } f && duplicates.Contains(f)))
                entry.Navigation(nameof(StatisticsEntry.Facility)).CurrentValue = canonical;
            tracker.DetectChanges();
            foreach (var duplicate in duplicates) context.Entry(duplicate).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
        }
    }
}
