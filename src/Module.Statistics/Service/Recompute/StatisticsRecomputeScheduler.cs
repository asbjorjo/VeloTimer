using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>
/// Marks ranges dirty (plan §3.3). Adds the request to the caller's context so it commits in the same
/// transaction as the change that caused it; the caller saves.
/// </summary>
public static class StatisticsRecomputeScheduler
{
    /// <summary>One transponder over [from, to]; the worker expands it to whole sessions.</summary>
    public static RecomputeRequest Transponder(StatisticsDbContext storage, Guid transponderId, DateTime? from, DateTime? to,
        RecomputeReason reason, Guid? causationId = null) =>
        Add(storage, new RecomputeRequest
        {
            TransponderId = transponderId, FromUtc = from, ToUtc = to, Reason = reason, CausationId = causationId,
            CreatedAtUtc = DateTime.UtcNow
        });

    /// <summary>
    /// Marks a replayed passing dirty by widening the transponder's newest pending <see cref="RecomputeReason.Replay"/>
    /// request to include <paramref name="instant"/>, so a long replay keeps about one request row per transponder
    /// instead of one per passing. The worker recomputes the union of a transponder's requests anyway, so the result
    /// is the same. Rows the worker is processing (locked), rows retrying after a failure and unbounded rows are left
    /// alone; when no row qualifies, a new request is added to the caller's context as <see cref="Transponder"/> does.
    /// Must run inside the caller's transaction; the caller saves.
    /// </summary>
    public static async Task MarkReplayedAsync(StatisticsDbContext storage, Guid transponderId, DateTime instant,
        Guid? causationId, CancellationToken cancellationToken)
    {
        var widened = await storage.Database.ExecuteSqlAsync($"""
            WITH target AS (
                SELECT id FROM statistics.recompute_request
                WHERE transponder_id = {transponderId} AND reason = 'Replay' AND attempts = 0 AND not_before_utc IS NULL
                    AND from_utc IS NOT NULL AND to_utc IS NOT NULL
                ORDER BY id DESC LIMIT 1 FOR UPDATE SKIP LOCKED)
            UPDATE statistics.recompute_request r
            SET from_utc = LEAST(r.from_utc, {instant}), to_utc = GREATEST(r.to_utc, {instant})
            FROM target WHERE r.id = target.id
            """, cancellationToken);
        if (widened == 0)
            Transponder(storage, transponderId, instant, instant, RecomputeReason.Replay, causationId);
    }

    /// <summary>Every transponder with facts in [from, to] (null bounds are unbounded).</summary>
    public static RecomputeRequest All(StatisticsDbContext storage, RecomputeReason reason, Guid? causationId = null,
        DateTime? from = null, DateTime? to = null) =>
        Add(storage, new RecomputeRequest
        {
            FromUtc = from, ToUtc = to, Reason = reason, CausationId = causationId, CreatedAtUtc = DateTime.UtcNow
        });

    /// <summary>Every transponder with facts recorded at the installation in [from, to].</summary>
    public static RecomputeRequest Installation(StatisticsDbContext storage, Guid installationId, RecomputeReason reason,
        Guid? causationId = null, DateTime? from = null, DateTime? to = null) =>
        Add(storage, new RecomputeRequest
        {
            InstallationId = installationId, FromUtc = from, ToUtc = to, Reason = reason, CausationId = causationId,
            CreatedAtUtc = DateTime.UtcNow
        });

    /// <summary>
    /// Every transponder with facts in [from, to] recorded at an installation while it was assigned to the facility.
    /// </summary>
    public static RecomputeRequest Facility(StatisticsDbContext storage, Guid facilityId, RecomputeReason reason,
        Guid? causationId = null, DateTime? from = null, DateTime? to = null) =>
        Add(storage, new RecomputeRequest
        {
            FacilityId = facilityId, FromUtc = from, ToUtc = to, Reason = reason, CausationId = causationId,
            CreatedAtUtc = DateTime.UtcNow
        });

    private static RecomputeRequest Add(StatisticsDbContext storage, RecomputeRequest request)
    {
        storage.Add(request);
        return request;
    }
}
