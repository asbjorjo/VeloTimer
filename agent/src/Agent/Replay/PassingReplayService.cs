using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SlimMessageBus;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Control;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Model;
using VeloTime.Agent.Service;
using VeloTime.Agent.Storage;

namespace VeloTime.Agent.Replay;

/// <summary>
/// Accepts, validates and runs passing replays. One replay runs at a time per agent: a request while one is accepted
/// or running is rejected as <c>Busy</c>. While the agent is paused (<see cref="AgentPauseState"/>) a request is
/// rejected as <c>Paused</c>, and a running replay holds before its next chunk until the agent is resumed. Every state change is stored in <c>agent.replay_request</c> and reported
/// with <see cref="PassingReplayStatusV1"/> in the same outbox transaction.
/// </summary>
public sealed class PassingReplayService(
    IServiceScopeFactory scopes,
    AgentStoreReplayCapabilityProvider agentStore,
    SourceReplayCapabilityProvider source,
    IOutboxBacklog backlog,
    AgentPauseState pause,
    IOptionsMonitor<ReplayOptions> options,
    ILogger<PassingReplayService> log,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private int outstanding;

    /// <summary>Whether a replay is accepted or running.</summary>
    public bool IsBusy => Volatile.Read(ref outstanding) > 0;

    /// <summary>
    /// Handles a command: reports the stored result of a command seen before, otherwise validates it and either
    /// rejects it or stores it as accepted. Returns the request to run, or null when there is nothing to run.
    /// </summary>
    public async Task<ReplayRequest?> AcceptAsync(ReplayPassingsCommandV1 command, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var existing = await storage.Set<ReplayRequest>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.RequestId == command.RequestId, cancellationToken);
        if (existing is not null)
        {
            // A redelivered command: report what happened instead of running again.
            log.LogInformation("Replay {RequestId} was already handled ({State}); reporting its result again.",
                existing.RequestId, existing.State);
            if (existing.IsFinished) await ReportAsync(existing, existing.State, cancellationToken);
            return null;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var reason = await ValidateAsync(command, now, cancellationToken);
        var reserved = reason is null && Interlocked.CompareExchange(ref outstanding, 1, 0) == 0;
        if (reason is null && !reserved) reason = PassingReplayRejectionReasons.Busy;

        var request = new ReplayRequest
        {
            RequestId = command.RequestId,
            Mode = command.Mode,
            FromUtc = AsUtc(command.FromUtc),
            ToUtc = AsUtc(command.ToUtc),
            LoopIds = [.. command.LoopIds ?? []],
            ReceivedAtUtc = now,
            State = reason is null ? PassingReplayStates.Accepted : PassingReplayStates.Rejected,
            Reason = reason,
            UpdatedAtUtc = now
        };
        try
        {
            await SaveAndReportAsync(request, isNew: true, cancellationToken);
        }
        catch
        {
            if (reserved) Interlocked.Decrement(ref outstanding);
            throw;
        }
        if (reason is not null)
        {
            log.LogWarning("Rejected replay {RequestId} ({Mode} {From:o} to {To:o}): {Reason}.",
                command.RequestId, command.Mode, command.FromUtc, command.ToUtc, reason);
            return null;
        }
        log.LogInformation("Accepted replay {RequestId} ({Mode} {From:o} to {To:o}).", command.RequestId, command.Mode,
            command.FromUtc, command.ToUtc);
        return request;
    }

    /// <summary>
    /// Returns replays a restart interrupted, reserved so new requests are rejected as <c>Busy</c> until they finish.
    /// They continue from their checkpoint when they have one, otherwise from the start, which is safe: Timing counts
    /// passings it already has as duplicates.
    /// </summary>
    public async Task<IReadOnlyList<ReplayRequest>> ReserveInterruptedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var interrupted = await storage.Set<ReplayRequest>().AsNoTracking()
            .Where(r => r.State == PassingReplayStates.Accepted || r.State == PassingReplayStates.Running)
            .OrderBy(r => r.ReceivedAtUtc)
            .ToListAsync(cancellationToken);
        if (interrupted.Count > 0) Interlocked.Add(ref outstanding, interrupted.Count);
        return interrupted;
    }

    private async Task<string?> ValidateAsync(ReplayPassingsCommandV1 command, DateTime now, CancellationToken cancellationToken)
    {
        // The platform checked against an earlier capability report; this check against current capabilities wins.
        if (now > AsUtc(command.ExpiresAtUtc)) return PassingReplayRejectionReasons.Expired;
        // An operator who paused the agent to stop traffic gets no replayed passings either.
        if (pause.IsPaused) return PassingReplayRejectionReasons.Paused;
        PassingReplayCapability? capability;
        switch (command.Mode)
        {
            case PassingReplayModes.AgentStore when options.CurrentValue.AgentStoreEnabled:
                capability = await agentStore.DescribeAsync(cancellationToken);
                break;
            case PassingReplayModes.Source when source.Source is not null:
                capability = source.Describe();
                if (capability is null) return PassingReplayRejectionReasons.SourceUnavailable;
                break;
            default:
                return PassingReplayRejectionReasons.UnsupportedMode;
        }
        if (command.FromUtc >= command.ToUtc) return PassingReplayRejectionReasons.InvalidRange;
        if (capability.MaxRange is { } max && command.ToUtc - command.FromUtc > max) return PassingReplayRejectionReasons.RangeTooLong;
        var named = command.LoopIds is { Count: > 0 } ids ? ids.Distinct().ToList() : null;
        if (named is not null && !capability.SupportsLoopFilter) return PassingReplayRejectionReasons.LoopFilterUnsupported;
        // No loops named means every loop. One that is away, or that the agent did not list, would silently be missing
        // from the result. Checked before retention, which may be about to change once the loop's source is back.
        var reported = capability.Loops ?? [];
        var covered = reported.Where(l => named is null || named.Contains(l.LoopId)).ToList();
        if (covered.Any(l => !l.Available) || (reported.Count > 0 && named?.Any(id => reported.All(l => l.LoopId != id)) == true))
            return PassingReplayRejectionReasons.LoopUnavailable;
        var (from, to) = (AsUtc(command.FromUtc), AsUtc(command.ToUtc));
        if (capability.OldestAvailableUtc is { } oldest && to <= AsUtc(oldest)) return PassingReplayRejectionReasons.OutOfRetention;
        // Several loops must all cover the whole range; a single loop may be cut short. The agent store is exempt: its
        // oldest time is only its first passing, not a limit of the store.
        var single = (named?.Count ?? reported.Count) == 1;
        if (!single && command.Mode == PassingReplayModes.Source
            && (from < AsUtc(capability.OldestAvailableUtc ?? DateTime.MinValue) || covered.Any(l => l.OldestAvailableUtc is { } o && from < AsUtc(o))))
            return PassingReplayRejectionReasons.LoopsNotCovered;
        if (covered.Any(l => l.OldestAvailableUtc is { } o && to <= AsUtc(o))) return PassingReplayRejectionReasons.OutOfRetention;
        return null;
    }

    /// <summary>
    /// Publishes every passing in the request's range in chunks, waiting for the outbox to drain before each chunk so
    /// live passings are never queued behind more than about one chunk. <c>AgentStore</c> reads <c>agent.passing</c>;
    /// <c>Source</c> reads the agent's <see cref="IPassingReplaySource"/> and stores what is missing. Each chunk commits
    /// with the request's counts and checkpoint. Cancellation (shutdown) leaves the request running so it resumes on
    /// the next start.
    /// </summary>
    public async Task RunAsync(ReplayRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var isSource = request.Mode == PassingReplayModes.Source;
            var replaySource = isSource
                ? source.Source ?? throw new InvalidOperationException("The agent has no passing replay source.")
                : null;
            var resuming = request.CheckpointTime is not null && (!isSource || replaySource!.ReadsInTimeOrder);
            if (!resuming)
            {
                request.Read = request.Published = request.NewInAgentStore = request.Rejected = 0;
                request.RejectReasons = new(StringComparer.Ordinal);
                request.CheckpointTime = null;
                request.CheckpointId = null;
            }
            else
            {
                log.LogInformation("Replay {RequestId} continues after its checkpoint {Checkpoint:o}.", request.RequestId, request.CheckpointTime);
            }
            request.Reason = null;
            request.State = PassingReplayStates.Running;
            await SaveAndReportAsync(request, isNew: false, cancellationToken);
            var progress = new Progress(time.GetUtcNow());

            if (replaySource is null) await RunAgentStoreAsync(request, progress, cancellationToken);
            else await RunSourceAsync(request, replaySource, progress, cancellationToken);

            request.State = PassingReplayStates.Completed;
            await SaveAndReportAsync(request, isNew: false, cancellationToken);
            log.LogInformation("Replay {RequestId} completed: {Read} passings read, {Published} published, {New} new in the agent store, {Rejected} rejected.",
                request.RequestId, request.Read, request.Published, request.NewInAgentStore, request.Rejected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.LogInformation("Replay {RequestId} stopped by shutdown after {Published} passings; it resumes on the next start.",
                request.RequestId, request.Published);
            throw;
        }
        catch (SourceStoppedException stopped)
        {
            if (stopped.Reason == PassingReplayFailureReasons.Timeout)
                log.LogWarning("Replay {RequestId} stopped after {MaxDuration} (Agent:Replay:SourceMaxDuration) with {Published} passings published.",
                    request.RequestId, options.CurrentValue.SourceMaxDuration, request.Published);
            else
                log.LogWarning(stopped.InnerException, "Replay {RequestId} failed ({Reason}) after {Published} passings; what was read is published.",
                    request.RequestId, stopped.Reason, request.Published);
            request.State = PassingReplayStates.Failed;
            request.Reason = stopped.Reason;
            await SaveAndReportAsync(request, isNew: false, CancellationToken.None);
        }
        catch (Exception exception)
        {
            log.LogError(exception, "Replay {RequestId} failed after {Published} passings.", request.RequestId, request.Published);
            request.State = PassingReplayStates.Failed;
            request.Reason = Truncate(exception.Message, 500);
            await SaveAndReportAsync(request, isNew: false, CancellationToken.None);
        }
        finally
        {
            Interlocked.Decrement(ref outstanding);
        }
    }

    private sealed class Progress(DateTimeOffset start)
    {
        public DateTimeOffset LastReport { get; set; } = start;

        /// <summary>Earliest start of the next chunk under <see cref="ReplayOptions.MaxPassingsPerSecond"/>.</summary>
        public DateTimeOffset NextChunkAt { get; set; } = start;
    }

    private int ChunkSize => Math.Max(1, options.CurrentValue.ChunkSize);

    private async Task RunAgentStoreAsync(ReplayRequest request, Progress progress, CancellationToken cancellationToken)
    {
        var afterTime = request.CheckpointTime;
        var afterId = request.CheckpointId ?? Guid.Empty;
        while (true)
        {
            await WaitForOutboxAsync(request, progress, cancellationToken);
            List<Passing> chunk;
            // One size per chunk: the setting may change while the chunk is published.
            var chunkSize = ChunkSize;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var storage = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
                chunk = await ReadChunkAsync(storage, request, afterTime, afterId, chunkSize, cancellationToken);
            }
            if (chunk.Count == 0) break;
            afterTime = chunk[^1].Time;
            afterId = chunk[^1].Id;
            await PublishChunkAsync(request, chunk, storeIfAbsent: false, afterTime, afterId, null, progress, cancellationToken);
            if (chunk.Count < chunkSize) break;
            await Task.Delay(options.CurrentValue.ChunkPause, time, cancellationToken);
        }
    }

    private async Task RunSourceAsync(ReplayRequest request, IPassingReplaySource replaySource, Progress progress,
        CancellationToken cancellationToken)
    {
        var chunkSize = ChunkSize;
        // Passings sharing one time stay in one chunk, so a checkpoint covers every passing up to it.
        var maxTies = chunkSize * 10;
        var checkpointing = replaySource.ReadsInTimeOrder;
        var from = checkpointing && request.CheckpointTime is { } checkpoint ? checkpoint.AddTicks(1) : request.FromUtc;
        if (from >= request.ToUtc) return;
        var loops = request.LoopIds;
        var range = new PassingReplayRange(from, request.ToUtc, loops.Count == 0 ? null : loops);
        var chunk = new List<Passing>(chunkSize);
        DateTime? latest = null;
        var dropped = 0;
        var rejectsSinceFlush = new Dictionary<string, int>(StringComparer.Ordinal);
        var rejects = new Dictionary<string, int>(StringComparer.Ordinal);

        async Task FlushAsync(DateTime? checkpointTime)
        {
            await WaitForOutboxAsync(request, progress, cancellationToken);
            await PublishChunkAsync(request, chunk, storeIfAbsent: true, checkpointTime, null, rejectsSinceFlush, progress, cancellationToken);
            chunk.Clear();
            rejectsSinceFlush.Clear();
            await Task.Delay(options.CurrentValue.ChunkPause, time, cancellationToken);
        }

        // The library bounds a source that never ends (issue #162); shutdown still wins over the deadline.
        var maxDuration = options.CurrentValue.SourceMaxDuration is { } max && max > TimeSpan.Zero ? max : Timeout.InfiniteTimeSpan;
        using var deadline = new CancellationTokenSource(maxDuration, time);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        SourceStoppedException? stopped = null;
        IAsyncEnumerator<PassingReplayItem>? records = null;
        Task<bool>? abandoned = null;

        SourceStoppedException Stop(Exception exception)
        {
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            return exception switch
            {
                OperationCanceledException when deadline.IsCancellationRequested =>
                    new SourceStoppedException(PassingReplayFailureReasons.Timeout, exception),
                PassingReplaySourceUnavailableException =>
                    new SourceStoppedException(PassingReplayFailureReasons.SourceUnavailable, exception),
                _ => new SourceStoppedException(Truncate(exception.Message, 500), exception)
            };
        }

        try
        {
            try
            {
                records = replaySource.ReadAsync(range, reading.Token).GetAsyncEnumerator(reading.Token);
            }
            catch (Exception exception)
            {
                stopped = Stop(exception);
            }
            while (stopped is null)
            {
                PassingReplayItem item;
                try
                {
                    reading.Token.ThrowIfCancellationRequested();
                    var move = records!.MoveNextAsync();
                    bool more;
                    if (move.IsCompleted) more = move.GetAwaiter().GetResult();
                    else
                    {
                        // A source that ignores the token must not hold the replay: stop waiting for it.
                        var pending = move.AsTask();
                        try { more = await pending.WaitAsync(reading.Token); }
                        catch (OperationCanceledException) when (!pending.IsCompleted) { abandoned = pending; throw; }
                    }
                    if (!more) break;
                    item = records.Current;
                }
                catch (Exception exception)
                {
                    stopped = Stop(exception);
                    break;
                }

                if (item.Passing is not { } passing)
                {
                    var reason = item.RejectReason ?? "unknown";
                    rejectsSinceFlush[reason] = rejectsSinceFlush.GetValueOrDefault(reason) + 1;
                    rejects[reason] = rejects.GetValueOrDefault(reason) + 1;
                    continue;
                }
                var at = AsUtc(passing.Time);
                if (at < from || at >= request.ToUtc || (loops.Count > 0 && !loops.Contains(passing.LoopId)))
                {
                    dropped++;
                    continue;
                }
                if (checkpointing && latest is { } seen && at < seen)
                {
                    log.LogWarning("Replay {RequestId}: the source said it reads in time order but went back from {Latest:o} to {Time:o}; " +
                        "this run keeps no checkpoint and a restart begins again from the start.", request.RequestId, seen, at);
                    checkpointing = false;
                    request.CheckpointTime = null;
                    await SaveAndReportAsync(request, isNew: false, cancellationToken);
                }
                if (chunk.Count >= chunkSize)
                {
                    var last = AsUtc(chunk[^1].Time);
                    if (!checkpointing) await FlushAsync(null);
                    else if (at != last) await FlushAsync(last);
                    // Too many passings at one time: everything before it is done.
                    else if (chunk.Count >= maxTies) await FlushAsync(last.AddTicks(-1));
                }
                chunk.Add(passing);
                latest = latest is { } l && l > at ? l : at;
            }
        }
        finally
        {
            if (abandoned is not null)
            {
                _ = abandoned.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                log.LogWarning("Replay {RequestId}: the source did not stop when its read was cancelled; it was abandoned.", request.RequestId);
            }
            else if (records is not null)
            {
                try { await records.DisposeAsync(); }
                catch (Exception exception) { log.LogWarning(exception, "Replay {RequestId}: disposing the source reader failed.", request.RequestId); }
            }
        }

        // Publish what was read, also when the source stopped: publishing is idempotent. A stopped replay does not
        // resume, so it keeps no checkpoint for the partial chunk.
        if (chunk.Count > 0 || rejectsSinceFlush.Count > 0)
            await FlushAsync(stopped is null && checkpointing && chunk.Count > 0 ? AsUtc(chunk[^1].Time) : request.CheckpointTime);
        if (dropped > 0)
            log.LogWarning("Replay {RequestId}: the source returned {Dropped} passings outside the requested range or loops; they were skipped.",
                request.RequestId, dropped);
        if (rejects.Count > 0)
            log.LogWarning("Replay {RequestId}: the agent rejected {Rejected} records it could not map to passings: {Reasons}.",
                request.RequestId, rejects.Values.Sum(), string.Join("; ", rejects.OrderByDescending(r => r.Value).Select(r => $"{r.Key} ({r.Value})")));
        if (stopped is not null) throw stopped;
    }

    /// <summary>The source stopped before the end of its range; <see cref="Reason"/> becomes the <c>Failed</c> reason.</summary>
    private sealed class SourceStoppedException(string reason, Exception inner) : Exception(inner.Message, inner)
    {
        public string Reason { get; } = reason;
    }

    /// <summary>
    /// Waits until the agent is not paused, the replay is within <see cref="ReplayOptions.MaxPassingsPerSecond"/> and the
    /// outbox has room for another chunk.
    /// </summary>
    private async Task WaitForOutboxAsync(ReplayRequest request, Progress progress, CancellationToken cancellationToken)
    {
        var maxPending = Math.Max(1, options.CurrentValue.MaxPendingOutbox ?? ChunkSize);
        cancellationToken.ThrowIfCancellationRequested();
        await HoldWhilePausedAsync(request, cancellationToken);
        var early = progress.NextChunkAt - time.GetUtcNow();
        if (early > TimeSpan.Zero)
            await Task.Delay(early, time, cancellationToken);
        while (await backlog.PendingAsync(cancellationToken) > maxPending)
            await Task.Delay(options.CurrentValue.ChunkPause, time, cancellationToken);
        // A pause that arrived while the outbox drained.
        await HoldWhilePausedAsync(request, cancellationToken);
    }

    /// <summary>
    /// Holds a running replay while the agent is paused. The request stays <c>Running</c> with reason <c>Paused</c>,
    /// reported once on hold and cleared on resume, so the platform shows why it is not moving. A restart while held
    /// continues from the checkpoint as usual.
    /// </summary>
    private async Task HoldWhilePausedAsync(ReplayRequest request, CancellationToken cancellationToken)
    {
        if (!pause.IsPaused) return;
        log.LogInformation("Replay {RequestId} holds after {Published} passings: the agent is paused.", request.RequestId, request.Published);
        request.Reason = PassingReplayRejectionReasons.Paused;
        await SaveAndReportAsync(request, isNew: false, cancellationToken);
        // A pause can arrive again between the resume and the next chunk.
        while (pause.IsPaused) await pause.WaitUntilResumedAsync(cancellationToken);
        log.LogInformation("Replay {RequestId} continues: the agent was resumed.", request.RequestId);
        request.Reason = null;
        await SaveAndReportAsync(request, isNew: false, cancellationToken);
    }

    /// <summary>Enqueues a chunk and, in the same transaction, the request's new counts and checkpoint.</summary>
    private async Task PublishChunkAsync(ReplayRequest request, List<Passing> chunk, bool storeIfAbsent, DateTime? checkpointTime,
        Guid? checkpointId, IReadOnlyDictionary<string, int>? rejects, Progress progress, CancellationToken cancellationToken)
    {
        var before = (request.Read, request.Published, request.NewInAgentStore, request.Rejected, request.CheckpointTime, request.CheckpointId, request.UpdatedAtUtc);
        var reasonsBefore = new Dictionary<string, int>(request.RejectReasons, StringComparer.Ordinal);
        var rejected = rejects?.Values.Sum() ?? 0;
        var published = storeIfAbsent ? chunk.DistinctBy(p => p.Id).Count() : chunk.Count;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<MessagingService>().ReplayChunkAsync(chunk, request.RequestId, storeIfAbsent,
                (storage, inserted) =>
                {
                    request.Read += chunk.Count;
                    request.Published += published;
                    request.NewInAgentStore += inserted;
                    request.Rejected += rejected;
                    if (rejects is not null) request.AddRejects(rejects);
                    request.CheckpointTime = checkpointTime;
                    request.CheckpointId = checkpointId;
                    request.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
                    storage.Update(request);
                }, cancellationToken);
        }
        catch
        {
            (request.Read, request.Published, request.NewInAgentStore, request.Rejected, request.CheckpointTime, request.CheckpointId, request.UpdatedAtUtc) = before;
            request.RejectReasons = reasonsBefore;
            throw;
        }
        // Pace the replay so it cannot fill the topic faster than the replay lane drains it.
        if (options.CurrentValue.MaxPassingsPerSecond is > 0 and var rate && published > 0)
        {
            var now = time.GetUtcNow();
            var from = progress.NextChunkAt > now - TimeSpan.FromSeconds(1) ? progress.NextChunkAt : now;
            progress.NextChunkAt = from + TimeSpan.FromSeconds(published / (double)rate);
        }
        if (time.GetUtcNow() - progress.LastReport >= options.CurrentValue.ProgressInterval)
        {
            await SaveAndReportAsync(request, isNew: false, cancellationToken);
            progress.LastReport = time.GetUtcNow();
        }
    }

    private static async Task<List<Passing>> ReadChunkAsync(AgentDbContext storage, ReplayRequest request, DateTime? afterTime,
        Guid afterId, int chunkSize, CancellationToken cancellationToken)
    {
        var query = storage.Set<Passing>().AsNoTracking()
            .Where(p => p.Time >= request.FromUtc && p.Time < request.ToUtc);
        if (request.LoopIds.Count > 0)
        {
            var loops = request.LoopIds;
            query = query.Where(p => loops.Contains(p.LoopId));
        }
        if (afterTime is { } after)
            query = query.Where(p => p.Time > after || (p.Time == after && p.Id.CompareTo(afterId) > 0));
        return await query.OrderBy(p => p.Time).ThenBy(p => p.Id).Take(chunkSize).ToListAsync(cancellationToken);
    }

    private async Task SaveAndReportAsync(ReplayRequest request, bool isNew, CancellationToken cancellationToken)
    {
        request.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        if (isNew) storage.Add(request);
        else storage.Update(request);
        await bus.Publish(Status(request, request.State, request.UpdatedAtUtc), cancellationToken: cancellationToken);
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        storage.Entry(request).State = EntityState.Detached;
    }

    private async Task ReportAsync(ReplayRequest request, string state, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>()
            .Publish(Status(request, state, time.GetUtcNow().UtcDateTime), cancellationToken: cancellationToken);
    }

    private static PassingReplayStatusV1 Status(ReplayRequest request, string state, DateTime reportedAt) =>
        new(request.RequestId, reportedAt, state, request.Read, request.Published, request.NewInAgentStore, request.Rejected, request.Reason,
            request.RejectReasons.Count == 0 ? null : request.RejectReasonList());

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}
