using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>
/// What started a tracked recompute (<see cref="RecomputeJob"/>): the trigger, what changed, and who changed it.
/// </summary>
public sealed record RecomputeCause(RecomputeJobTrigger Trigger, Guid? CausationId = null, string? Note = null,
    Guid? RequestedByUserId = null);

/// <summary>
/// Marks ranges dirty (plan §3.3). Adds the request to the caller's context so it commits in the same
/// transaction as the change that caused it; the caller saves. Everything except live and replayed passings is
/// tracked as a <see cref="RecomputeJob"/> so administrators can follow its progress and see why it runs.
/// </summary>
public static class StatisticsRecomputeScheduler
{
    /// <summary>
    /// One transponder over [from, to], untracked; the worker expands it to whole sessions. For live passings: a change
    /// that should show as a job uses <see cref="TransponderJob"/>.
    /// </summary>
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

    /// <summary>
    /// Every transponder with facts in [from, to] (null bounds are unbounded). With a <paramref name="cause"/>, the
    /// request is tracked as a <see cref="RecomputeJob"/>; without one (live and replayed passings) it is not.
    /// </summary>
    public static RecomputeRequest All(StatisticsDbContext storage, RecomputeReason reason, RecomputeCause? cause,
        DateTime? from = null, DateTime? to = null) =>
        Range(storage, new RecomputeRequest { FromUtc = from, ToUtc = to, Reason = reason }, cause);

    /// <summary>Every transponder with facts recorded at the installation in [from, to]; see <see cref="All"/>.</summary>
    public static RecomputeRequest Installation(StatisticsDbContext storage, Guid installationId, RecomputeReason reason,
        RecomputeCause? cause, DateTime? from = null, DateTime? to = null) =>
        Range(storage, new RecomputeRequest { InstallationId = installationId, FromUtc = from, ToUtc = to, Reason = reason }, cause);

    /// <summary>
    /// Every transponder with facts in [from, to] recorded at an installation while it was assigned to the facility;
    /// see <see cref="All"/>.
    /// </summary>
    public static RecomputeRequest Facility(StatisticsDbContext storage, Guid facilityId, RecomputeReason reason,
        RecomputeCause? cause, DateTime? from = null, DateTime? to = null) =>
        Range(storage, new RecomputeRequest { FacilityId = facilityId, FromUtc = from, ToUtc = to, Reason = reason }, cause);

    /// <summary>
    /// Tracks a change to one transponder over [from, to] as a <see cref="RecomputeJob"/> and queues its request. Adds
    /// both to the caller's context; the caller saves.
    /// </summary>
    public static RecomputeJob TransponderJob(StatisticsDbContext storage, Guid transponderId, DateTime? from, DateTime? to,
        RecomputeReason reason, RecomputeCause cause)
    {
        var now = DateTime.UtcNow;
        var job = NewJob(cause, now, transponderId: transponderId, from: from, to: to);
        job.TotalTransponders = 1;
        storage.Add(job);
        Add(storage, new RecomputeRequest
        {
            TransponderId = transponderId, FromUtc = from, ToUtc = to, Reason = reason, CausationId = job.Id, CreatedAtUtc = now
        });
        return job;
    }

    private static RecomputeRequest Range(StatisticsDbContext storage, RecomputeRequest request, RecomputeCause? cause)
    {
        var now = DateTime.UtcNow;
        var job = cause is null ? null : NewJob(cause, now, request.InstallationId, request.FacilityId, from: request.FromUtc,
            to: request.ToUtc);
        if (job is not null) storage.Add(job);
        return Add(storage, new RecomputeRequest
        {
            InstallationId = request.InstallationId, FacilityId = request.FacilityId, FromUtc = request.FromUtc,
            ToUtc = request.ToUtc, Reason = request.Reason, CausationId = job?.Id, CreatedAtUtc = now
        });
    }

    internal static RecomputeJob NewJob(RecomputeCause cause, DateTime now, Guid? installationId = null, Guid? facilityId = null,
        Guid? transponderId = null, DateTime? from = null, DateTime? to = null) => new()
    {
        Id = Guid.NewGuid(), Trigger = cause.Trigger, CausationId = cause.CausationId, TransponderId = transponderId,
        InstallationId = installationId, FacilityId = facilityId, FromUtc = from, ToUtc = to,
        Note = TrimNote(cause.Note),
        RequestedByUserId = cause.RequestedByUserId, CreatedAtUtc = now
    };

    /// <summary>
    /// SQL for a migration that changes how results are derived: when passing facts exist (and
    /// <paramref name="condition"/> holds), queues a full-history recompute tracked as a
    /// <see cref="RecomputeJobTrigger.Migration"/> job noted with the migration's name. Copy the returned text into
    /// the migration rather than calling this from it, so an applied migration never changes.
    /// </summary>
    public static string MigrationJobSql(string migration, string? condition = null) => $"""
        WITH job AS (
            INSERT INTO statistics.recompute_job (id, trigger, note, created_at_utc)
            SELECT gen_random_uuid(), 'Migration', '{migration.Replace("'", "''")}', now()
            WHERE EXISTS (SELECT 1 FROM statistics.passing_fact){(condition is null ? "" : $" AND ({condition})")}
            RETURNING id, created_at_utc)
        INSERT INTO statistics.recompute_request (reason, causation_id, created_at_utc, attempts)
        SELECT 'Definition', id, created_at_utc, 0 FROM job;
        """;

    private static string? TrimNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        note = note.Trim();
        return note.Length > StatisticsOperations.NoteMaxLength ? note[..StatisticsOperations.NoteMaxLength] : note;
    }

    private static RecomputeRequest Add(StatisticsDbContext storage, RecomputeRequest request)
    {
        storage.Add(request);
        return request;
    }
}
