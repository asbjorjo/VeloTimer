using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Messaging;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

public sealed class StatisticsRecomputeOptions
{
    public const string Section = "Statistics:Recompute";

    /// <summary>
    /// Derny passings further apart than this end its period on track (docs/derny-paced-plan.md). Keep it below the
    /// session gap of track cycling; a period never spans two sessions anyway. The session gap itself comes from each
    /// facility's sport (docs/multi-sport-plan.md).
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan DernyGap { get; set; } = DernyPacing.DefaultGap;

    /// <summary>Fallback poll interval when no wake-up arrives; request rows are the source of work.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan IdlePollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>First retry delay for a failed recompute; doubles per attempt up to <see cref="MaxFailureDelay"/>.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:10:00")]
    public TimeSpan FailureDelay { get; set; } = TimeSpan.FromSeconds(5);

    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan MaxFailureDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Which requests this host claims (<see cref="RecomputeClaimScope"/>). Unset, the live processor claims
    /// <see cref="RecomputeClaimScope.All"/> and the replay lane <see cref="RecomputeClaimScope.Background"/>.
    /// Set the live processor to <see cref="RecomputeClaimScope.Live"/> only when a background lane runs or scales on
    /// the recompute backlog; otherwise configuration and admin recomputes are never claimed.
    /// </summary>
    public RecomputeClaimScope? Claims { get; set; }

    /// <summary>
    /// Passings rebuilt at once when one step recomputes a long range (each chunk widened to whole clusters of the
    /// transponder's passings). Bounds the memory of a full-history recompute of a busy transponder.
    /// </summary>
    [Range(100, 1_000_000)]
    public int ChunkPassings { get; set; } = 10_000;
}

public enum RecomputeStepOutcome
{
    /// <summary>No request is due.</summary>
    Idle,
    /// <summary>A range-wide request was split into per-transponder requests.</summary>
    Expanded,
    /// <summary>One transponder was recomputed and its requests were removed.</summary>
    Recomputed,
    /// <summary>The recompute failed and rolled back; its requests are retried later.</summary>
    Failed
}

public sealed record RecomputeStepResult(RecomputeStepOutcome Outcome, Guid? TransponderId = null, Exception? Error = null);

/// <summary>
/// The recompute worker's unit of work (plan §3.3). Each step claims the due requests of one transponder,
/// expands their range to whole riding sessions, rebuilds sessions, samples, Simple and Multi entries from the
/// passing facts and the configuration history, and diff-applies the result by deterministic identity,
/// all in one transaction under the transponder lock. Readers see a session switch atomically.
/// PostgreSQL only (row locks with SKIP LOCKED, advisory locks).
/// </summary>
public sealed class StatisticsRecomputeService(
    StatisticsDbContext storage,
    StatisticsConfigurationHistory configuration,
    StatisticsOwnershipService ownership,
    IOptions<StatisticsRecomputeOptions> options,
    IOptions<RiderLiveOptions> liveOptions,
    IRiderLiveHints liveHints,
    Metrics metrics,
    ILogger<StatisticsRecomputeService> logger,
    TimeProvider? timeProvider = null,
    BatteryWarningDetector? batteryWarnings = null,
    IStatisticsEventPublisher? events = null)
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    // Totals of the last RecomputeAsync, for the step's progress log.
    private ChunkResult? lastRun;
    // Most pending requests a progress log counts, so a huge backlog stays cheap to count.
    private const int BacklogCountCap = 100_000;
    // The shortest cluster gap; facilities whose sport has a longer session gap widen the cluster.
    private static TimeSpan Gap => SessionBuilder.DefaultSessionGap;

    /// <summary>Runs one step. Never throws for a failed recompute; the failure is recorded on its requests.</summary>
    public async Task<RecomputeStepResult> ProcessNextAsync(CancellationToken cancellationToken)
    {
        if (!storage.Database.IsNpgsql()) throw new NotSupportedException("Statistics recompute requires PostgreSQL.");
        if (await ExpandNextRangeRequestAsync(cancellationToken)) return new(RecomputeStepOutcome.Expanded);

        var now = time.GetUtcNow().UtcDateTime;
        var (min, max) = ClaimRange;
        var (claimed, transponder) = await ClaimAsync(min, max, now, cancellationToken);
        if (claimed is null) return new(RecomputeStepOutcome.Idle);
        await using var transaction = claimed;

        // Requests committed before the lock are included; later ones stay for the next step. Requests
        // outside this host's scope stay too: the live lane never takes on a full-history recompute, and the background
        // lane leaves a rider's live passings to the live lane.
        var requests = await storage.Set<RecomputeRequest>()
            .FromSql($"""
                SELECT * FROM statistics.recompute_request
                WHERE transponder_id = {transponder} AND claim_priority BETWEEN {min} AND {max}
                  AND (not_before_utc IS NULL OR not_before_utc <= {now})
                ORDER BY id FOR UPDATE SKIP LOCKED
                """)
            .AsNoTracking().ToListAsync(cancellationToken);
        if (requests.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(RecomputeStepOutcome.Idle);
        }

        try
        {
            await transaction.CreateSavepointAsync("statistics_recompute", cancellationToken);
            var from = requests.Any(r => r.FromUtc is null) ? null : requests.Min(r => r.FromUtc);
            var to = requests.Any(r => r.ToUtc is null) ? null : requests.Max(r => r.ToUtc);
            // Facility-wide requests for changed derny periods inherit the most urgent cause, so a live derny passing
            // re-marks the riders around it before configuration or replay work.
            var reason = requests.Any(r => r.Reason == RecomputeReason.Passing) ? RecomputeReason.Passing
                : requests.All(r => r.Reason == RecomputeReason.Replay) ? RecomputeReason.Replay
                : RecomputeReason.Configuration;
            var started = Stopwatch.StartNew();
            lastRun = null;
            var hints = await RecomputeAsync(transponder, from, to, cancellationToken, reason);
            var ids = requests.Select(r => r.Id).ToArray();
            await storage.Set<RecomputeRequest>().Where(r => ids.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
            // Live and replayed passings are never jobs (their causation is the passing).
            await StatisticsOperations.MarkJobsCompletedAsync(storage, requests
                .Where(r => r.Reason is not (RecomputeReason.Passing or RecomputeReason.Replay) && r.CausationId is not null)
                .Select(r => r.CausationId!.Value).Distinct().ToList(), time.GetUtcNow().UtcDateTime, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            // After the commit, so a stream that re-reads on the hint sees the new rows.
            await liveHints.PublishAsync(hints, CancellationToken.None);
            await RefreshPowerBestsAsync(lastRun?.Moved ?? [], cancellationToken);
            await LogProgressAsync(transponder, reason, requests.Count, started.Elapsed, min, max, cancellationToken);
            return new(RecomputeStepOutcome.Recomputed, transponder);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            metrics.RecomputeFailed();
            storage.ChangeTracker.Clear();
            await transaction.RollbackToSavepointAsync("statistics_recompute", CancellationToken.None);
            var attempts = requests.Max(r => r.Attempts) + 1;
            var delay = TimeSpan.FromTicks(Math.Min(options.Value.FailureDelay.Ticks * (1L << Math.Min(attempts - 1, 20)),
                options.Value.MaxFailureDelay.Ticks));
            var error = $"{exception.GetType().Name}: {exception.Message}";
            if (error.Length > 2000) error = error[..2000];
            var ids = requests.Select(r => r.Id).ToArray();
            await storage.Set<RecomputeRequest>().Where(r => ids.Contains(r.Id)).ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Attempts, attempts)
                .SetProperty(r => r.NotBeforeUtc, now + delay)
                .SetProperty(r => r.LastError, error), CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
            logger.LogError(exception, "Recompute of transponder {TransponderId} failed (attempt {Attempts}); retrying in {Delay}",
                transponder, attempts, delay);
            return new(RecomputeStepOutcome.Failed, transponder, exception);
        }
    }

    /// <summary>
    /// Logs a finished step. Background work (configuration, definition, manual, migration and replay recomputes) logs
    /// at Information with how much is left, so a long recompute shows progress where production keeps only
    /// VeloTime Information logs; live passing steps run for every passing and stay at Debug.
    /// </summary>
    private async Task LogProgressAsync(Guid transponder, RecomputeReason reason, int requests, TimeSpan elapsed, int min, int max,
        CancellationToken cancellationToken)
    {
        var run = lastRun;
        if (reason == RecomputeReason.Passing)
        {
            logger.LogDebug("Recomputed transponder {TransponderId} for {Reason} in {Elapsed}: {Passings} passings, {Changed} rows changed",
                transponder, reason, elapsed, run?.Passings ?? 0, run?.Changed ?? 0);
            return;
        }
        if (!logger.IsEnabled(LogLevel.Information)) return;
        int? pending;
        try
        {
            // After the commit: a failed count must not undo the step, so it only drops the figure.
            pending = (await storage.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM (
                    SELECT 1 FROM statistics.recompute_request
                    WHERE claim_priority BETWEEN {min} AND {max} LIMIT {BacklogCountCap}) AS pending
                """).ToListAsync(cancellationToken)).Single();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            pending = null;
        }
        logger.LogInformation("Recomputed transponder {TransponderId} for {Reason} ({Requests} request(s)) in {Elapsed}: " +
            "{Passings} passings in {Chunks} chunk(s), {Changed} rows changed; {Pending}{More} requests left in this lane",
            transponder, reason, requests, elapsed, run?.Passings ?? 0, run?.Chunks ?? 0, run?.Changed ?? 0,
            pending?.ToString() ?? "?", pending >= BacklogCountCap ? "+" : "");
    }

    /// <summary>Most transponders a claim skips because another worker holds their lock, before the step idles.</summary>
    private const int MaxBusyTransponders = 16;

    /// <summary>
    /// Opens the step's transaction on the first due request in scope (live passings first, then configuration and
    /// admin work, then replays; RecomputeClaimOrder, served by ix_recompute_request_claim) whose transponder lock is
    /// free, and whose owners' profile locks are free. A transponder another worker is recomputing, or one whose owner
    /// another worker is recomputing through a different transponder, is skipped rather than waited for: a full-history
    /// recompute holds its locks for minutes, and waiting would stall every other rider behind it (and hit the command
    /// timeout).
    /// Returns no transaction when nothing is claimable.
    /// </summary>
    private async Task<(IDbContextTransaction? Transaction, Guid Transponder)> ClaimAsync(int min, int max, DateTime now,
        CancellationToken cancellationToken)
    {
        var busy = new List<Guid>();
        while (busy.Count < MaxBusyTransponders)
        {
            var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var skipped = busy.ToArray();
                var candidate = (await storage.Database.SqlQuery<Guid>($"""
                    SELECT transponder_id AS "Value" FROM statistics.recompute_request
                    WHERE transponder_id IS NOT NULL AND claim_priority BETWEEN {min} AND {max}
                      AND (not_before_utc IS NULL OR not_before_utc <= {now})
                      AND NOT (transponder_id = ANY ({skipped}))
                    ORDER BY claim_priority, id LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).ToListAsync(cancellationToken)).Cast<Guid?>().FirstOrDefault();
                if (candidate is { } transponder && await StatisticsLocks.TryLockTransponderAsync(storage, transponder, cancellationToken)
                    && await ownership.TryLockOwnersAsync(transponder, cancellationToken))
                    return (transaction, transponder);
                await transaction.RollbackAsync(cancellationToken);
                await transaction.DisposeAsync();
                if (candidate is not { } held) return (null, default);
                busy.Add(held);
            }
            catch
            {
                await transaction.DisposeAsync();
                throw;
            }
        }
        logger.LogDebug("Every claimable recompute request belongs to a transponder another worker holds; idling");
        return (null, default);
    }

    private (int Min, int Max) ClaimRange => RecomputeClaimOrder.Range(options.Value.Claims ?? RecomputeClaimScope.All);

    /// <summary>Replaces one range-wide request by one request per transponder with facts in its range.</summary>
    private async Task<bool> ExpandNextRangeRequestAsync(CancellationToken cancellationToken)
    {
        var (min, max) = ClaimRange;
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var request = (await storage.Set<RecomputeRequest>()
            .FromSql($"""
                SELECT * FROM statistics.recompute_request
                WHERE transponder_id IS NULL AND claim_priority BETWEEN {min} AND {max}
                ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED
                """)
            .AsNoTracking().ToListAsync(cancellationToken)).FirstOrDefault();
        if (request is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }
        var facts = storage.Set<PassingFact>().AsQueryable();
        if (request.InstallationId is { } installation) facts = facts.Where(f => f.InstallationId == installation);
        if (request.FromUtc is { } from) facts = facts.Where(f => f.Time >= from);
        if (request.ToUtc is { } to) facts = facts.Where(f => f.Time <= to);
        var transponders = request.FacilityId is { } facility
            ? await FacilityTranspondersAsync(facts, facility, cancellationToken)
            : await facts.Select(f => f.TransponderId).Distinct().ToListAsync(cancellationToken);
        var created = time.GetUtcNow().UtcDateTime;
        foreach (var transponder in transponders.Order())
            storage.Add(new RecomputeRequest
            {
                TransponderId = transponder, FromUtc = request.FromUtc, ToUtc = request.ToUtc, Reason = request.Reason,
                CausationId = request.CausationId, CreatedAtUtc = created
            });
        await storage.SaveChangesAsync(cancellationToken);
        await storage.Set<RecomputeRequest>().Where(r => r.Id == request.Id).ExecuteDeleteAsync(cancellationToken);
        if (request.CausationId is { } job)
            await StatisticsOperations.MarkJobExpandedAsync(storage, job, transponders.Count, created, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        storage.ChangeTracker.Clear();
        logger.LogInformation("Split {Reason} recompute request {RequestId} into {Count} transponder requests",
            request.Reason, request.Id, transponders.Count);
        return true;
    }

    /// <summary>
    /// Transponders with facts in the query recorded at an installation while it was assigned to the facility.
    /// An installation whose history cannot be read is kept in scope: marking too much dirty only costs work.
    /// </summary>
    private async Task<List<Guid>> FacilityTranspondersAsync(IQueryable<PassingFact> facts, Guid facilityId,
        CancellationToken cancellationToken)
    {
        var installations = await facts.Select(f => f.InstallationId).Distinct().ToListAsync(cancellationToken);
        var transponders = new HashSet<Guid>();
        foreach (var installation in installations.Order())
        {
            IEnumerable<(DateTime? From, DateTime? To)> windows;
            try
            {
                var history = await configuration.GetInstallationAsync(installation, cancellationToken);
                windows = history.Assignments
                    .Where(a => a.FacilityId == facilityId)
                    .Select(a => (a.ValidFromUtc, a.ValidToUtc))
                    .ToList();
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not read the facility history of installation {InstallationId}; "
                    + "keeping it in the recompute scope of facility {FacilityId}", installation, facilityId);
                windows = [(null, null)];
            }
            foreach (var (start, end) in windows)
            {
                var scoped = facts.Where(f => f.InstallationId == installation);
                if (start is { } s) scoped = scoped.Where(f => f.Time >= s);
                if (end is { } e) scoped = scoped.Where(f => f.Time < e);
                transponders.UnionWith(await scoped.Select(f => f.TransponderId).Distinct().ToListAsync(cancellationToken));
            }
        }
        return [.. transponders];
    }

    /// <summary>
    /// Recomputes every riding session of the transponder that overlaps [from, to] (null bounds are
    /// unbounded). Must run in the caller's transaction, holding the transponder lock. Returns the live hints to
    /// publish once the transaction commits: one per rider and facility with a changed session that ended within
    /// <see cref="RiderLiveOptions.HintWindow"/>.
    /// </summary>
    public async Task<IReadOnlyCollection<RiderLiveHint>> RecomputeAsync(Guid transponderId, DateTime? from, DateTime? to,
        CancellationToken cancellationToken, RecomputeReason dernyReason = RecomputeReason.Passing)
    {
        using var activity = Instrumentation.Source.StartActivity("Recompute");
        activity?.SetTag("TransponderId", transponderId);
        var stopwatch = Stopwatch.StartNew();
        var facts = storage.Set<PassingFact>().AsNoTracking().Where(f => f.TransponderId == transponderId);
        var start = from ?? await facts.MinAsync(f => (DateTime?)f.Time, cancellationToken);
        var end = to ?? await facts.MaxAsync(f => (DateTime?)f.Time, cancellationToken);
        if (start is null || end is null) return []; // No facts, so nothing can be derived.
        if (end < start) end = start;

        // A long range (a full-history recompute of a busy transponder) is rebuilt in chunks of about
        // ChunkPassings passings, each widened to whole clusters, so memory follows the chunk rather than the
        // transponder's whole history. Sessions never span clusters, so the result is the same as in one piece; all
        // chunks share the caller's transaction and transponder lock. Stored rows are swept over contiguous ranges,
        // so a row between two clusters is still removed.
        var hints = new List<RiderLiveHint>();
        var totals = new ChunkResult(default, 0, 0, 0, 0, 0, 0, [], []);
        var (anchorFrom, rowFrom) = (start.Value, start.Value);
        while (true)
        {
            var anchorTo = await ChunkEndAsync(facts, anchorFrom, end.Value, cancellationToken);
            var chunk = await RecomputeChunkAsync(transponderId, anchorFrom, anchorTo, rowFrom, dernyReason, cancellationToken);
            totals = totals.Add(chunk);
            if (chunk.ClusterEnd >= end.Value) break;
            // Stored times are whole microseconds: the next sweep starts strictly after this chunk's last instant.
            rowFrom = chunk.ClusterEnd.AddTicks(TimeSpan.TicksPerMicrosecond);
            var clusterEnd = chunk.ClusterEnd;
            anchorFrom = await facts.Where(f => f.Time > clusterEnd && f.Time <= end.Value)
                .MinAsync(f => (DateTime?)f.Time, cancellationToken) ?? end.Value;
        }
        hints.AddRange(totals.Hints.GroupBy(h => (h.RiderId, h.FacilityId))
            .Select(g => g.MaxBy(h => h.LatestPassingUtc)!));
        lastRun = totals;
        metrics.RecomputeCommitted(stopwatch.Elapsed.TotalMilliseconds, totals.Unresolved, totals.Rejected, totals.Changed,
            totals.Reviews);
        activity?.SetTag("Passings", totals.Passings);
        activity?.SetTag("Unresolved", totals.Unresolved);
        activity?.SetTag("RowsChanged", totals.Changed);
        activity?.SetTag("Chunks", totals.Chunks);
        return hints;
    }

    /// <summary>The end of the chunk starting at <paramref name="from"/>: the time of its last passing, or the range end.</summary>
    private async Task<DateTime> ChunkEndAsync(IQueryable<PassingFact> facts, DateTime from, DateTime end,
        CancellationToken cancellationToken)
    {
        var size = options.Value.ChunkPassings;
        // Two rows at most: the chunk's last passing and, if there is one, the passing after it within the range.
        var times = await facts.Where(f => f.Time >= from && f.Time <= end).OrderBy(f => f.Time)
            .Skip(size - 1).Take(2).Select(f => f.Time).ToListAsync(cancellationToken);
        return times.Count == 2 ? times[0] : end;
    }

    private sealed record ChunkResult(DateTime ClusterEnd, int Chunks, int Passings, int Unresolved, int Rejected, int Changed,
        int Reviews, IReadOnlyList<RiderLiveHint> Hints, IReadOnlyList<RiderTimeRange> Moved)
    {
        public ChunkResult Add(ChunkResult chunk) => new(chunk.ClusterEnd, Chunks + 1, Passings + chunk.Passings,
            Unresolved + chunk.Unresolved, Rejected + chunk.Rejected, Changed + chunk.Changed, Reviews + chunk.Reviews,
            [.. Hints, .. chunk.Hints], [.. Moved, .. chunk.Moved]);
    }

    /// <summary>
    /// Rebuilds the whole clusters around [anchorFrom, anchorTo] and diff-applies them against the stored rows from
    /// the earlier of <paramref name="rowFrom"/> and the cluster start to the cluster end. Saves and clears the
    /// change tracker, so the next chunk starts empty.
    /// </summary>
    private async Task<ChunkResult> RecomputeChunkAsync(Guid transponderId, DateTime anchorFrom, DateTime anchorTo,
        DateTime rowFrom, RecomputeReason dernyReason, CancellationToken cancellationToken)
    {
        var facts = storage.Set<PassingFact>().AsNoTracking().Where(f => f.TransponderId == transponderId);
        DateTime? start = anchorFrom;
        DateTime? end = anchorTo;

        // Expand to whole clusters of the transponder's passings (all facilities). Every facility session
        // lies inside one cluster, and clusters only grow, so every stored row lies inside one too. The cluster gap is
        // the longest session gap of any facility the cluster reaches; a longer one found while resolving widens it.
        var clusterGap = Gap;
        var clusterStart = start.Value;
        var clusterEnd = end.Value < clusterStart ? clusterStart : end.Value;
        var installations = new Dictionary<Guid, InstallationFacilityHistory>();
        var courses = new Dictionary<Guid, FacilityCourseHistory>();
        List<PassingFact> loaded;
        List<ResolvedPassing> resolved;
        Dictionary<Guid, (UnresolvedPassingReason Reason, Guid? FacilityId)> unresolvedFacts;
        while (true)
        {
            while (await facts.Where(f => f.Time < clusterStart && f.Time > clusterStart - clusterGap)
                       .MinAsync(f => (DateTime?)f.Time, cancellationToken) is { } earlier)
                clusterStart = earlier;
            while (await facts.Where(f => f.Time > clusterEnd && f.Time < clusterEnd + clusterGap)
                       .MaxAsync(f => (DateTime?)f.Time, cancellationToken) is { } later)
                clusterEnd = later;
            (loaded, resolved, unresolvedFacts) = await ResolveAsync(facts, clusterStart, clusterEnd, installations, courses,
                cancellationToken);
            var longest = resolved.Select(p => p.FacilityId).Distinct()
                .Select(facility => courses[facility].LongestSessionGap()).Append(clusterGap).Max();
            if (longest <= clusterGap) break;
            clusterGap = longest;
        }
        var unresolved = unresolvedFacts.Count;
        // Stored rows are swept from the end of the previous chunk, so none falls between two chunks.
        var rowStart = rowFrom < clusterStart ? rowFrom : clusterStart;
        var facilityKeys = await StatisticsFacilities.KeysAsync(storage, resolved.Select(p => p.FacilityId), cancellationToken);

        // Every configuration version that holds anywhere in the cluster; each entry uses the version holding at
        // its end time (plan §4.2). A definition edit committed after this read queues its own request.
        var versions = await storage.Set<StatisticsConfigVersion>().AsNoTracking()
            .Where(v => (v.ValidToUtc == null || v.ValidToUtc > clusterStart) && (v.ValidFromUtc == null || v.ValidFromUtc <= clusterEnd))
            .ToListAsync(cancellationToken);
        var configs = await storage.Set<StatisticsItemConfig>().AsNoTracking()
            .Select(c => new ConfigKeys(c.Id, c.Key, c.StatisticsItem.Key, c is MultiStatisticsItemConfig, c.StatisticsItem.Sport))
            .ToDictionaryAsync(c => c.Id, cancellationToken);
        var simpleVersions = versions.Where(v => configs.TryGetValue(v.StatisticsItemConfigId, out var config) && !config.Multi)
            .OrderBy(v => v.StatisticsItemConfigId).ThenBy(v => v.ValidFromUtc ?? DateTime.MinValue).ToList();
        var multiVersions = versions.Where(v => configs.TryGetValue(v.StatisticsItemConfigId, out var config) && config.Multi
                && v.ParentConfigId is { } parent && configs.ContainsKey(parent))
            .OrderBy(v => v.StatisticsItemConfigId).ThenBy(v => v.ValidFromUtc ?? DateTime.MinValue).ToList();
        var parentsWithMulti = multiVersions.Select(m => m.ParentConfigId).OfType<Guid>().ToHashSet();

        var storedSamples = await storage.Set<Sample>()
            .Where(s => s.TransponderId == transponderId && s.TimeStart >= rowStart && s.TimeEnd <= clusterEnd)
            .ToListAsync(cancellationToken);
        var storedEntries = await storage.Set<StatisticsEntry>()
            .Where(e => e.TransponderId == transponderId && e.TimeStart >= rowStart && e.TimeEnd <= clusterEnd)
            .ToListAsync(cancellationToken);
        var storedById = storedEntries.ToDictionary(e => e.Id);
        var storedSessions = await storage.Set<RidingSession>()
            .Where(s => s.TransponderId == transponderId && s.TimeStart >= rowStart && s.TimeEnd <= clusterEnd)
            .ToListAsync(cancellationToken);

        // Derny pacing (docs/derny-paced-plan.md): this transponder's own periods on track where it is a derny, derived
        // here, plus the stored periods of other dernies at the cluster's facilities. A derny whose periods change
        // queues the facility over the changed span (below), so entries computed before its passings arrived are
        // re-marked whatever the order.
        var builtSessions = SessionBuilder.Sessions(resolved, (facility, at) => courses[facility].SportAt(at));
        var dernyFacilities = (await storage.Set<DernyTransponder>().AsNoTracking()
            .Where(d => d.TransponderId == transponderId).Select(d => d.FacilityId).ToListAsync(cancellationToken)).ToHashSet();
        // Derny pacing applies only in sports that use it (track cycling); elsewhere a derny transponder is just a rider.
        var ownPresences = DernyPacing.Presences(builtSessions.Where(session => session.Sport.DernyPacing), dernyFacilities,
            options.Value.DernyGap);
        var sessionFacilities = builtSessions.Select(s => s.FacilityId).Distinct().ToList();
        var presences = (await storage.Set<DernyPresence>().AsNoTracking()
                .Where(p => p.TransponderId != transponderId && sessionFacilities.Contains(p.FacilityId)
                    && p.TimeEnd >= clusterStart && p.TimeStart <= clusterEnd)
                .ToListAsync(cancellationToken))
            .Concat(ownPresences).ToList();
        // Periods a facility admin left out of leaderboards (docs/leaderboard-exclusions-plan.md). A period saved after this
        // read queues its own request over the facility.
        var exclusions = await storage.Set<LeaderboardExclusion>().AsNoTracking()
            .Where(p => sessionFacilities.Contains(p.FacilityId) && p.EndsAtUtc > clusterStart && p.StartsAtUtc < clusterEnd)
            .ToListAsync(cancellationToken);
        var storedPresences = await storage.Set<DernyPresence>()
            .Where(p => p.TransponderId == transponderId && p.TimeStart >= rowStart && p.TimeEnd <= clusterEnd)
            .ToListAsync(cancellationToken);

        var now = time.GetUtcNow().UtcDateTime;
        var rejections = new List<DerivationRejection>();
        var samples = new List<Sample>();
        var sessions = new List<RidingSession>();
        var sessionFacts = new List<IReadOnlyList<PassingFact>>();
        var factsById = loaded.ToDictionary(f => f.PassingId);
        var entries = new List<StatisticsEntry>();
        var reviews = new List<ManualDecisionReview>();
        foreach (var session in builtSessions)
        {
            var sessionSamples = SessionBuilder.Samples(session, courses[session.FacilityId], facilityKeys[session.FacilityId], rejections);
            samples.AddRange(sessionSamples);
            sessions.Add(session.ToRow(sessionSamples));
            sessionFacts.Add(session.Passings.Select(p => factsById[p.PassingId]).ToList());
            var (sessionStart, sessionEnd) = (session.Start, session.End);
            var simple = new List<StatisticsEntry>();
            foreach (var version in simpleVersions.Where(v => v.Overlaps(sessionStart, sessionEnd)))
            {
                // Item sport filter: an item for another sport derives nothing here; each completion it would have
                // judged counts as a sport-mismatch rejection.
                if (configs[version.StatisticsItemConfigId].ItemSport is { } itemSport && itemSport != session.Sport.Sport)
                {
                    foreach (var completion in sessionSamples.Where(s => s.CoursePointEndId == version.CoursePointEnd && version.Contains(s.TimeEnd)))
                        rejections.Add(new(SportMismatch, completion.TimeEnd, version.StatisticsItemConfigId));
                    continue;
                }
                simple.AddRange(Versioned(version, EntryDerivation.Simple(SimpleConfig(version, configs), version.Bounds(),
                    sessionSamples, parentsWithMulti.Contains(version.StatisticsItemConfigId), rejections)));
            }
            reviews.AddRange(RecomputeDiff.CarryManualDecisions(storedById, simple, now));
            var multi = new List<StatisticsEntry>();
            foreach (var version in multiVersions.Where(v => v.Overlaps(sessionStart, sessionEnd)))
            {
                if (configs[version.StatisticsItemConfigId].ItemSport is { } itemSport && itemSport != session.Sport.Sport)
                    continue;
                if (version.DistanceMode == Interface.Data.StatisticsDistanceMode.CourseLayout
                    || simpleVersions.Any(p => p.StatisticsItemConfigId == version.ParentConfigId
                        && p.DistanceMode == Interface.Data.StatisticsDistanceMode.CourseLayout))
                    continue;
                var windows = Versioned(version, EntryDerivation.Multi(MultiConfig(version, configs), version.Bounds(), simple)).ToList();
                reviews.AddRange(RecomputeDiff.CarryManualDecisions(storedById, windows, now));
                // Before the set's best is chosen: a time that cannot rank must not hide the best one that can.
                Mark(windows, session);
                multi.AddRange(version.SetBestOnly ? EntryDerivation.SetBest(windows, sessionSamples) : windows);
            }
            Mark(simple, session);
            foreach (var entry in simple.Concat(multi)) entry.SessionId = session.Id;
            sessions[^1].ValidEntryCount = simple.Count(e => e.IsValid) + multi.Count(e => e.IsValid);
            entries.AddRange(simple);
            entries.AddRange(multi);
        }

        void Mark(IEnumerable<StatisticsEntry> marked, SessionPassings session)
        {
            foreach (var entry in marked)
            {
                entry.LeaderboardExclusion = LeaderboardExclusions.Of(session.FacilityId, entry.TimeStart, entry.TimeEnd, exclusions);
                entry.DernyPaced = session.Sport.DernyPacing
                    && (DernyPacing.IsPaced(session.FacilityId, entry.TimeStart, entry.TimeEnd, presences)
                        || LeaderboardExclusions.IsDerny(session.FacilityId, entry.TimeStart, entry.TimeEnd, exclusions));
            }
        }

        reviews.AddRange(RecomputeDiff.RemovedManualDecisions(storedEntries, entries.Select(e => e.Id).ToHashSet(), now));

        await ownership.ApplyOwnersAsync(transponderId, entries, sessions, cancellationToken);

        var samplePlan = RecomputeDiff.Samples(storedSamples, samples);
        var entryPlan = RecomputeDiff.Entries(storedEntries, entries);
        var sessionPlan = RecomputeDiff.Sessions(storedSessions, sessions);
        var presencePlan = DernyPacing.Diff(storedPresences, ownPresences);
        storage.RemoveRange(presencePlan.Deletes);
        storage.RemoveRange(entryPlan.Deletes);
        storage.RemoveRange(samplePlan.Deletes);
        storage.RemoveRange(sessionPlan.Deletes);
        // Deletes first: a row whose content moved to another deterministic ID never collides on a unique key.
        await storage.SaveChangesAsync(cancellationToken);
        storage.AddRange(sessionPlan.Inserts);
        storage.AddRange(samplePlan.Inserts);
        storage.AddRange(entryPlan.Inserts);
        storage.AddRange(reviews);
        storage.AddRange(presencePlan.Inserts);
        // Tracked as a job unless a live or replayed passing moved the period: those follow every derny lap.
        var dernyCause = dernyReason is RecomputeReason.Passing or RecomputeReason.Replay ? null
            : new RecomputeCause(RecomputeJobTrigger.DernyPeriods, transponderId);
        foreach (var span in presencePlan.Changed)
            StatisticsRecomputeScheduler.Facility(storage, span.FacilityId, dernyReason, dernyCause, span.From, span.To);
        await ApplyUnresolvedAsync(transponderId, rowStart, clusterEnd, loaded, unresolvedFacts, now, cancellationToken);
        var warning = batteryWarnings is null ? null
            : await batteryWarnings.DetectAsync(transponderId, sessions.Zip(sessionFacts), now, cancellationToken);
        await storage.SaveChangesAsync(cancellationToken);
        // In the recompute transaction: a rolled back step sends nothing (docs/session-export-plan.md, phase 3).
        if (events is not null) await events.EnqueueAsync(RidingSessionChanges.Select(sessionPlan, now, sessions, samplePlan), cancellationToken);
        storage.ChangeTracker.Clear();

        var changed = sessionPlan.Changed + samplePlan.Changed + entryPlan.Changed;
        if (presencePlan.Changed.Count > 0)
            logger.LogDebug("Derny {TransponderId} changed {Count} period(s) on track; queued their facilities", transponderId,
                presencePlan.Changed.Count);
        var hints = changed == 0 ? [] : LiveHints(sessions.Concat(sessionPlan.Deletes), now);
        if (warning is not null)
            logger.LogInformation("Session {SessionId} of transponder {TransponderId} read {Poor} of {Passings} passings poorly; "
                + "queued battery warning {WarningId}", warning.SessionId, transponderId, warning.PoorPassings, warning.Passings, warning.Id);
        if (reviews.Count > 0)
            logger.LogWarning("Recompute of transponder {TransponderId} surfaced {Count} manual decision(s) for review",
                transponderId, reviews.Count);
        logger.LogDebug("Recomputed transponder {TransponderId} over {Start:o}..{End:o}: {Passings} passings ({Unresolved} unresolved), " +
            "{Sessions} sessions, {Samples} samples, {Entries} entries, {Changed} rows changed, {Rejected} rejected candidates",
            transponderId, clusterStart, clusterEnd, loaded.Count, unresolved, sessions.Count, samples.Count, entries.Count, changed, rejections.Count);
        return new(clusterEnd, 1, loaded.Count, unresolved, rejections.Count, changed, reviews.Count, [.. hints], Moved(sessionPlan));
    }

    /// <summary>The time of every rider whose sessions were added, removed or given another window or owner, before and after.</summary>
    private static List<RiderTimeRange> Moved(RecomputeDiff.Plan<RidingSession> plan) =>
        plan.Inserts.Concat(plan.Deletes)
            .Concat(plan.Changes
                .Where(c => c.Before.TimeStart != c.After.TimeStart || c.Before.TimeEnd != c.After.TimeEnd
                    || c.Before.StatsProfileUserId != c.After.StatsProfileUserId)
                .SelectMany(c => new[] { c.Before, c.After }))
            .Where(s => s.StatsProfileUserId is not null)
            .Select(s => new RiderTimeRange(s.StatsProfileUserId!.Value, s.TimeStart, s.TimeEnd))
            .ToList();

    /// <summary>
    /// Works out the power bests of the moved sessions again, after the recompute committed. The recompute stands whatever
    /// happens here: a failure is logged and <see cref="SessionPowerSweepWorker"/> makes up for it.
    /// </summary>
    private async Task RefreshPowerBestsAsync(IReadOnlyList<RiderTimeRange> moved, CancellationToken cancellationToken)
    {
        try
        {
            await SessionPowerBests.RefreshCommittedAsync(storage, moved, time, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            storage.ChangeTracker.Clear();
            logger.LogWarning(exception, "Working out power bests after a recompute failed; the next sweep tries again.");
        }
    }

    /// <summary>Loads the transponder's facts in [start, end] and resolves each to its facility and course point at its time.</summary>
    private async Task<(List<PassingFact> Loaded, List<ResolvedPassing> Resolved,
        Dictionary<Guid, (UnresolvedPassingReason Reason, Guid? FacilityId)> Unresolved)> ResolveAsync(
        IQueryable<PassingFact> facts, DateTime start, DateTime end, Dictionary<Guid, InstallationFacilityHistory> installations,
        Dictionary<Guid, FacilityCourseHistory> courses, CancellationToken cancellationToken)
    {
        var loaded = await facts.Where(f => f.Time >= start && f.Time <= end).ToListAsync(cancellationToken);
        var resolved = new List<ResolvedPassing>(loaded.Count);
        var unresolvedFacts = new Dictionary<Guid, (UnresolvedPassingReason Reason, Guid? FacilityId)>();
        foreach (var fact in loaded)
        {

            if (!installations.TryGetValue(fact.InstallationId, out var installation))
                installations[fact.InstallationId] = installation = await configuration.GetInstallationAsync(fact.InstallationId, cancellationToken);
            if (installation.ResolveFacility(fact.Time) is not { } facilityId)
            {
                unresolvedFacts[fact.PassingId] = (UnresolvedPassingReason.NoFacility, null);
                continue;
            }
            if (!courses.TryGetValue(facilityId, out var course))
                courses[facilityId] = course = await configuration.GetFacilityCourseAsync(facilityId, cancellationToken);
            if (course.ResolveCoursePoint(fact.TimingPointId, fact.Time) is not { } coursePointId)
            {
                unresolvedFacts[fact.PassingId] = (UnresolvedPassingReason.NoCoursePoint, facilityId);
                continue;
            }
            resolved.Add(new(fact.PassingId, fact.TransponderId, fact.TimingPointId, fact.Time, facilityId, coursePointId));
        }
        return (loaded, resolved, unresolvedFacts);
    }

    /// <summary>
    /// One hint per owner and facility of the recomputed sessions that ended within the hint window. Entries carry the owner at
    /// their own time, but an ownership change inside a live session is rare enough that session owners suffice;
    /// the stream re-reads by owner anyway.
    /// </summary>
    private IReadOnlyCollection<RiderLiveHint> LiveHints(IEnumerable<RidingSession> sessions, DateTime now)
    {
        var since = now - liveOptions.Value.HintWindow;
        return sessions
            .Where(s => s.StatsProfileUserId is not null && s.TimeEnd >= since)
            .GroupBy(s => (Rider: s.StatsProfileUserId!.Value, s.FacilityId))
            .Select(g => new RiderLiveHint(g.Key.Rider, DateTime.SpecifyKind(g.Max(s => s.TimeEnd), DateTimeKind.Utc), g.Key.FacilityId))
            .ToList();
    }

    /// <summary>
    /// Makes the stored unresolved passings of the cluster match this recompute (plan §5.3), keeping the first
    /// detection time of rows that stay unresolved. The caller saves.
    /// </summary>
    private async Task ApplyUnresolvedAsync(Guid transponderId, DateTime clusterStart, DateTime clusterEnd,
        IReadOnlyList<PassingFact> loaded, IReadOnlyDictionary<Guid, (UnresolvedPassingReason Reason, Guid? FacilityId)> current,
        DateTime now, CancellationToken cancellationToken)
    {
        var stored = await storage.Set<UnresolvedPassing>()
            .Where(p => p.TransponderId == transponderId && p.Time >= clusterStart && p.Time <= clusterEnd)
            .ToDictionaryAsync(p => p.PassingId, cancellationToken);
        foreach (var (id, row) in stored)
        {
            if (!current.TryGetValue(id, out var state)) storage.Remove(row);
            else if (row.Reason != state.Reason || row.FacilityId != state.FacilityId)
                (row.Reason, row.FacilityId) = (state.Reason, state.FacilityId);
        }
        foreach (var fact in loaded)
        {
            if (stored.ContainsKey(fact.PassingId) || !current.TryGetValue(fact.PassingId, out var state)) continue;
            storage.Add(new UnresolvedPassing
            {
                PassingId = fact.PassingId, TransponderId = fact.TransponderId, InstallationId = fact.InstallationId,
                TimingPointId = fact.TimingPointId, Time = fact.Time, Reason = state.Reason, FacilityId = state.FacilityId,
                DetectedAtUtc = now
            });
        }
    }

    /// <summary>The rejection reason for a completion of an item whose sport differs from its session's.</summary>
    internal const string SportMismatch = "item sport differs from the session's sport";

    private sealed record ConfigKeys(Guid Id, int Key, int ItemKey, bool Multi, SportType? ItemSport);

    private static SimpleStatisticsItemConfig SimpleConfig(StatisticsConfigVersion version, IReadOnlyDictionary<Guid, ConfigKeys> configs)
    {
        var config = configs[version.StatisticsItemConfigId];
        return version.ToSimpleConfig(config.Key, config.ItemKey);
    }

    private static MultiStatisticsItemConfig MultiConfig(StatisticsConfigVersion version, IReadOnlyDictionary<Guid, ConfigKeys> configs)
    {
        var config = configs[version.StatisticsItemConfigId];
        return version.ToMultiConfig(config.Key, config.ItemKey, configs[version.ParentConfigId!.Value].Key);
    }

    /// <summary>The entries the version holds for (by end time), stamped with it.</summary>
    private static IEnumerable<StatisticsEntry> Versioned(StatisticsConfigVersion version, IEnumerable<StatisticsEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (!version.Contains(entry.TimeEnd)) continue;
            entry.StatisticsConfigVersionKey = version.Key;
            yield return entry;
        }
    }
}
