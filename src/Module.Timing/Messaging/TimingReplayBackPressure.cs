using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Messaging;

/// <summary>Counts undelivered rows in <c>timing.smb_outbox</c>, up to a limit.</summary>
public interface ITimingOutboxBacklog
{
    /// <summary>The number of pending outbox messages, counting at most <paramref name="limit"/>.</summary>
    Task<int> PendingAsync(int limit, CancellationToken cancellationToken);
}

public sealed class TimingOutboxBacklog(IServiceScopeFactory scopes) : ITimingOutboxBacklog
{
    public async Task<int> PendingAsync(int limit, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
        // Bounded, so a large backlog costs no more to count than the limit.
        return (await storage.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM (
                SELECT 1 FROM timing.smb_outbox
                WHERE NOT delivery_complete AND NOT delivery_aborted
                LIMIT {limit}) pending
            """).ToListAsync(cancellationToken)).Single();
    }
}

/// <summary>
/// Holds replayed passings back while the shared Timing outbox is busy, so live <c>PassingRecordedV1</c> events never
/// queue behind a replay's backlog (production cluster plan, Part 3). Both lanes write to <c>timing.smb_outbox</c>; the
/// replay lane waits while more than <c>Timing:Replay:MaxPendingOutbox</c> (default 500) messages are undelivered. With
/// outbox batches of 100 that keeps live events about a second behind at most. The count is shared by every consumer
/// in the host and refreshed at most once per <see cref="CheckInterval"/>.
/// </summary>
public sealed class TimingReplayBackPressure(
    ITimingOutboxBacklog backlog,
    IConfiguration configuration,
    ILogger<TimingReplayBackPressure> logger,
    TimeProvider? timeProvider = null)
{
    public const string MaxPendingOutboxKey = "Timing:Replay:MaxPendingOutbox";
    public const int DefaultMaxPendingOutbox = 500;
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly int maxPending = Math.Max(1, configuration.GetValue(MaxPendingOutboxKey, DefaultMaxPendingOutbox));
    private DateTimeOffset checkedAt = DateTimeOffset.MinValue;
    private bool open;

    public int MaxPending => maxPending;

    /// <summary>Returns once the outbox has at most <see cref="MaxPending"/> undelivered messages.</summary>
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        var waited = false;
        while (!await IsOpenAsync(cancellationToken))
        {
            if (!waited)
            {
                logger.LogDebug("Timing outbox has more than {MaxPending} pending messages; replayed passings wait", maxPending);
                waited = true;
            }
            await Task.Delay(CheckInterval, time, cancellationToken);
        }
    }

    private async Task<bool> IsOpenAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = time.GetUtcNow();
            if (now - checkedAt >= CheckInterval)
            {
                open = await backlog.PendingAsync(maxPending + 1, cancellationToken) <= maxPending;
                checkedAt = now;
            }
            return open;
        }
        finally
        {
            gate.Release();
        }
    }
}
