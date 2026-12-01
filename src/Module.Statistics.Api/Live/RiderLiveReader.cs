using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Live;

/// <summary>
/// Reads a rider's live session: their latest owned session whose last passing is less than the gap ago, at a facility
/// in <c>scope</c> (sessions at facilities without Website in effect are not live for anyone but platform admins).
/// </summary>
internal static class RiderLiveReader
{
    /// <summary>The facility of the rider's live session, whatever its visibility; null when the rider is not riding.</summary>
    internal static Task<Guid?> LiveFacilityAsync(StatisticsDbContext storage, Guid rider, TimeSpan gap, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var openSince = nowUtc - gap;
        return storage.Set<RidingSession>().AsNoTracking()
            .Where(s => s.StatsProfileUserId == rider && s.TimeEnd >= openSince)
            .OrderByDescending(s => s.TimeEnd).ThenByDescending(s => s.Id)
            .Select(s => (Guid?)s.FacilityId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    internal static async Task<RiderLiveSessionDTO?> ReadAsync(StatisticsDbContext storage, Guid rider, FacilityScope scope,
        TimeSpan gap, DateTime nowUtc, DateTime? sinceUtc, CancellationToken cancellationToken)
    {
        var openSince = nowUtc - gap;
        var session = await storage.Set<RidingSession>().AsNoTracking()
            .Where(s => s.StatsProfileUserId == rider && s.TimeEnd >= openSince).Visible(scope)
            .OrderByDescending(s => s.TimeEnd).ThenByDescending(s => s.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (session is null) return null;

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
        return new RiderLiveSessionDTO(RiderSessionEndpoints.Summary(session, items.GetValueOrDefault(session.Id, [])),
            sampleDtos, entryDtos, latest);
    }
}
