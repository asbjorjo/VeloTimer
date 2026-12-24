using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// The laps of each riding session on track, kept between a feed's reads. A session is counted again only when its laps
/// in the live window changed, other than by getting too old for it, so a read costs the sessions that just rode a lap and not every lap of everyone on track.
/// A lap older than the window that is added or removed shows from the rider's next lap. Not thread-safe; one per feed.
/// </summary>
internal sealed class FacilityLiveLapCounts
{
    /// <param name="OwnedUntil">When the transponder changed hands, if it did: later laps are someone else's.</param>
    internal sealed record Rider(Guid SessionId, Guid UserId, DateTime? OwnedUntil);

    private sealed record Basis(Guid LapItemId, DateTime? OfficialFromUtc, Rider Rider);
    private sealed record Counted(Basis Basis, Dictionary<Guid, DateTime> Recent, int Laps);

    private Dictionary<Guid, Counted> known = [];

    /// <param name="recent">Each session's valid laps in the live window, with the time they ended.</param>
    /// <param name="since">The start of the live window.</param>
    /// <returns>The valid laps by session.</returns>
    internal async Task<IReadOnlyDictionary<Guid, int>> CountAsync(StatisticsDbContext storage, Guid lapItemId, DateTime? officialFromUtc,
        IReadOnlyList<Rider> riders, ILookup<Guid, (Guid Id, DateTime TimeEnd)> recent, DateTime since, CancellationToken cancellationToken)
    {
        var bases = riders.ToDictionary(rider => rider.SessionId, rider => new Basis(lapItemId, officialFromUtc, rider));
        var changed = riders.Select(rider => rider.SessionId)
            .Where(id => !known.TryGetValue(id, out var before) || before.Basis != bases[id] 
                || !before.Recent.Where(lap => lap.Value >= since).Select(lap => lap.Key).ToHashSet().SetEquals(recent[id].Select(lap => lap.Id)))
            .ToArray();
        var counts = new Dictionary<Guid, int>();
        if (changed.Length > 0)
        {
            var laps = storage.Set<StatisticsEntry>().AsNoTracking()
                .Where(entry => changed.Contains(entry.SessionId) && entry.IsValid && entry.StatisticsItem.Id == lapItemId);
            if (officialFromUtc is { } official) laps = laps.Where(entry => entry.TimeEnd >= official);
            counts = await laps.Join(storage.Set<RidingSession>(), entry => entry.SessionId, session => session.Id, (entry, session) => new { entry, session })
                .Where(row => row.entry.StatsProfileUserId == row.session.StatsProfileUserId
                    && (row.session.OwnedUntil == null || row.entry.TimeEnd <= row.session.OwnedUntil))
                .GroupBy(row => row.entry.SessionId)
                .Select(group => new { SessionId = group.Key, Laps = group.Count() })
                .ToDictionaryAsync(row => row.SessionId, row => row.Laps, cancellationToken);
        }
        // Built anew, so riders who left are forgotten.
        var stale = changed.ToHashSet();
        known = bases.ToDictionary(pair => pair.Key, pair => stale.Contains(pair.Key)
            ? new Counted(pair.Value, recent[pair.Key].ToDictionary(lap => lap.Id, lap => lap.TimeEnd), counts.GetValueOrDefault(pair.Key))
            : known[pair.Key]);
        return known.ToDictionary(pair => pair.Key, pair => pair.Value.Laps);
    }
}
