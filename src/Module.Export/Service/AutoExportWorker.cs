using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Model;
using VeloTime.Module.Export.Storage;

namespace VeloTime.Module.Export.Service;

/// <summary>
/// Looks at riders' sessions once they have closed (docs/session-export-plan.md, phase 3). A session not sent yet goes
/// to the rider's service when they have auto-export on and it started after they turned it on. A session sent before
/// whose samples or device recordings changed since (a recompute, a recording uploaded or deleted) gets its export
/// flagged out of date, and a done activity gets its title and description updated, since Strava can't replace an
/// activity's data; the description's device line keeps describing the file that was sent. Files are the merged activity with the session's device data (api/export-contract.md "Device data"). One session at a time, claimed with
/// <c>FOR UPDATE SKIP LOCKED</c>, so replicas never look at one twice.
/// </summary>
public sealed class AutoExportWorker(IServiceScopeFactory scopes, IOptions<AutoExportOptions> options, TimeProvider time,
    ILogger<AutoExportWorker> logger) : BackgroundService
{
    public const int MaximumAttempts = 8;
    /// <summary>How long to wait while an earlier export of the session is still being sent.</summary>
    public static readonly TimeSpan BusyDelay = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                worked = await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Auto-export worker iteration failed.");
            }
            if (!worked) await Task.Delay(options.Value.Idle, time, stoppingToken);
        }
    }

    /// <summary>Delivers the next due reconnect notice or looks at the next due session, if any. Returns whether there
    /// was one.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        if (await DeliverNoticeAsync(cancellationToken)) return true;
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<ExportDbContext>();
        var source = scope.ServiceProvider.GetRequiredService<IExportSessionSource>();
        var jobs = scope.ServiceProvider.GetRequiredService<ExportJobService>();
        var now = time.GetUtcNow().UtcDateTime;

        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var watch = await storage.SessionWatches
            .FromSql($"""
                SELECT * FROM export.session_watch
                WHERE due_at <= {now}
                ORDER BY due_at
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .SingleOrDefaultAsync(cancellationToken);
        if (watch is null) return false;

        ExportSessionData? data;
        try
        {
            data = await source.GetAsync(watch.UserId, watch.SessionId, lastAttempt: watch.Attempts + 1 >= MaximumAttempts, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            watch.Attempts++;
            watch.LastError = Truncate($"{exception.GetType().Name}: {exception.Message}");
            watch.UpdatedAt = now;
            if (watch.Attempts >= MaximumAttempts)
            {
                logger.LogWarning("Gave up on session {SessionId} for auto-export after {Attempts} failed reads: {Error}",
                    watch.SessionId, watch.Attempts, watch.LastError);
                storage.SessionWatches.Remove(watch);
            }
            else watch.DueAt = now + TimeSpan.FromMinutes(Math.Pow(2, watch.Attempts));
            await storage.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        var later = data is null
            ? await GoneAsync(storage, watch, now, cancellationToken)
            : await LookAsync(storage, jobs, watch, data, now, cancellationToken);
        if (later is not null)
        {
            watch.DueAt = later.Value;
            watch.UpdatedAt = now;
        }
        else storage.SessionWatches.Remove(watch);
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Acts on one closed session. Returns when to look again, or null when done with it.</summary>
    private async Task<DateTime?> LookAsync(ExportDbContext storage, ExportJobService jobService, ExportSessionWatch watch,
        ExportSessionData data, DateTime now, CancellationToken cancellationToken)
    {
        var session = data.Detail.Session;
        // Still open (it grew since the event): look again once it closes.
        var closes = (session.ClosesAt ?? session.TimeEnd + TimeSpan.FromHours(1)).UtcDateTime + options.Value.SettleDelay;
        if (closes > now) return closes;
        // Too many samples to read them all: neither a file nor a fingerprint would match the session.
        if (data.Samples.Truncated) return null;

        var provider = ExportProviders.Strava;
        // Shared lock, taken after the watch and before any job (the order manual sends use too): turning auto-export
        // off waits for this look, and a look after it sees the setting off.
        var connection = await storage.Connections
            .FromSql($"SELECT * FROM export.connection WHERE user_id = {watch.UserId} AND provider = {provider} FOR SHARE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        var earlier = await storage.Jobs.Where(j => j.UserId == watch.UserId && j.SessionId == watch.SessionId && j.Provider == provider)
            .ToListAsync(cancellationToken);
        if (earlier.Any(j => j.Status is ExportJobStatus.Queued or ExportJobStatus.Processing)) return now + BusyDelay;

        var hash = ExportContentHash.Of(session, data.Samples, data.Device);
        var sent = earlier.Where(j => j.Status is ExportJobStatus.Done or ExportJobStatus.Duplicate).ToList();
        if (sent.Count > 0)
        {
            foreach (var job in sent)
            {
                if (ExportContentHash.Matches(job.ContentHash, session, data.Samples, data.Device))
                {
                    // Unchanged: leave the rider's own title alone.
                    if (job.OutOfDateAt is null) continue;
                    // A later recompute brought the session back to what was sent: the text follows it back below.
                    job.OutOfDateAt = null;
                    job.UpdatedAt = now;
                }
                else if (job.OutOfDateAt is null)
                {
                    job.OutOfDateAt = now;
                    job.UpdatedAt = now;
                    logger.LogInformation("Export {JobId} of session {SessionId} is out of date after a recompute or a device recording change", job.Id, watch.SessionId);
                }
                // Strava keeps the uploaded data; only the title and description can follow the recompute (or come back
                // with the session). The device line describes the file that was sent, so it stays as sent: a recording
                // added or deleted since is in a new file only after Send again.
                // Without the conditions read, a rewrite would drop the line already sent.
                if (data.ConditionsUnread || job.Status != ExportJobStatus.Done || string.IsNullOrEmpty(job.RemoteActivityId)
                    || connection is not { Status: ExportConnectionStatus.Connected, Text: { } text }) continue;
                var texts = ExportActivityText.Rebuild(session, data.Samples, data.FacilityName, text, job.Description, data.Conditions);
                if (texts.Name == job.Name && texts.Description == job.Description) continue;
                (job.Name, job.Description) = (texts.Name, texts.Description);
                job.UpdateDueAt = now;
                job.UpdatedAt = now;
            }
            return null;
        }

        // Sent automatically only once: a failed or deleted export is the rider's to send again.
        if (earlier.Count > 0 || data.Samples.Samples.Count == 0
            || connection is not { AutoExport: true, Status: ExportConnectionStatus.Connected, Text: { } settings }
            || connection.AutoExportFrom is not { } from || session.TimeStart.UtcDateTime < from || session.ValidEntryCount == 0)
            return null;

        var lapPoints = await storage.LapPointChoices.AsNoTracking()
            .Where(choice => choice.UserId == watch.UserId && choice.FacilityId == session.FacilityId)
            .Select(choice => choice.CoursePointIds)
            .SingleOrDefaultAsync(cancellationToken);
        var activity = ExportActivityBuilder.Build(session, data.Samples, data.Course, data.Device, lapPoints, data.Conditions);
        var file = FitActivityWriter.Write(activity);
        var description = ExportActivityText.Build(session, data.Samples, data.FacilityName, settings, data.Device, data.Conditions);
        if (await jobService.QueueAutomaticAsync(watch.UserId, watch.SessionId, provider, file, description, hash, activity.HasPositions,
                cancellationToken))
            logger.LogInformation("Queued automatic export of session {SessionId}", watch.SessionId);
        return null;
    }

    /// <summary>
    /// The session no longer exists for the rider (merged away by a recompute, or moved to another rider): what was sent
    /// matches no session, so its exports are out of date. Reads the current state rather than trusting the Removed event,
    /// so a late event for a session that came back changes nothing; waits while an export is still being sent.
    /// </summary>
    private async Task<DateTime?> GoneAsync(ExportDbContext storage, ExportSessionWatch watch, DateTime now,
        CancellationToken cancellationToken)
    {
        var earlier = await storage.Jobs.Where(j => j.UserId == watch.UserId && j.SessionId == watch.SessionId)
            .ToListAsync(cancellationToken);
        if (earlier.Any(j => j.Status is ExportJobStatus.Queued or ExportJobStatus.Processing)) return now + BusyDelay;
        foreach (var job in earlier.Where(j => j.Status is ExportJobStatus.Done or ExportJobStatus.Duplicate && j.OutOfDateAt is null))
        {
            job.OutOfDateAt = now;
            job.UpdatedAt = now;
            logger.LogInformation("Export {JobId} is out of date: session {SessionId} is gone", job.Id, watch.SessionId);
        }
        return null;
    }

    /// <summary>Tells one rider whose connection needs reconnecting (marked by <see cref="ExportConnectionService"/>).</summary>
    private async Task<bool> DeliverNoticeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IExportNoticeSender>() is not { } sender) return false;
        var storage = scope.ServiceProvider.GetRequiredService<ExportDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var connection = await storage.Connections
            .FromSql($"""
                SELECT * FROM export.connection
                WHERE reconnect_notice_id IS NOT NULL AND reconnect_notice_due_at <= {now}
                ORDER BY reconnect_notice_due_at
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return false;
        try
        {
            if (connection.Status == ExportConnectionStatus.ReconnectNeeded)
                await sender.SendReconnectNeededAsync(connection.ReconnectNoticeId!.Value, connection.UserId, connection.Provider, now,
                    cancellationToken);
            connection.ReconnectNoticeId = null;
            connection.ReconnectNoticeDueAt = null;
            connection.ReconnectNoticeAttempts = 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            connection.ReconnectNoticeAttempts++;
            if (connection.ReconnectNoticeAttempts >= MaximumAttempts)
            {
                logger.LogWarning(exception, "Gave up telling rider {UserId} to reconnect {Provider} after {Attempts} attempts",
                    connection.UserId, connection.Provider, connection.ReconnectNoticeAttempts);
                connection.ReconnectNoticeId = null;
                connection.ReconnectNoticeDueAt = null;
            }
            else
            {
                connection.ReconnectNoticeDueAt = now + TimeSpan.FromMinutes(Math.Pow(2, connection.ReconnectNoticeAttempts));
                logger.LogWarning(exception, "Could not tell rider {UserId} to reconnect {Provider} (attempt {Attempts})",
                    connection.UserId, connection.Provider, connection.ReconnectNoticeAttempts);
            }
        }
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static string Truncate(string value) => value.Length <= 500 ? value : value[..500];
}
