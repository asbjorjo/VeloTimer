using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Stands in for the Facilities visibility snapshot: every facility with Statistics rows has Website in effect unless
/// a test hides it, ends it, or makes Facilities unreachable.
/// </summary>
public sealed class TestFacilityVisibility(TestFacilityVisibilityState state, IServiceProvider services) : IFacilityVisibility
{
    /// <summary>Tags this stand-in's SQL so tests that capture SQL can leave it out.</summary>
    public const string Tag = "test-facility-visibility";

    public async Task<FacilityVisibilitySnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        if (state.Failure is { } failure) throw failure;
        var hidden = state.Hidden.ToHashSet();
        var until = new Dictionary<Guid, DateTimeOffset>(state.WebsiteUntil);
        var facilities = (await FromRowsAsync(cancellationToken)).Concat(state.Known?.Invoke() ?? []);
        return new FacilityVisibilitySnapshot
        {
            Facilities = facilities.Concat(until.Keys).Distinct().Where(facility => !hidden.Contains(facility))
                .Select(facility => new FacilityVisibilityEntry
                {
                    FacilityId = facility, Website = true, Displays = true,
                    WebsiteUntilUtc = until.TryGetValue(facility, out var end) ? end : null,
                    LiveTimingOff = state.LiveTimingOff.ContainsKey(facility),
                    OfficialFromUtc = state.OfficialFrom.TryGetValue(facility, out var official) ? official : null,
                    TimeZone = state.TimeZones.GetValueOrDefault(facility),
                }).ToList()
        };
    }

    private async Task<List<Guid>> FromRowsAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        return (await storage.Set<StatisticsEntry>().TagWith(Tag).Select(entry => entry.Facility.Id).Distinct().ToListAsync(cancellationToken))
            .Concat(await storage.Set<RidingSession>().TagWith(Tag).Select(session => session.FacilityId).Distinct().ToListAsync(cancellationToken))
            .Concat(await storage.Set<StatisticsFacility>().TagWith(Tag)
                .Where(facility => storage.Set<Sample>().Any(sample => sample.FacilityKey == facility.Key))
                .Select(facility => facility.Id).ToListAsync(cancellationToken))
            .Distinct().ToList();
    }
}

/// <summary>What one test host's Facilities would answer. Tests in one class share a host, so reset in InitializeAsync.</summary>
public sealed class TestFacilityVisibilityState
{
    public System.Collections.Concurrent.ConcurrentBag<Guid> Hidden { get; private set; } = [];
    public System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTimeOffset> WebsiteUntil { get; } = new();
    public Exception? Failure { get; set; }
    /// <summary>Facilities whose admin switched live timing off.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> LiveTimingOff { get; } = new();
    /// <summary>Official starts (opening dates) per facility.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTimeOffset> OfficialFrom { get; } = new();
    /// <summary>Time zones per facility; the default zone without one.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<Guid, string> TimeZones { get; } = new();
    /// <summary>Facilities to list besides those with Statistics rows (for example a test's course point facility).</summary>
    public Func<IEnumerable<Guid>>? Known { get; set; }

    public void Hide(Guid facility) => Hidden.Add(facility);

    public void Reset()
    {
        Hidden = [];
        WebsiteUntil.Clear();
        LiveTimingOff.Clear();
        OfficialFrom.Clear();
        TimeZones.Clear();
        Failure = null;
    }
}
