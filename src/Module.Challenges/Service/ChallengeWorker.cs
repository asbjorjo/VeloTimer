using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VeloTime.Module.Challenges.Service;

/// <summary>Keeps the standings of started challenges up to date and finishes them. Runs in every replica of the API.</summary>
public sealed class ChallengeWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ChallengeWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                worked = await scope.ServiceProvider.GetRequiredService<ChallengeRefresher>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                // The challenge it held is due again when its lease ends.
                logger.LogError(e, "Refreshing a challenge failed.");
            }
            if (worked) continue;
            try { await Task.Delay(Idle, clock, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
