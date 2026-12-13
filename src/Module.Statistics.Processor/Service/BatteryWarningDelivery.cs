using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>Sends one battery warning as a notice to its owner. Idempotent on the warning id.</summary>
public interface IBatteryWarningSender
{
    Task SendAsync(TransponderBatteryWarning warning, DateTime startsAtUtc, DateTime endsAtUtc, CancellationToken cancellationToken);
}

/// <summary>Sends through the Notifications API with the processor's service account (<c>notifications.send</c>).</summary>
public sealed class NotificationsBatteryWarningSender(INotificationsClient notifications) : IBatteryWarningSender
{
    public Task SendAsync(TransponderBatteryWarning warning, DateTime startsAtUtc, DateTime endsAtUtc, CancellationToken cancellationToken)
    {
        var (english, norwegian) = BatteryWarnings.Text(warning);
        return notifications.SendUserNotificationAsync(warning.Id, new SendUserNotificationRequest(
            warning.UserId.ToString("D"),
            new NotificationContentDTO(new(english.Title, english.Body), new(norwegian.Title, norwegian.Body)),
            NotificationSeverity.Warning,
            new DateTimeOffset(startsAtUtc, TimeSpan.Zero),
            new DateTimeOffset(endsAtUtc, TimeSpan.Zero)), cancellationToken);
    }
}

/// <summary>
/// Delivers pending battery warnings, oldest first, retrying failures with backoff until
/// <see cref="BatteryWarningOptions.DeliveryGiveUp"/>, and prunes old rows. Row locks with SKIP LOCKED keep replicas apart.
/// PostgreSQL only.
/// </summary>
public sealed class BatteryWarningDeliveryService(StatisticsDbContext storage, IBatteryWarningSender sender,
    IOptions<BatteryWarningOptions> options, ILogger<BatteryWarningDeliveryService> logger, TimeProvider? timeProvider = null)
{
    private const int BatchSize = 20;
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    /// <summary>Delivers due warnings. Returns how many were handled (delivered, failed or abandoned).</summary>
    public async Task<int> DeliverDueAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var due = await storage.Set<TransponderBatteryWarning>()
            .FromSql($"""
                SELECT * FROM statistics.transponder_battery_warning
                WHERE delivered_at_utc IS NULL AND abandoned_at_utc IS NULL AND (not_before_utc IS NULL OR not_before_utc <= {now})
                ORDER BY detected_at_utc LIMIT {BatchSize} FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        foreach (var warning in due)
        {
            if (now - warning.DetectedAtUtc > settings.DeliveryGiveUp)
            {
                warning.AbandonedAtUtc = now;
                logger.LogWarning("Gave up delivering battery warning {WarningId} after {Attempts} attempts: {Error}",
                    warning.Id, warning.Attempts, warning.LastError);
                continue;
            }
            try
            {
                await sender.SendAsync(warning, warning.DetectedAtUtc, warning.DetectedAtUtc + settings.NoticeDuration, cancellationToken);
                warning.DeliveredAtUtc = now;
                warning.LastError = null;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                warning.Attempts++;
                var delay = TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, Math.Min(warning.Attempts - 1, 10)), 3600));
                warning.NotBeforeUtc = now + delay;
                var error = $"{exception.GetType().Name}: {exception.Message}";
                warning.LastError = error.Length > 2000 ? error[..2000] : error;
                logger.LogWarning(exception, "Could not deliver battery warning {WarningId} (attempt {Attempts}); retrying in {Delay}",
                    warning.Id, warning.Attempts, delay);
            }
        }
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        storage.ChangeTracker.Clear();
        return due.Count;
    }

    /// <summary>Deletes delivered and abandoned warnings older than the retention (never inside the cooldown).</summary>
    public Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var keep = settings.Retention > settings.Cooldown ? settings.Retention : settings.Cooldown;
        var before = time.GetUtcNow().UtcDateTime - keep;
        return storage.Set<TransponderBatteryWarning>()
            .Where(w => (w.DeliveredAtUtc != null || w.AbandonedAtUtc != null) && w.DetectedAtUtc < before)
            .ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Runs <see cref="BatteryWarningDeliveryService"/> every <see cref="BatteryWarningOptions.DeliveryPollInterval"/>.</summary>
public sealed class BatteryWarningDeliveryWorker(IServiceScopeFactory scopes, IOptions<BatteryWarningOptions> options,
    ILogger<BatteryWarningDeliveryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastPrune = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var delivery = scope.ServiceProvider.GetRequiredService<BatteryWarningDeliveryService>();
                var handled = await delivery.DeliverDueAsync(stoppingToken);
                if (DateTime.UtcNow - lastPrune > PruneInterval)
                {
                    await delivery.PruneAsync(stoppingToken);
                    lastPrune = DateTime.UtcNow;
                }
                if (handled > 0) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Battery warning delivery step failed; retrying in {Delay}", options.Value.DeliveryPollInterval);
            }
            try { await Task.Delay(options.Value.DeliveryPollInterval, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
