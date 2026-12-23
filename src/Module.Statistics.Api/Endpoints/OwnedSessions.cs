using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// What a session's owner may see of it. A session stays with the transponder's owner at its start, also when the
/// transponder changes hands before it ends (<see cref="RidingSession.OwnedUntil"/>); what follows is another rider's.
/// </summary>
internal static class OwnedSessions
{
    /// <summary>The owner's samples of <paramref name="session"/>.</summary>
    internal static IQueryable<Sample> OwnSamples(this StatisticsDbContext storage, RidingSession session) =>
        storage.OwnSamples(session.Id, session.OwnedUntil);

    /// <inheritdoc cref="OwnSamples(StatisticsDbContext, RidingSession)"/>
    internal static IQueryable<Sample> OwnSamples(this StatisticsDbContext storage, Guid sessionId, DateTime? ownedUntil)
    {
        var samples = storage.Set<Sample>().AsNoTracking().Where(s => s.SessionId == sessionId);
        return ownedUntil is { } until ? samples.Where(s => s.TimeEnd <= until) : samples;
    }

    /// <summary>
    /// The owner's results in <paramref name="session"/>. Should the transponder come back to them before it ends, their
    /// later results are left out like their later samples.
    /// </summary>
    internal static IQueryable<StatisticsEntry> OwnEntries(this StatisticsDbContext storage, RidingSession session)
    {
        var (id, rider) = (session.Id, session.StatsProfileUserId);
        var entries = storage.Set<StatisticsEntry>().AsNoTracking().Where(e => e.SessionId == id && e.StatsProfileUserId == rider);
        return session.OwnedUntil is { } until ? entries.Where(e => e.TimeEnd <= until) : entries;
    }

    /// <summary>Sessions with a valid result; after a handover it must be the owner's (the stored count is of all riders).</summary>
    internal static IQueryable<RidingSession> WithOwnResult(this IQueryable<RidingSession> sessions, StatisticsDbContext storage) =>
        sessions.Where(s => s.ValidEntryCount > 0 && (s.OwnedUntil == null || storage.Set<StatisticsEntry>()
            .Any(e => e.SessionId == s.Id && e.StatsProfileUserId == s.StatsProfileUserId && e.IsValid && e.TimeEnd <= s.OwnedUntil)));

    /// <summary>
    /// Ends sessions that changed hands at the owner's last passing, with totals of the owner's part only. The rows must
    /// not be tracked. Handovers are rare, so each such session is read on its own.
    /// </summary>
    internal static async Task ClipAsync(StatisticsDbContext storage, IEnumerable<RidingSession> sessions, CancellationToken cancellationToken)
    {
        foreach (var session in sessions.Where(s => s.OwnedUntil is not null))
        {
            var samples = await storage.OwnSamples(session).ToListAsync(cancellationToken);
            session.TimeEnd = samples.Count == 0 ? session.TimeStart : samples.Max(s => s.TimeEnd);
            session.Summarise(samples);
            session.ValidEntryCount = await storage.OwnEntries(session).CountAsync(e => e.IsValid, cancellationToken);
        }
    }
}
