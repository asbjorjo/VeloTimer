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
    IOptions<ReplayOptions> options,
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
            case PassingReplayModes.AgentStore when options.Value.AgentStoreEnabled:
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
        if (capability.OldestAvailableUtc is { } oldest && AsUtc(command.ToUtc) <= AsUtc(oldest)) return PassingReplayRejectionReasons.OutOfRetention;
        if (command.LoopIds is { Count: > 0 } && !capability.SupportsLoopFilter) return PassingReplayRejectionReasons.LoopFilterUnsupported;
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
                request.Read = request.Published = request.NewInAgentStore = 0;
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
            log.LogInformation("Replay {RequestId} completed: {Read} passings read, {Published} published, {New} new in the agent store.",
                request.RequestId, request.Read, request.Published, request.NewInAgentStore);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.LogInformation("Replay {RequestId} stopped by shutdown after {Published} passings; it resumes on the next start.",
                request.RequestId, request.Published);
            throw;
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
    }

    private int ChunkSize => Math.Max(1, options.Value.ChunkSize);

    private async Task RunAgentStoreAsync(ReplayRequest request, Progress progress, CancellationToken cancellationToken)
    {
        var afterTime = request.CheckpointTime;
        var afterId = request.CheckpointId ?? Guid.Empty;
        while (true)
        {
            await WaitForOutboxAsync(request, cancellationToken);
            List<Passing> chunk;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var storage = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
                chunk = await ReadChunkAsync(storage, request, afterTime, afterId, ChunkSize, cancellationToken);
            }
            if (chunk.Count == 0) break;
            afterTime = chunk[^1].Time;
            afterId = chunk[^1].Id;
            await PublishChunkAsync(request, chunk, storeIfAbsent: false, afterTime, afterId, progress, cancellationToken);
            if (chunk.Count < ChunkSize) break;
            await Task.Delay(options.Value.ChunkPause, time, cancellationToken);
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

        async Task FlushAsync(DateTime? checkpointTime)
        {
            await WaitForOutboxAsync(request, cancellationToken);
            await PublishChunkAsync(request, chunk, storeIfAbsent: true, checkpointTime, null, progress, cancellationToken);
            chunk.Clear();
            await Task.Delay(options.Value.ChunkPause, time, cancellationToken);
        }

        await foreach (var passing in replaySource.ReadAsync(range, cancellationToken).WithCancellation(cancellationToken))
        {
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
        if (chunk.Count > 0) await FlushAsync(checkpointing ? AsUtc(chunk[^1].Time) : null);
        if (dropped > 0)
            log.LogWarning("Replay {RequestId}: the source returned {Dropped} passings outside the requested range or loops; they were skipped.",
                request.RequestId, dropped);
    }

    /// <summary>Waits until the agent is not paused and the outbox has room for another chunk.</summary>
    private async Task WaitForOutboxAsync(ReplayRequest request, CancellationToken cancellationToken)
    {
        var maxPending = Math.Max(1, options.Value.MaxPendingOutbox ?? ChunkSize);
        cancellationToken.ThrowIfCancellationRequested();
        await HoldWhilePausedAsync(request, cancellationToken);
        while (await backlog.PendingAsync(cancellationToken) > maxPending)
            await Task.Delay(options.Value.ChunkPause, time, cancellationToken);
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
        Guid? checkpointId, Progress progress, CancellationToken cancellationToken)
    {
        var before = (request.Read, request.Published, request.NewInAgentStore, request.CheckpointTime, request.CheckpointId, request.UpdatedAtUtc);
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
                    request.CheckpointTime = checkpointTime;
                    request.CheckpointId = checkpointId;
                    request.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
                    storage.Update(request);
                }, cancellationToken);
        }
        catch
        {
            (request.Read, request.Published, request.NewInAgentStore, request.CheckpointTime, request.CheckpointId, request.UpdatedAtUtc) = before;
            throw;
        }
        if (time.GetUtcNow() - progress.LastReport >= options.Value.ProgressInterval)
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
        new(request.RequestId, reportedAt, state, request.Read, request.Published, request.NewInAgentStore, request.Reason);

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}
