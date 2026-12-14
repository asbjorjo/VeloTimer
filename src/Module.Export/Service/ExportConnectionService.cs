using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Model;
using VeloTime.Module.Export.Storage;
using VeloTime.Module.Export.Strava;

namespace VeloTime.Module.Export.Service;

/// <summary>Why connecting a service failed, for the WebUI to explain.</summary>
public enum ExportConnectionError
{
    NotConfigured,
    InvalidState,
    Declined,
    ScopeMissing,
    ServiceFailed,
}

public sealed class ExportConnectionException(ExportConnectionError error, string message, string? returnPath = null) : Exception(message)
{
    public ExportConnectionError Error { get; } = error;
    /// <summary>The page to return to, once the state proved it is this rider's own connect.</summary>
    public string? ReturnPath { get; } = returnPath;
}

/// <summary>
/// Connecting, refreshing and disconnecting riders' Strava grants (docs/session-export-plan.md "Strava specifics").
/// The OAuth state is a time-limited Data Protection token naming the rider, so the callback needs no cookie and a
/// state issued to one rider cannot connect another rider's account.
/// </summary>
public sealed class ExportConnectionService(
    ExportDbContext storage,
    StravaClient strava,
    IOptions<StravaOptions> options,
    IDataProtectionProvider protection,
    TimeProvider time,
    StravaRateLimit rateLimit,
    ILogger<ExportConnectionService> logger,
    IOptions<AutoExportOptions>? autoExport = null)
{
    private bool AutoExportAvailable => autoExport?.Value.Available == true;

    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    /// <summary>Refresh when the access token has less than this left.</summary>
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RevokeCheckInterval = TimeSpan.FromMinutes(10);

    private readonly ITimeLimitedDataProtector state = protection.CreateProtector("VeloTime.Export.OAuthState.v1").ToTimeLimitedDataProtector();
    private readonly IDataProtector tokens = protection.CreateProtector("VeloTime.Export.Tokens.v1");

    public bool Configured(string provider) => provider == ExportProviders.Strava && options.Value.Configured;

    public async Task<IReadOnlyList<ExportConnectionDTO>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var connections = await storage.Connections.AsNoTracking().Where(c => c.UserId == userId).ToListAsync(cancellationToken);
        return ExportProviders.All.Where(Configured)
            .Select(provider => connections.SingleOrDefault(c => c.Provider == provider) is { } connection
                ? ToDto(connection, AutoExportAvailable)
                : new ExportConnectionDTO(provider, ExportConnectionStatus.NotConnected, null, null, AutoExportAvailable: AutoExportAvailable))
            .ToList();
    }

    public Uri Authorize(Guid userId, string provider, string? returnPath)
    {
        if (!Configured(provider)) throw new ExportConnectionException(ExportConnectionError.NotConfigured, "Export to this service is not set up.");
        var payload = $"{userId:D}|{provider}|{LocalPath(returnPath)}";
        return strava.AuthorizeUrl(state.Protect(payload, StateLifetime));
    }

    public async Task<ExportConnectionCompletedDTO> CompleteAsync(Guid userId, string provider, CompleteExportConnectionRequest request,
        CancellationToken cancellationToken)
    {
        if (!Configured(provider)) throw new ExportConnectionException(ExportConnectionError.NotConfigured, "Export to this service is not set up.");
        string[] parts;
        try
        {
            parts = state.Unprotect(request.State ?? "").Split('|', 3);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new ExportConnectionException(ExportConnectionError.InvalidState, "The connection link has expired. Try again.");
        }
        if (parts.Length != 3 || parts[0] != userId.ToString("D") || parts[1] != provider)
            throw new ExportConnectionException(ExportConnectionError.InvalidState, "The connection link belongs to another account.");
        var returnPath = parts[2];
        if (!string.IsNullOrEmpty(request.Error) || string.IsNullOrWhiteSpace(request.Code))
            throw new ExportConnectionException(ExportConnectionError.Declined, "Strava access was not granted.", returnPath);
        if (!StravaScopes.AllowsUpload(request.Scope))
            throw new ExportConnectionException(ExportConnectionError.ScopeMissing, "Allow VeloTime to upload activities to connect Strava.", returnPath);

        StravaTokens granted;
        try
        {
            granted = await strava.ExchangeCodeAsync(request.Code, cancellationToken);
        }
        catch (StravaException exception)
        {
            logger.LogWarning("Strava code exchange failed with {Status}.", (int)exception.Status);
            throw new ExportConnectionException(ExportConnectionError.ServiceFailed, "Strava did not accept the connection. Try again.", returnPath);
        }

        var now = time.GetUtcNow().UtcDateTime;
        // Locked until saved, so a worker never refreshes or uploads with the grant being replaced.
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        // A row lock can't hold a connection that doesn't exist yet: serialize first-time connects on a
        // transaction-scoped advisory lock too (released at commit, so safe behind PgBouncer transaction pooling).
        await storage.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({userId.ToString("D") + "|" + provider}, 0))", cancellationToken);
        var connection = await LockAsync(userId, provider, skipLocked: false, cancellationToken);
        if (connection is null)
        {
            connection = new ExportConnection { UserId = userId, Provider = provider, ConnectedAt = now };
            storage.Connections.Add(connection);
        }
        if (granted.AthleteId is { } athlete && connection.RemoteAccountId is { } previous && previous != athlete)
        {
            // Another Strava account: uploads started for the old one can't be followed with the new grant.
            await EndWaitingJobsAsync(connection, "Strava account changed before upload. Send the session again.", now, processingOnly: true, cancellationToken);
        }
        connection.RemoteAccountId = granted.AthleteId ?? connection.RemoteAccountId;
        connection.Scopes = request.Scope ?? "";
        Store(connection, granted, now);
        connection.Status = ExportConnectionStatus.Connected;
        connection.ReconnectNoticeId = null;
        connection.ReconnectNoticeDueAt = null;
        connection.ReconnectNoticeAttempts = 0;
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ExportConnectionCompletedDTO(ToDto(connection, AutoExportAvailable), returnPath);
    }

    public async Task<bool> DisconnectAsync(Guid userId, string provider, CancellationToken cancellationToken)
    {
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var connection = await LockAsync(userId, provider, skipLocked: false, cancellationToken);
        if (connection is null) return false;
        try
        {
            if (connection.Status == ExportConnectionStatus.Connected)
                await strava.DeauthorizeAsync(await AccessTokenAsync(connection, cancellationToken), cancellationToken);
        }
        catch (Exception exception) when (exception is StravaException or HttpRequestException or Polly.ExecutionRejectedException
            or System.Security.Cryptography.CryptographicException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // The grant goes either way: the rider can still revoke VeloTime in their Strava settings.
            logger.LogInformation("Strava deauthorization failed ({Message}); deleting the stored grant anyway.", exception.Message);
        }
        await RemoveAsync(connection, "Disconnected before upload.", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Loads a connection with a row lock for the current transaction, fresh from the database. Connect and disconnect
    /// wait for the lock; the upload worker passes <paramref name="skipLocked"/> and tries again later instead, so it
    /// never waits on a connection while it holds a job (no lock-order deadlock with ending waiting jobs).
    /// </summary>
    public Task<ExportConnection?> LockAsync(Guid userId, string provider, bool skipLocked, CancellationToken cancellationToken) =>
        (skipLocked
            ? storage.Connections.FromSql($"SELECT * FROM export.connection WHERE user_id = {userId} AND provider = {provider} FOR UPDATE SKIP LOCKED")
            : storage.Connections.FromSql($"SELECT * FROM export.connection WHERE user_id = {userId} AND provider = {provider} FOR UPDATE"))
        .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Forgets a connection and ends its waiting jobs (disconnect, Strava deauthorization).</summary>
    public async Task RemoveAsync(ExportConnection connection, string reason, CancellationToken cancellationToken)
    {
        await EndWaitingJobsAsync(connection, reason, time.GetUtcNow().UtcDateTime, processingOnly: false, cancellationToken);
        storage.Connections.Remove(connection);
        await storage.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Fails the connection's waiting jobs: all of them, or only uploads Strava is still processing.</summary>
    private async Task EndWaitingJobsAsync(ExportConnection connection, string reason, DateTime now, bool processingOnly,
        CancellationToken cancellationToken)
    {
        var waiting = await storage.Jobs.Where(j => j.UserId == connection.UserId && j.Provider == connection.Provider
            && (j.Status == ExportJobStatus.Processing || !processingOnly && j.Status == ExportJobStatus.Queued)).ToListAsync(cancellationToken);
        foreach (var job in waiting)
        {
            job.Status = ExportJobStatus.Failed;
            job.Error = reason;
            job.File = null;
            job.UpdatedAt = now;
        }
    }

    /// <summary>A usable access token, refreshed (and stored) when it expires within <see cref="RefreshMargin"/>.
    /// Strava may rotate the refresh token; the new one replaces the old in the same save.</summary>
    public async Task<string> AccessTokenAsync(ExportConnection connection, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (connection.AccessTokenExpiresAt - now > RefreshMargin) return tokens.Unprotect(connection.AccessTokenProtected);
        try
        {
            var refreshed = await strava.RefreshAsync(tokens.Unprotect(connection.RefreshTokenProtected), cancellationToken);
            Store(connection, refreshed, now);
            await storage.SaveChangesAsync(cancellationToken);
            return refreshed.AccessToken;
        }
        catch (StravaException exception) when (exception.Permanent)
        {
            await MarkReconnectNeededAsync(connection, cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Whether Strava really revoked the grant: the webhook is unsigned, so a revoke event is only acted on when a
    /// token refresh is refused. A refresh that works keeps (and stores) the grant; a transient failure keeps it too,
    /// and the worker finds out on its next upload.
    /// </summary>
    public async Task<bool> ConfirmRevokedAsync(ExportConnection connection, CancellationToken cancellationToken)
    {
        // Revoke events are anonymous: at most one check per connection per RevokeCheckInterval, and none while
        // Strava's limit is paused, so forged events can't keep the grant locked or use up the quota.
        var now = time.GetUtcNow().UtcDateTime;
        if (rateLimit.Paused || connection.RevokeCheckedAt is { } checkedAt && now - checkedAt < RevokeCheckInterval) return false;
        connection.RevokeCheckedAt = now;
        await storage.SaveChangesAsync(cancellationToken);
        try
        {
            var refreshed = await strava.RefreshAsync(tokens.Unprotect(connection.RefreshTokenProtected), cancellationToken);
            Store(connection, refreshed, now);
            await storage.SaveChangesAsync(cancellationToken);
            return false;
        }
        catch (StravaException exception) when (exception.Permanent) { return true; }
        catch (System.Security.Cryptography.CryptographicException) { return true; }
        catch (Exception exception) when (exception is StravaException or HttpRequestException or Polly.ExecutionRejectedException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Could not confirm a Strava revocation ({Message}); keeping the grant.", exception.Message);
            return false;
        }
    }

    public async Task MarkReconnectNeededAsync(ExportConnection connection, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        connection.Status = ExportConnectionStatus.ReconnectNeeded;
        connection.UpdatedAt = now;
        // Sessions stop going out without the rider seeing it, so tell them (AutoExportWorker delivers it).
        if (connection.AutoExport && connection.ReconnectNoticeId is null && autoExport?.Value.Available == true)
        {
            connection.ReconnectNoticeId = Guid.NewGuid();
            connection.ReconnectNoticeDueAt = now;
            connection.ReconnectNoticeAttempts = 0;
        }
        await storage.SaveChangesAsync(cancellationToken);
    }

    private void Store(ExportConnection connection, StravaTokens granted, DateTime now)
    {
        connection.AccessTokenProtected = tokens.Protect(granted.AccessToken);
        connection.RefreshTokenProtected = tokens.Protect(granted.RefreshToken);
        connection.AccessTokenExpiresAt = granted.ExpiresAt;
        connection.UpdatedAt = now;
    }

    public static ExportConnectionDTO ToDto(ExportConnection connection, bool autoExportAvailable = false) => new(connection.Provider, connection.Status,
        new DateTimeOffset(DateTime.SpecifyKind(connection.ConnectedAt, DateTimeKind.Utc)),
        string.IsNullOrEmpty(connection.RemoteAccountId) ? null : connection.RemoteAccountId,
        connection.AutoExport, autoExportAvailable);

    /// <summary>
    /// Turns sending new sessions automatically on or off (docs/session-export-plan.md, phase 3). Turning it on needs
    /// the rider's language and units for the titles Export writes, and counts from now: sessions that started before
    /// are not sent. Returns null when the rider has no connection to the service.
    /// </summary>
    public async Task<ExportConnectionDTO?> SetAutoExportAsync(Guid userId, string provider, UpdateAutoExportRequest request,
        CancellationToken cancellationToken)
    {
        if (!Configured(provider)) throw new ExportConnectionException(ExportConnectionError.NotConfigured, "Export to this service is not set up.");
        if (request.Enabled && !AutoExportAvailable)
            throw new ExportConnectionException(ExportConnectionError.NotConfigured, "Automatic sending is not set up here.");
        if (request.Enabled && !ExportTextOptions.IsValid(request.Text) || request.Text is not null && !ExportTextOptions.IsValid(request.Text))
            throw new ArgumentException("Send a known language, a number locale and known distance and speed units.");
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var connection = await LockAsync(userId, provider, skipLocked: false, cancellationToken);
        if (connection is null) return null;
        var now = time.GetUtcNow().UtcDateTime;
        if (request.Enabled && !connection.AutoExport) connection.AutoExportFrom = now;
        connection.AutoExport = request.Enabled;
        if (request.Text is { } text) connection.SetText(text);
        connection.UpdatedAt = now;
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToDto(connection, AutoExportAvailable);
    }

    /// <summary>Only local paths come back from the state, so the callback cannot redirect off site.</summary>
    internal static string LocalPath(string? path) =>
        path is { Length: > 0 and <= ExportLimits.MaximumReturnPathLength } && path[0] == '/' && (path.Length == 1 || path[1] is not '/' and not '\\')
            && !path.Contains('|') && !path.Any(char.IsControl)
            ? path
            : "/account";
}
