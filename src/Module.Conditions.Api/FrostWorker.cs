using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Frost;

namespace VeloTime.Module.Conditions.Api;

/// <summary>
/// Runs a <see cref="FrostFetcher"/> round every <see cref="FrostOptions.Interval"/>. Off when
/// <c>Conditions:Frost:Enabled</c> is false or no client id is configured.
/// </summary>
internal sealed class FrostWorker(IServiceScopeFactory scopes, IOptions<FrostOptions> options, ILogger<FrostWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!FrostFetcher.Configured(settings))
        {
            logger.LogInformation("MET observations are not fetched: Conditions:Frost is switched off or has no client id.");
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5, 30)), stoppingToken);
        using var timer = new PeriodicTimer(settings.Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var fetched = await scope.ServiceProvider.GetRequiredService<FrostFetcher>().RunAsync(stoppingToken);
                if (fetched > 0) logger.LogInformation("Fetched MET observations for {Count} facilities.", fetched);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "A MET observations round failed; trying again next round.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
