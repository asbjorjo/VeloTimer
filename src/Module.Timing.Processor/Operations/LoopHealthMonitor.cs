using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Module.Common.Operations;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Operations;

public sealed class LoopHealthMonitorOptions
{
    public const string Section = "Timing:Operations";

    /// <summary>How often the loop health gauges are refreshed from the database.</summary>
    [Range(typeof(TimeSpan), "00:00:05", "01:00:00")]
    public TimeSpan SampleInterval { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Samples every active loop's health (status age, recent noise, low-signal share, time sync) into the Timing loop
/// gauges. Every replica samples the same database, so dashboards and alerts should aggregate with max.
/// See docs/timing-loop-health-runbook.md.
/// </summary>
public sealed class LoopHealthMonitor(
    IServiceScopeFactory scopes,
    Metrics metrics,
    IOptions<LoopHealthMonitorOptions> options,
    ILogger<LoopHealthMonitor> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // A failed sample leaves the gauges on the last good one.
        MonitorLoop.RunAsync(options.Value.SampleInterval, time, SampleAsync,
            exception => logger.LogWarning(exception, "Loop health sample failed"), stoppingToken);

    public async Task SampleAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var now = time.GetUtcNow().UtcDateTime;
        var loops = await scope.ServiceProvider.GetRequiredService<LoopHealthQuery>().ReadAsync(now, cancellationToken);
        metrics.ObserveLoopHealth(loops, now);
    }
}
