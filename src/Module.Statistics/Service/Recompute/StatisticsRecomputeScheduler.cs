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
    /// that should show as a job uses <see cref="TransponderJobAsync"/>.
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
    /// Tracks a change to one transponder over [from, to] as a <see cref="RecomputeJob"/>. Queues nothing when a
    /// pending request for the transponder already covers the range (<see cref="QueueTranspondersAsync"/>); the job
    /// then records the transponder as covered. Must run inside the caller's transaction, which also commits the
    /// change: a covering request stays locked until then, so the worker cannot recompute it before the change is
    /// visible. Adds the job to the caller's context; the caller saves.
    /// </summary>
    public static async Task<RecomputeJob> TransponderJobAsync(StatisticsDbContext storage, Guid transponderId, DateTime? from,
        DateTime? to, RecomputeReason reason, RecomputeCause cause, CancellationToken cancellationToken)
    {
        if (storage.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A transponder recompute job must be queued inside the change's transaction.");
        var now = DateTime.UtcNow;
        var job = NewJob(cause, now, transponderId: transponderId, from: from, to: to);
        // Covering checks need row locks with SKIP LOCKED (PostgreSQL); other providers (API test hosts) always queue.
        var queued = storage.Database.IsNpgsql()
            ? await QueueTranspondersAsync(storage, [transponderId], from, to, reason, job.Id, now, cancellationToken)
            : Add(storage, new RecomputeRequest
            {
                TransponderId = transponderId, FromUtc = from, ToUtc = to, Reason = reason, CausationId = job.Id, CreatedAtUtc = now
            }) is not null ? 1 : 0;
        job.TotalTransponders = queued;
        job.CoveredTransponders = 1 - queued;
        if (queued == 0) job.CompletedAtUtc = now;
        storage.Add(job);
        return job;
    }

    /// <summary>
    /// Queues one request per transponder over [from, to] in the database, except for transponders that already have a
    /// pending request covering that range: one no worker is processing (row not locked), not retrying after a failure,
    /// whose bounds contain [from, to] (a null bound only by a null bound), and that is claimed no later than this
    /// reason would be, in the same lane (live passings only by live passings). Processing rows are left out because a
    /// recompute that already started may have read the state before this change. Each covering row stays locked
    /// until the caller's transaction ends, so no worker starts it before the change commits. Returns how many
    /// requests were queued; the rest were covered.
    /// </summary>
    public static async Task<int> QueueTranspondersAsync(StatisticsDbContext storage, IReadOnlyCollection<Guid> transponders,
        DateTime? from, DateTime? to, RecomputeReason reason, Guid? causationId, DateTime now, CancellationToken cancellationToken)
    {
        if (transponders.Count == 0) return 0;
        var ids = transponders.Distinct().ToArray();
        var priority = RecomputeClaimOrder.Priority(reason);
        var reasonName = reason.ToString();
        return (await storage.Database.SqlQuery<int>($"""
            WITH covered AS MATERIALIZED (
                SELECT transponder_id FROM statistics.recompute_request
                WHERE transponder_id = ANY ({ids}) AND attempts = 0 AND not_before_utc IS NULL
                  AND (from_utc IS NULL OR from_utc <= {from}::timestamptz)
                  AND (to_utc IS NULL OR to_utc >= {to}::timestamptz)
                  AND claim_priority <= {priority} AND (claim_priority = 0) = ({priority} = 0)
                FOR UPDATE SKIP LOCKED),
            inserted AS (
                INSERT INTO statistics.recompute_request (transponder_id, from_utc, to_utc, reason, causation_id, created_at_utc, attempts)
                SELECT t, {from}::timestamptz, {to}::timestamptz, {reasonName}, {causationId}::uuid, {now}, 0
                FROM unnest({ids}) AS t
                WHERE NOT EXISTS (SELECT 1 FROM covered c WHERE c.transponder_id = t)
                ORDER BY t
                RETURNING 1)
            SELECT count(*)::int AS "Value" FROM inserted
            """).ToListAsync(cancellationToken)).Single();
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
            INSERT INTO statistics.recompute_job (id, trigger, note, created_at_utc, covered_transponders)
            SELECT gen_random_uuid(), 'Migration', '{migration.Replace("'", "''")}', now(), 0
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
