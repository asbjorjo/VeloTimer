using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>
/// Works out session power bests that are missing or out of date (<see cref="SessionPowerBests.StaleAsync"/>): every session
/// with a recording after the first deployment, and whatever a crash, a failed refresh or the release before left behind.
/// Runs shortly after start and then every <see cref="Interval"/>, in the live processor only; usually it finds nothing.
/// Repeats and several replicas are harmless.
/// </summary>
public sealed class SessionPowerSweepWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SessionPowerSweepWorker> logger)
    : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(15), clock, stoppingToken);
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Looking for out-of-date session power bests failed; trying again next round.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One round. Returns how many stale sessions or rows it found.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        List<RiderTimeRange> stale;
        await using (var scope = scopes.CreateAsyncScope())
            stale = await SessionPowerBests.StaleAsync(scope.ServiceProvider.GetRequiredService<StatisticsDbContext>(), cancellationToken);
        foreach (var rider in stale.GroupBy(r => r.UserId))
        {
            // One rider's failure does not keep the others waiting.
            await using var scope = scopes.CreateAsyncScope();
            try
            {
                await SessionPowerBests.RefreshCommittedAsync(scope.ServiceProvider.GetRequiredService<StatisticsDbContext>(), rider, clock,
                    cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Working out the power bests of rider {RiderId} failed; trying again next round.", rider.Key);
            }
        }
        if (stale.Count > 0) logger.LogInformation("Worked out the power bests of {Count} session(s) again.", stale.Count);
        return stale.Count;
    }
}
