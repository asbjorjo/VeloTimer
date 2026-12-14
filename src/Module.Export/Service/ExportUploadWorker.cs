using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Polly;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Model;
using VeloTime.Module.Export.Storage;
using VeloTime.Module.Export.Strava;

namespace VeloTime.Module.Export.Service;

/// <summary>
/// Sends queued exports to Strava and follows each upload until Strava has made the activity
/// (docs/session-export-plan.md "Strava specifics"). One job at a time, claimed with <c>FOR UPDATE SKIP LOCKED</c>
/// so replicas never send a job twice; waits whole windows while the Strava pause, shared through
/// <c>export.rate_limit</c>, holds.
/// </summary>
public sealed class ExportUploadWorker(IServiceScopeFactory scopes, StravaRateLimit rateLimit, TimeProvider time,
    ILogger<ExportUploadWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    public const int MaximumAttempts = 5;
    public const int MaximumPolls = 60;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                await ShareRateLimitAsync(stoppingToken);
                if (!rateLimit.Paused)
                {
                    worked = await RunOnceAsync(stoppingToken);
                    await ShareRateLimitAsync(stoppingToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Export upload worker iteration failed.");
            }
            if (!worked) await Task.Delay(Idle, time, stoppingToken);
        }
    }

    /// <summary>
    /// Merges this replica's Strava pause with the shared one in <c>export.rate_limit</c>: the later of the two wins in
    /// both places, in one statement (safe behind a transaction-mode pooler).
    /// </summary>
    public async Task ShareRateLimitAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<ExportDbContext>();
        var local = rateLimit.PausedUntil == DateTimeOffset.MinValue ? DateTime.UnixEpoch : rateLimit.PausedUntil.UtcDateTime;
        var shared = await storage.Database.SqlQuery<DateTime>($"""
            INSERT INTO export.rate_limit (provider, paused_until) VALUES ({StravaRateLimit.Provider}, {local})
            ON CONFLICT (provider) DO UPDATE SET paused_until = GREATEST(export.rate_limit.paused_until, EXCLUDED.paused_until)
            RETURNING paused_until AS "Value"
            """).ToListAsync(cancellationToken);
        if (shared.Count == 1) rateLimit.Pause(new DateTimeOffset(DateTime.SpecifyKind(shared[0], DateTimeKind.Utc)));
    }

    /// <summary>Works the next due job, if any. Returns whether there was one.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<ExportDbContext>();
        var connections = scope.ServiceProvider.GetRequiredService<ExportConnectionService>();
        var strava = scope.ServiceProvider.GetRequiredService<StravaClient>();
        var now = time.GetUtcNow().UtcDateTime;

        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var job = await storage.Jobs
            .FromSql($"""
                SELECT * FROM export.job
                WHERE status IN ('Queued', 'Processing') AND next_attempt_at <= {now}
                ORDER BY next_attempt_at
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .SingleOrDefaultAsync(cancellationToken);
        if (job is null) return false;

        var connection = await connections.LockAsync(job.UserId, job.Provider, skipLocked: true, cancellationToken);
        if (connection is null && await storage.Connections.AnyAsync(c => c.UserId == job.UserId && c.Provider == job.Provider, cancellationToken))
        {
            // Being reconnected, disconnected or refreshed for another job: try again shortly with the fresh grant.
            job.NextAttemptAt = now + PollInterval;
            job.UpdatedAt = now;
        }
        else if (connection is not { Status: ExportConnectionStatus.Connected })
        {
            Finish(job, ExportJobStatus.Failed, "Connect Strava again on your account page, then send the session again.", now);
        }
        else
        {
            try
            {
                var token = await connections.AccessTokenAsync(connection, cancellationToken);
                if (rateLimit.Paused)
                {
                    // The token refresh itself can reach the headroom: wait instead of calling Strava again.
                    job.NextAttemptAt = rateLimit.PausedUntil.UtcDateTime;
                    job.UpdatedAt = now;
                }
                else if (job.Status == ExportJobStatus.Queued) await UploadAsync(strava, token, job, now, cancellationToken);
                else await PollAsync(strava, token, job, now, cancellationToken);
            }
            catch (StravaException exception) when (exception.Unauthorized)
            {
                if (connection.Status == ExportConnectionStatus.Connected) await connections.MarkReconnectNeededAsync(connection, cancellationToken);
                Finish(job, ExportJobStatus.Failed, "Strava refused the connection. Connect Strava again on your account page.", now);
            }
            catch (System.Security.Cryptography.CryptographicException exception)
            {
                // The stored grant can't be read (key ring lost or rotated away): only a new connect fixes it.
                logger.LogWarning("Export {JobId}: stored Strava grant unreadable ({Message}).", job.Id, exception.Message);
                if (connection.Status == ExportConnectionStatus.Connected) await connections.MarkReconnectNeededAsync(connection, cancellationToken);
                Finish(job, ExportJobStatus.Failed, "Strava refused the connection. Connect Strava again on your account page.", now);
            }
            catch (StravaException exception) when (exception.RateLimited)
            {
                job.NextAttemptAt = rateLimit.PausedUntil.UtcDateTime;
                job.UpdatedAt = now;
            }
            catch (StravaException exception) when (exception.Permanent)
            {
                logger.LogWarning("Strava refused export {JobId}: {Message}", job.Id, exception.Message);
                Finish(job, ExportJobStatus.Failed, "Strava did not accept the file.", now);
            }
            catch (Exception exception) when (exception is StravaException or HttpRequestException or ExecutionRejectedException
                or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                job.Attempts++;
                if (job.Attempts >= MaximumAttempts) Finish(job, ExportJobStatus.Failed, "Strava could not be reached. Try again later.", now);
                else
                {
                    job.NextAttemptAt = now + TimeSpan.FromMinutes(Math.Pow(2, job.Attempts));
                    job.UpdatedAt = now;
                }
                logger.LogInformation("Export {JobId} attempt {Attempt} failed: {Message}", job.Id, job.Attempts, exception.Message);
            }
        }

        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static async Task UploadAsync(StravaClient strava, string token, ExportJob job, DateTime now, CancellationToken cancellationToken)
    {
        if (job.File is not { Length: > 0 } file)
        {
            Finish(job, ExportJobStatus.Failed, "The file is gone. Send the session again.", now);
            return;
        }
        var upload = await strava.UploadAsync(token, file, job.Format, job.Name, job.Description, job.ExternalId, cancellationToken, job.HasPositions);
        job.UploadId = upload.Id;
        job.Attempts = 0;
        job.Polls = 0;
        Apply(job, upload, now);
    }

    private static async Task PollAsync(StravaClient strava, string token, ExportJob job, DateTime now, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(job.UploadId))
        {
            job.Status = ExportJobStatus.Queued;
            job.NextAttemptAt = now;
            return;
        }
        var upload = await strava.GetUploadAsync(token, job.UploadId, cancellationToken);
        job.Polls++;
        Apply(job, upload, now);
        if (job.Status == ExportJobStatus.Processing && job.Polls >= MaximumPolls)
            Finish(job, ExportJobStatus.Failed, "Strava took too long to process the file. Check your Strava activities.", now);
    }

    private static void Apply(ExportJob job, StravaUpload upload, DateTime now)
    {
        if (upload.DuplicateOf is { } duplicate)
        {
            job.RemoteActivityId = duplicate.Length > 0 ? duplicate : null;
            Finish(job, ExportJobStatus.Duplicate, null, now);
        }
        else if (upload.Failed) Finish(job, ExportJobStatus.Failed, Truncate(upload.Error!), now);
        else if (upload.Ready)
        {
            job.RemoteActivityId = upload.ActivityId;
            Finish(job, ExportJobStatus.Done, null, now);
        }
        else
        {
            job.Status = ExportJobStatus.Processing;
            job.NextAttemptAt = now + PollInterval;
            job.UpdatedAt = now;
        }
    }

    private static void Finish(ExportJob job, ExportJobStatus status, string? error, DateTime now)
    {
        job.Status = status;
        job.Error = error;
        job.File = null;
        job.UpdatedAt = now;
    }

    private static string Truncate(string value) => value.Length <= 500 ? value : value[..500];
}
