using VeloTime.Module.Facilities.Interface.Sports;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>Why a rider's live session is not shown.</summary>
internal enum RiderLiveBlock
{
    None,
    /// <summary>The facility has no Website in effect (and the caller is not a platform admin).</summary>
    FacilityInactive,
    /// <summary>A facility admin switched live timing off at the facility (platform admins still see it).</summary>
    LiveTimingOff
}

/// <summary>A live read: the session, or why the rider's latest open session is not shown (with its facility).</summary>
internal sealed record RiderLiveRead(RiderLiveSessionDTO? Live, RiderLiveBlock Block = RiderLiveBlock.None, Guid? FacilityId = null)
{
    public static RiderLiveRead NotRiding { get; } = new((RiderLiveSessionDTO?)null);
}

/// <summary>
/// Reads a rider's live session: their latest owned session whose last passing is less than its session gap ago. It is not
/// shown when its facility is outside the caller's facility scope (no Website in effect) or has live timing switched
/// off; neither applies to platform admins.
/// </summary>
internal static class RiderLiveReader
{
    internal static async Task<RiderLiveRead> ReadAsync(StatisticsDbContext storage, Guid rider, LiveScope scope,
        DateTime nowUtc, DateTime? sinceUtc, CancellationToken cancellationToken)
    {
        // A session is open until its sport's gap has passed since its last passing; no gap is longer than the maximum.
        var openSince = nowUtc - SportProfiles.MaximumSessionGap;
        var candidates = storage.Set<RidingSession>().AsNoTracking()
            .Where(s => s.StatsProfileUserId == rider && s.TimeEnd >= openSince);
        // PostgreSQL compares each session's own gap; SQLite test hosts cannot add an interval, so they filter the
        // (at most a day of) candidates in memory.
        var session = storage.Database.IsNpgsql()
            ? await candidates.Where(s => s.TimeEnd + s.SessionGap >= nowUtc)
                .OrderByDescending(s => s.TimeEnd).ThenByDescending(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken)
            : (await candidates.ToListAsync(cancellationToken))
                .Where(s => s.TimeEnd + s.SessionGap >= nowUtc)
                .OrderByDescending(s => s.TimeEnd).ThenByDescending(s => s.Id)
                .FirstOrDefault();
        if (session is null) return RiderLiveRead.NotRiding;
        if (!scope.Facilities.Allows(session.FacilityId)) return new(null, RiderLiveBlock.FacilityInactive, session.FacilityId);
        if (scope.LiveTimingOff.Contains(session.FacilityId)) return new(null, RiderLiveBlock.LiveTimingOff, session.FacilityId);

        var samples = storage.Set<Sample>().AsNoTracking().Where(s => s.SessionId == session.Id);
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().Where(e => e.SessionId == session.Id && e.StatsProfileUserId == rider);
        if (sinceUtc is { } since)
        {
            samples = samples.Where(s => s.TimeEnd > since);
            entries = entries.Where(e => e.TimeEnd > since);
        }
        var sampleRows = await samples.OrderByDescending(s => s.TimeEnd).ThenByDescending(s => s.Id)
            .Take(RiderSessionEndpoints.MaxSamples).ToListAsync(cancellationToken);
        var entryRows = await entries
            .Select(e => new
            {
                e.Id, e.SessionId, StatisticsItemId = e.StatisticsItem.Id, Name = e.StatisticsItem.Name, ItemDistance = e.StatisticsItem.Distance,
                e.TimeStart, e.TimeEnd, e.Duration, e.Speed, e.DistanceMetres, e.IsValid, e.InvalidReason
            })
            .ToListAsync(cancellationToken);
        var items = await RiderSessionEndpoints.ItemsAsync(storage, rider, [session.Id], cancellationToken);

        var sampleDtos = sampleRows.OrderBy(s => s.TimeEnd).ThenBy(s => s.Id)
            .Select(s => new RiderLiveSampleDTO(s.Id, rider, s.SessionId, s.CoursePointStartId, s.CoursePointEndId,
                RiderSessionEndpoints.Utc(s.TimeStart), RiderSessionEndpoints.Utc(s.TimeEnd), s.Duration, s.Distance, s.Speed,
                s.ClosedLoopDistanceMetres))
            .ToList();
        var entryDtos = entryRows.OrderBy(e => e.TimeEnd).ThenBy(e => e.TimeStart).ThenBy(e => e.Id)
            .Select(e => new RiderLiveEntryDTO(e.Id, rider, e.SessionId, e.StatisticsItemId, e.Name, e.ItemDistance,
                RiderSessionEndpoints.Utc(e.TimeStart), RiderSessionEndpoints.Utc(e.TimeEnd), e.Duration, e.Speed, e.DistanceMetres,
                e.IsValid, e.InvalidReason))
            .ToList();
        var latest = sampleDtos.Select(s => (DateTimeOffset?)s.TimeEnd).Concat(entryDtos.Select(e => (DateTimeOffset?)e.TimeEnd)).Max();
        return new(new RiderLiveSessionDTO(RiderSessionEndpoints.Summary(session, items.GetValueOrDefault(session.Id, [])),
            sampleDtos, entryDtos, latest));
    }
}
