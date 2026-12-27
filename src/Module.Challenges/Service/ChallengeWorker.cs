using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VeloTime.Module.Challenges.Service;

/// <summary>Keeps the standings of started challenges up to date, finishes them, and tells riders about their trophies. Runs in every replica of the API.</summary>
public sealed class ChallengeWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ChallengeWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var refreshed = await TryAsync<ChallengeRefresher>((refresher, ct) => refresher.RunOnceAsync(ct), "Refreshing a challenge failed.", stoppingToken);
                var told = await TryAsync<TrophyNotices>((notices, ct) => notices.SendOneAsync(ct), "Sending a trophy notice failed.", stoppingToken);
                if (!refreshed && !told) await Task.Delay(Idle, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }

    /// <summary>What failed is due again when its lease ends.</summary>
    private async Task<bool> TryAsync<T>(Func<T, CancellationToken, Task<bool>> work, string failure, CancellationToken ct) where T : notnull
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await work(scope.ServiceProvider.GetRequiredService<T>(), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "{Failure}", failure);
            return false;
        }
    }
}
