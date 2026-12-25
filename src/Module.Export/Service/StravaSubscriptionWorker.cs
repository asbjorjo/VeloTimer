using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using VeloTime.Module.Export.Storage;
using VeloTime.Module.Export.Strava;

namespace VeloTime.Module.Export.Service;

/// <summary>What <see cref="StravaSubscriptionWorker.EnsureAsync"/> found or did.</summary>
public enum StravaSubscriptionOutcome { NotManaged, Busy, Present, Created, Replaced }

/// <summary>
/// Keeps the Strava app's one push subscription pointing at this environment when
/// <see cref="StravaOptions.ManageWebhookSubscription"/> is on (docs/guides/session-export.md): creates it, or deletes one
/// that points elsewhere and creates it here. Runs once after startup, when the WebUI can answer Strava's callback
/// check, and retries with backoff until it succeeds. One replica does it at a time (advisory lock).
/// </summary>
public sealed class StravaSubscriptionWorker(IServiceScopeFactory scopes, IOptions<StravaOptions> options, TimeProvider time,
    ILogger<StravaSubscriptionWorker> logger) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromHours(1);
    private const long LockKey = 0x5374726176615375; // "StravaSu"

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Managed) return;
        var delay = StartDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(delay, time, stoppingToken);
            try
            {
                // Busy: another replica holds the lock; check again later, in case it stopped halfway.
                if (await EnsureAsync(stoppingToken) != StravaSubscriptionOutcome.Busy) return;
            }
            catch (Exception exception) when (exception is StravaException or HttpRequestException or ExecutionRejectedException
                or System.Text.Json.JsonException or Npgsql.NpgsqlException
                or TaskCanceledException && !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Strava push subscription check failed ({Message}); trying again in {Delay}.", exception.Message, delay);
            }
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaximumBackoff.Ticks));
        }
    }

    private bool Managed => options.Value is { ManageWebhookSubscription: true, Configured: true, WebhookCallbackUrl: not null };

    /// <summary>Makes the app's subscription point at this environment's callback.</summary>
    public async Task<StravaSubscriptionOutcome> EnsureAsync(CancellationToken cancellationToken)
    {
        if (!Managed) return StravaSubscriptionOutcome.NotManaged;
        var settings = options.Value;
        var callback = settings.WebhookCallbackUrl!;
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<ExportDbContext>();
        var strava = scope.ServiceProvider.GetRequiredService<StravaClient>();
        // Transaction-scoped, so it is safe behind a transaction-mode pooler; another replica holding it is doing the work.
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var locked = await storage.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({LockKey}) AS \"Value\"")
            .SingleAsync(cancellationToken);
        if (!locked) return StravaSubscriptionOutcome.Busy;

        var existing = await strava.GetPushSubscriptionsAsync(cancellationToken);
        if (existing.Any(s => s.CallbackUrl == callback))
        {
            logger.LogInformation("Strava push subscription {Id} already points here.", existing.First(s => s.CallbackUrl == callback).Id);
            return StravaSubscriptionOutcome.Present;
        }
        foreach (var other in existing)
        {
            // Never log the callback: it carries the verify token.
            logger.LogInformation("Deleting Strava push subscription {Id}, which points at another environment.", other.Id);
            await strava.DeletePushSubscriptionAsync(other.Id, cancellationToken);
        }
        var id = await strava.CreatePushSubscriptionAsync(callback, settings.WebhookVerifyToken!, cancellationToken);
        logger.LogInformation("Created Strava push subscription {Id}.", id);
        await transaction.CommitAsync(cancellationToken);
        return existing.Count > 0 ? StravaSubscriptionOutcome.Replaced : StravaSubscriptionOutcome.Created;
    }
}
