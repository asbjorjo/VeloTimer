using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Met;

namespace VeloTime.Module.Conditions.Api;

/// <summary>
/// Runs a <see cref="MetForecastFetcher"/> round every <see cref="MetForecastOptions.Interval"/>. Off when
/// <c>Conditions:Met:Enabled</c> is false or no contact is configured: MET's terms require one in the User-Agent.
/// </summary>
internal sealed class MetForecastWorker(IServiceScopeFactory scopes, IOptions<MetForecastOptions> options,
    ILogger<MetForecastWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("MET forecasts are switched off (Conditions:Met:Enabled).");
            return;
        }
        if (string.IsNullOrWhiteSpace(settings.Contact))
        {
            logger.LogWarning("MET forecasts are not fetched: set Conditions:Met:Contact to the email or website MET's terms ask for.");
            return;
        }
        // Replicas starting together do not all look at the same moment.
        await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5, 30)), stoppingToken);
        using var timer = new PeriodicTimer(settings.Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var fetched = await scope.ServiceProvider.GetRequiredService<MetForecastFetcher>().RunAsync(stoppingToken);
                if (fetched > 0) logger.LogInformation("Fetched MET forecasts for {Count} facilities.", fetched);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "A MET forecast round failed; trying again next round.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
