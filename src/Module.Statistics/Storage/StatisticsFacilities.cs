using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Storage;

/// <summary>Facility UUID to <see cref="StatisticsFacility.Key"/> lookups for derived rows.</summary>
public static class StatisticsFacilities
{
    /// <summary>
    /// The keys of <paramref name="facilityIds"/>, adding a row for each facility seen for the first time. On
    /// PostgreSQL concurrent callers converge on one row per facility (<c>ON CONFLICT DO NOTHING</c>); the insert joins
    /// the caller's transaction.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, short>> KeysAsync(StatisticsDbContext storage,
        IEnumerable<Guid> facilityIds, CancellationToken cancellationToken = default)
    {
        var ids = facilityIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, short>();
        var known = await Known(storage, ids, cancellationToken);
        var missing = ids.Where(id => !known.ContainsKey(id)).ToArray();
        if (missing.Length == 0) return known;

        if (storage.Database.IsNpgsql())
        {
            await storage.Database.ExecuteSqlAsync($"""
                INSERT INTO statistics.statistics_facility (id)
                SELECT id FROM unnest({missing}) AS missing(id) ORDER BY id
                ON CONFLICT (id) DO NOTHING
                """, cancellationToken);
        }
        else
        {
            var rows = missing.Select(id => new StatisticsFacility { Id = id }).ToList();
            storage.AddRange(rows);
            await storage.SaveChangesAsync(cancellationToken);
            foreach (var row in rows) storage.Entry(row).State = EntityState.Detached;
        }
        return await Known(storage, ids, cancellationToken);
    }

    private static async Task<Dictionary<Guid, short>> Known(StatisticsDbContext storage, Guid[] ids,
        CancellationToken cancellationToken) =>
        await storage.Set<StatisticsFacility>().AsNoTracking().Where(f => ids.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => f.Key, cancellationToken);
}
