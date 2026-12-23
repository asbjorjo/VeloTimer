using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// Reads the public riders on track at a facility: sessions of public statistics profiles whose last passing is at most
/// <see cref="Window"/> old (the "on track now" rule of the activity summary), with the samples and valid results that
/// ended within it. The caller applies the facility's subscription and live timing switch.
/// </summary>
internal static class FacilityLiveReader
{
    internal static readonly TimeSpan Window = ActivityEndpoints.ActiveWindow;

    /// <param name="officialFromUtc">The facility's official start: what ended before it is left out, as on every public read.</param>
    internal static async Task<FacilityLiveSnapshotDTO> ReadAsync(StatisticsDbContext storage, Guid facilityId, DateTime nowUtc,
        DateTime? officialFromUtc, CancellationToken cancellationToken)
    {
        var since = nowUtc - Window;
        if (officialFromUtc > since) since = officialFromUtc.Value;
        var open = await storage.Set<RidingSession>().AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.TimeEnd >= since)
            .Join(storage.Set<StatsProfile>().Where(p => p.IsPublic), s => s.StatsProfileUserId, p => (Guid?)p.UserId,
                (s, p) => new { s.Id, p.UserId, p.ProfileName, s.TimeStart })
            .ToListAsync(cancellationToken);
        // A rider with two transponders shows once. The session that started last wins, not the one with the last
        // passing: with both on the bike that would alternate at every loop.
        var sessions = open.GroupBy(s => s.UserId)
            .Select(g => g.OrderByDescending(s => s.TimeStart).ThenByDescending(s => s.Id).First())
            .OrderBy(s => s.TimeStart).ThenBy(s => s.Id).ToList();
        var asOf = RiderSessionEndpoints.Utc(nowUtc);
        if (sessions.Count == 0) return new(facilityId, asOf, Window, [], [], []);

        var ids = sessions.Select(s => s.Id).ToArray();
        var samples = await storage.Set<Sample>().AsNoTracking()
            .Where(s => ids.Contains(s.SessionId) && s.TimeEnd >= since)
            .ToListAsync(cancellationToken);
        var entries = await storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(e => ids.Contains(e.SessionId) && e.TimeEnd >= since && e.IsValid)
            .Select(e => new
            {
                e.Id, e.SessionId, e.StatsProfileUserId, StatisticsItemId = e.StatisticsItem.Id, e.StatisticsItem.Name,
                ItemDistance = e.StatisticsItem.Distance, e.TimeStart, e.TimeEnd, e.Duration, e.Speed, e.DistanceMetres, e.DernyPaced
            })
            .ToListAsync(cancellationToken);
        var owners = sessions.ToDictionary(s => s.Id, s => s.UserId);
        return new(facilityId, asOf, Window,
            sessions.Select(s => new FacilityLiveRiderDTO(s.Id, s.ProfileName, RiderSessionEndpoints.Utc(s.TimeStart))).ToList(),
            samples.OrderBy(s => s.TimeEnd).ThenBy(s => s.Id)
                .Select(s => new FacilityLiveSampleDTO(s.Id, s.SessionId, s.CoursePointStartId, s.CoursePointEndId,
                    RiderSessionEndpoints.Utc(s.TimeStart), RiderSessionEndpoints.Utc(s.TimeEnd), s.Duration, s.Distance, s.Speed,
                    s.CourseLayoutId, s.ClosedLoopDistanceMetres))
                .ToList(),
            // A transponder that changed hands mid-session has results of another rider, who may be private.
            entries.Where(e => e.StatsProfileUserId == owners[e.SessionId])
                .OrderBy(e => e.TimeEnd).ThenBy(e => e.TimeStart).ThenBy(e => e.Id)
                .Select(e => new FacilityLiveEntryDTO(e.Id, e.SessionId, e.StatisticsItemId, e.Name, e.ItemDistance,
                    RiderSessionEndpoints.Utc(e.TimeStart), RiderSessionEndpoints.Utc(e.TimeEnd), e.Duration, e.Speed, e.DistanceMetres,
                    e.DernyPaced))
                .ToList());
    }
}
