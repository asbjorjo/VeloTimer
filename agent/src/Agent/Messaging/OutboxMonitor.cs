using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VeloTime.Agent.Storage;

namespace VeloTime.Agent.Messaging;

/// <summary>
/// Samples <c>agent.smb_outbox</c> (pending count, oldest undelivered age, aborted count) into <see cref="Metrics"/>
/// every <see cref="MessageBusOptions.OutboxSampleInterval"/>. A growing pending count with a steady enqueue rate means
/// delivery cannot keep up; a growing oldest age with nothing sent means delivery is blocked.
/// </summary>
internal sealed class OutboxMonitor(
    IDbContextFactory<AgentDbContext> contexts,
    Metrics metrics,
    TimeSpan interval,
    ILogger<OutboxMonitor> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval, time);
        do
        {
            try
            {
                await SampleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                metrics.OutboxSampleFailed();
                logger.LogWarning(exception, "Agent outbox sample failed");
            }
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        } while (true);
    }

    public async Task SampleAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var row = (await context.Database.SqlQueryRaw<OutboxRow>("""
            SELECT count(*) FILTER (WHERE NOT delivery_complete AND NOT delivery_aborted) AS "Pending",
                   count(*) FILTER (WHERE delivery_aborted) AS "Aborted",
                   min(timestamp) FILTER (WHERE NOT delivery_complete AND NOT delivery_aborted) AS "Oldest"
            FROM agent.smb_outbox
            """).ToListAsync(cancellationToken)).Single();
        var oldest = row.Oldest is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : (DateTime?)null;
        metrics.ObserveOutbox(row.Pending, row.Aborted, oldest, time.GetUtcNow().UtcDateTime);
    }

    private sealed record OutboxRow(long Pending, long Aborted, DateTime? Oldest);
}
