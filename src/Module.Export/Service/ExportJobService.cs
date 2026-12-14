using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Model;
using VeloTime.Module.Export.Storage;

namespace VeloTime.Module.Export.Service;

public enum QueueExportError
{
    Invalid,
    NotConnected,
    AlreadyExported,
}

public sealed class QueueExportException(QueueExportError error, string message) : Exception(message)
{
    public QueueExportError Error { get; } = error;
}

/// <summary>Queues and lists a rider's session exports. One live export per session and service: a new one is
/// refused while one is queued, processing or done, and allowed after it failed or the activity was deleted. A done one
/// gives way when the rider sends again on purpose (<see cref="QueueSessionExportRequest.Again"/>).</summary>
public sealed class ExportJobService(ExportDbContext storage, ExportConnectionService connections, TimeProvider time,
    Microsoft.Extensions.Options.IOptions<AutoExportOptions>? autoExport = null)
{
    public static readonly IReadOnlyList<string> Formats = ["fit"];

    public async Task<ExportJobDTO> QueueAsync(Guid userId, Guid sessionId, QueueSessionExportRequest request, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty || !ExportProviders.All.Contains(request.Provider) || !Formats.Contains(request.Format)
            || request.File is not { Length: > 0 and <= ExportLimits.MaximumFileBytes }
            || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > ExportLimits.MaximumNameLength
            || request.Description?.Length > ExportLimits.MaximumDescriptionLength
            || string.IsNullOrWhiteSpace(request.ContentHash) || request.ContentHash.Length > 64)
            throw new QueueExportException(QueueExportError.Invalid,
                $"Send a known provider, the fit format, a file of at most {ExportLimits.MaximumFileBytes} bytes, a name of at most {ExportLimits.MaximumNameLength} characters, a description of at most {ExportLimits.MaximumDescriptionLength} and a content hash.");
        if (!connections.Configured(request.Provider))
            throw new QueueExportException(QueueExportError.NotConnected, "Export to this service is not set up.");
        var connection = await storage.Connections.AsNoTracking()
            .SingleOrDefaultAsync(c => c.UserId == userId && c.Provider == request.Provider, cancellationToken);
        if (connection is not { Status: ExportConnectionStatus.Connected })
            throw new QueueExportException(QueueExportError.NotConnected, "Connect the service on your account page first.");
        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        // A session sent by hand may still be open, and growing sends no event: look at it again once it closes, so the
        // export is checked against the final session (the worker reschedules while it is open). First, so this takes the
        // watch, the connection and the jobs in the order the auto-export worker does (no deadlock between them).
        if (autoExport?.Value.Available == true)
            await RidingSessionChangedHandler.WatchAsync(storage, sessionId, userId, now, now, now, cancellationToken);
        // The rider's language and units, so titles Export writes later (updates after a recompute) read the same way.
        if (ExportTextOptions.IsValid(request.Text))
            await storage.Connections.Where(c => c.UserId == userId && c.Provider == request.Provider)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(c => c.TextLanguage, request.Text!.Language)
                    .SetProperty(c => c.TextNumberLocale, request.Text.NumberLocale)
                    .SetProperty(c => c.TextDistanceUnit, request.Text.DistanceUnit)
                    .SetProperty(c => c.TextSpeedUnit, request.Text.SpeedUnit), cancellationToken);
        var earlier = storage.Jobs.Where(j => j.UserId == userId && j.SessionId == sessionId && j.Provider == request.Provider);
        if (await earlier.AnyAsync(j => j.Status == ExportJobStatus.Queued || j.Status == ExportJobStatus.Processing, cancellationToken)
            || (!request.Again && await earlier.AnyAsync(j => j.Status == ExportJobStatus.Done || j.Status == ExportJobStatus.Duplicate, cancellationToken)))
            throw new QueueExportException(QueueExportError.AlreadyExported, "This session is already sent to the service.");
        if (request.Again)
            // Strava tells no client about a deleted activity without a webhook, so the rider's word frees the session.
            await earlier.Where(j => j.Status == ExportJobStatus.Done || j.Status == ExportJobStatus.Duplicate)
                .ExecuteUpdateAsync(set => set.SetProperty(j => j.Status, ExportJobStatus.Deleted).SetProperty(j => j.UpdatedAt, now),
                    cancellationToken);

        var id = Guid.CreateVersion7();
        var job = new ExportJob
        {
            Id = id, UserId = userId, SessionId = sessionId, Provider = request.Provider, Format = request.Format,
            File = request.File, Name = request.Name.Trim(), Description = request.Description?.Trim(),
            ContentHash = request.ContentHash, HasPositions = request.HasPositions, ExternalId = $"velotime-{sessionId:N}-{id.ToString("N")[^8..]}",
            CreatedAt = now, UpdatedAt = now, NextAttemptAt = now,
        };
        storage.Jobs.Add(job);
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: ExportDbContext.LiveJobIndex })
        {
            // A concurrent request queued the same session first.
            throw new QueueExportException(QueueExportError.AlreadyExported, "This session is already sent to the service.");
        }
        return ToDto(job);
    }

    /// <summary>
    /// Queues an automatic export of a closed session (docs/session-export-plan.md, phase 3), in the caller's transaction.
    /// Returns false when a live export of the session already exists (a concurrent manual send won).
    /// </summary>
    public async Task<bool> QueueAutomaticAsync(Guid userId, Guid sessionId, string provider, byte[] file, ExportActivityTexts texts,
        string contentHash, bool hasPositions, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var id = Guid.CreateVersion7();
        var job = new ExportJob
        {
            Id = id, UserId = userId, SessionId = sessionId, Provider = provider, Format = "fit", File = file,
            Name = texts.Name, Description = texts.Description, ContentHash = contentHash, HasPositions = hasPositions,
            ExternalId = $"velotime-{sessionId:N}-{id.ToString("N")[^8..]}", Automatic = true,
            CreatedAt = now, UpdatedAt = now, NextAttemptAt = now,
        };
        storage.Jobs.Add(job);
        await storage.Database.ExecuteSqlRawAsync("SAVEPOINT export_automatic", cancellationToken);
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: ExportDbContext.LiveJobIndex })
        {
            await storage.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT export_automatic", cancellationToken);
            storage.Entry(job).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<IReadOnlyList<ExportJobDTO>> ListAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken) =>
        (await storage.Jobs.AsNoTracking().Where(j => j.UserId == userId && j.SessionId == sessionId)
            .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Take(20).ToListAsync(cancellationToken)).Select(ToDto).ToList();

    public static ExportJobDTO ToDto(ExportJob job) => new(job.Id, job.SessionId, job.Provider, job.Status,
        RemoteUrl(job), job.Error, Utc(job.CreatedAt), Utc(job.UpdatedAt), job.Automatic,
        job.OutOfDateAt is not null && job.Status is ExportJobStatus.Done or ExportJobStatus.Duplicate);

    private static string? RemoteUrl(ExportJob job) =>
        job.Provider == ExportProviders.Strava && !string.IsNullOrEmpty(job.RemoteActivityId)
            && job.Status is ExportJobStatus.Done or ExportJobStatus.Duplicate
            ? $"https://www.strava.com/activities/{job.RemoteActivityId}"
            : null;

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
