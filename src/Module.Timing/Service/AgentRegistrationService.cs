using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Agent.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>A freshly issued enrollment code. The code is shown once; only its hash is stored.</summary>
public sealed record IssuedEnrollmentCode(string AgentId, string Code, DateTime ExpiresAtUtc, Uri? ApiUrl = null);

/// <summary>A completed enrollment: the agent's long-lived secret, shown once; only its hash is stored.</summary>
public sealed record AgentEnrollment(Installation Installation, string AgentSecret);

/// <summary>Why an enrollment code or agent secret was refused. Logged and counted; callers only see "refused".</summary>
public enum AgentCredentialRejection { Unknown, Expired, Used, Revoked }

/// <summary>
/// Agent onboarding (docs/agent-onboarding-plan.md): administrators issue one-time enrollment codes, revoke and
/// reactivate an installation's agent (phase 1); agents trade a code for a long-lived agent secret and authenticate
/// with it to fetch Service Bus tokens (phase 2).
/// </summary>
public sealed class AgentRegistrationService(TimingDbContext storage, HybridCache cache, TimeProvider? timeProvider = null,
    ILogger<AgentRegistrationService>? logger = null, ICacheInvalidationOperations? evictionOperations = null,
    Metrics? metrics = null, IConfiguration? configuration = null)
{
    /// <summary>The API root put into enrollment codes (docs/agent-remote-configuration-plan.md, section 1).</summary>
    public const string EnrollmentApiUrlSetting = "Agents:EnrollmentApiUrl";
    /// <summary>The cluster-internal API root, for codes of agents that run in the cluster (the legacy agent).</summary>
    public const string InternalApiUrlSetting = "Agents:InternalApiUrl";

    /// <summary>How long an enrollment code works (owner decision 2026-12-02).</summary>
    public static readonly TimeSpan EnrollmentCodeLifetime = TimeSpan.FromHours(48);
    /// <summary>The code alphabet: RFC 4648 base32, so a code survives being read out over the phone.</summary>
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string Prefix = "VT";
    private const int CodeCharacters = 20;
    private const int GroupSize = 5;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<AgentRegistrationService>.Instance;

    private DateTime Now
    {
        get
        {
            var utc = _time.GetUtcNow().UtcDateTime;
            return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
        }
    }

    /// <summary>
    /// Issues a new enrollment code for the installation and revokes any earlier live code. A revoked installation
    /// gets no code; reactivate it instead.
    /// </summary>
    public async Task<IssuedEnrollmentCode> IssueEnrollmentCodeAsync(Guid installationId, CancellationToken cancellationToken, bool inCluster = false)
    {
        var apiUrl = CodeApiUrl(inCluster);
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var installation = await storage.Set<Installation>().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        if (installation.AgentStatus == AgentStatus.Revoked)
            throw new AdministrationConflictException("This agent is revoked. Reactivate it to issue a new enrollment code.");
        var issued = await IssueAsync(installation, apiUrl, cancellationToken);
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return issued;
    }

    /// <summary>
    /// Switches the agent off: its messages are dead-lettered from now on and every credential it holds is revoked.
    /// Recorded passings and statistics stay.
    /// </summary>
    public async Task<Installation> RevokeAsync(Guid installationId, CancellationToken cancellationToken)
    {
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var installation = await storage.Set<Installation>().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        var now = Now;
        await RevokeCredentialsAsync(installation.Id, null, now, cancellationToken);
        installation.AgentStatus = AgentStatus.Revoked;
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await InvalidateAsync(installation);
        _logger.LogInformation("Revoked agent {AgentId} (installation {InstallationId}).", installation.AgentId, installation.Id);
        return installation;
    }

    /// <summary>Brings a revoked agent back as <see cref="AgentStatus.Pending"/> with a fresh enrollment code.</summary>
    public async Task<IssuedEnrollmentCode> ReactivateAsync(Guid installationId, CancellationToken cancellationToken, bool inCluster = false)
    {
        var apiUrl = CodeApiUrl(inCluster);
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var installation = await storage.Set<Installation>().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        if (installation.AgentStatus != AgentStatus.Revoked)
            throw new AdministrationConflictException("Only a revoked agent can be reactivated.");
        installation.AgentStatus = AgentStatus.Pending;
        var issued = await IssueAsync(installation, apiUrl, cancellationToken);
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await InvalidateAsync(installation);
        _logger.LogInformation("Reactivated agent {AgentId} (installation {InstallationId}).", installation.AgentId, installation.Id);
        return issued;
    }

    /// <summary>
    /// Trades an enrollment code for an agent secret: the code is used up (once, also under concurrency), any earlier
    /// agent secret is revoked and the installation becomes <see cref="AgentStatus.Active"/>. Returns null when the
    /// code is unknown, expired, used or revoked.
    /// </summary>
    public async Task<AgentEnrollment?> EnrollAsync(string code, CancellationToken cancellationToken)
    {
        var hash = Hash(NormaliseCode(code));
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var now = Now;
        var credential = await storage.Set<AgentCredential>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.SecretHash == hash && c.Kind == AgentCredentialKind.Enrollment, cancellationToken);
        if (Rejection(credential, now) is { } rejection)
            return Refuse<AgentEnrollment>(rejection, "enrollment code", credential);
        // The conditional update is the single-use guarantee: a concurrent enrollment with the same code waits on the
        // row lock and then matches nothing.
        var claimed = await storage.Set<AgentCredential>()
            .Where(c => c.Id == credential!.Id && c.UsedAt == null && c.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.UsedAt, now), cancellationToken);
        if (claimed == 0)
            return Refuse<AgentEnrollment>(AgentCredentialRejection.Used, "enrollment code", credential);
        var installation = await storage.Set<Installation>().SingleAsync(i => i.Id == credential!.InstallationId, cancellationToken);
        if (installation.AgentStatus == AgentStatus.Revoked)
            return Refuse<AgentEnrollment>(AgentCredentialRejection.Revoked, "enrollment code", credential);
        await RevokeCredentialsAsync(installation.Id, AgentCredentialKind.Agent, now, cancellationToken);
        var secret = NewAgentSecret();
        storage.Add(new AgentCredential
        {
            Id = Guid.CreateVersion7(),
            InstallationId = installation.Id,
            Kind = AgentCredentialKind.Agent,
            SecretHash = Hash(secret),
            CreatedAt = now
        });
        installation.AgentStatus = AgentStatus.Active;
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await InvalidateAsync(installation);
        metrics?.AgentEnrolled();
        _logger.LogInformation("Agent {AgentId} (installation {InstallationId}) enrolled.", installation.AgentId, installation.Id);
        return new AgentEnrollment(installation, secret);
    }

    /// <summary>
    /// The installation whose live agent secret this is, or null. Records the use, so administrators see when the
    /// agent last fetched a token.
    /// </summary>
    public async Task<Installation?> AuthenticateAgentAsync(string secret, CancellationToken cancellationToken)
    {
        var hash = Hash(secret.Trim());
        var now = Now;
        var credential = await storage.Set<AgentCredential>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.SecretHash == hash && c.Kind == AgentCredentialKind.Agent, cancellationToken);
        if (Rejection(credential, now) is { } rejection && rejection != AgentCredentialRejection.Used)
            return Refuse<Installation>(rejection, "agent secret", credential);
        var installation = await storage.Set<Installation>().AsNoTracking()
            .SingleAsync(i => i.Id == credential!.InstallationId, cancellationToken);
        if (installation.AgentStatus != AgentStatus.Active)
            return Refuse<Installation>(AgentCredentialRejection.Revoked, "agent secret", credential);
        await storage.Set<AgentCredential>().Where(c => c.Id == credential!.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.UsedAt, now), cancellationToken);
        return installation;
    }

    private static AgentCredentialRejection? Rejection(AgentCredential? credential, DateTime now) => credential switch
    {
        null => AgentCredentialRejection.Unknown,
        { RevokedAt: not null } => AgentCredentialRejection.Revoked,
        { ExpiresAt: { } expires } when expires <= now => AgentCredentialRejection.Expired,
        { UsedAt: not null } => AgentCredentialRejection.Used,
        _ => null
    };

    private T? Refuse<T>(AgentCredentialRejection reason, string kind, AgentCredential? credential) where T : class
    {
        metrics?.AgentCredentialRefused(kind == "agent secret" ? "token" : "enroll", reason);
        _logger.LogWarning("Refused an {Kind}: {Reason} (installation {InstallationId}).", kind, reason, credential?.InstallationId);
        return null;
    }

    /// <summary>A new agent secret: <c>vta_</c> and 32 random bytes in base64url.</summary>
    public static string NewAgentSecret() =>
        AgentSecretPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private const string AgentSecretPrefix = "vta_";

    /// <summary>The normalised form a code is hashed in: upper case, without the prefix, separators or spaces.</summary>
    public static string NormaliseCode(string code)
    {
        // A VT1 code carries the API address in front of the secret; only the secret is hashed.
        if (code.TrimStart().StartsWith(AgentEnrollmentCode.Prefix, StringComparison.OrdinalIgnoreCase))
            code = code[(code.LastIndexOf('.') + 1)..];
        var compact = new string(code.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return compact.Length == Prefix.Length + CodeCharacters && compact.StartsWith(Prefix, StringComparison.Ordinal)
            ? compact[Prefix.Length..]
            : compact;
    }

    /// <summary>Lowercase hex SHA-256 of a normalised secret.</summary>
    public static string Hash(string normalisedSecret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalisedSecret)));

    /// <summary>A new code such as <c>VT-ABCDE-FGHIJ-KLMNO-PQRS2</c>: 100 random bits.</summary>
    public static string NewCode()
    {
        var characters = new char[CodeCharacters];
        for (var i = 0; i < characters.Length; i++)
            characters[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        var builder = new StringBuilder(Prefix);
        for (var i = 0; i < characters.Length; i += GroupSize)
            builder.Append('-').Append(characters, i, GroupSize);
        return builder.ToString();
    }

    /// <summary>
    /// The address to put into a new code: <see cref="EnrollmentApiUrlSetting"/>, or <see cref="InternalApiUrlSetting"/>
    /// for an in-cluster agent. Null (a bare code, as before) when the address is not configured (AppHost and tests).
    /// </summary>
    private Uri? CodeApiUrl(bool inCluster)
    {
        var setting = inCluster ? InternalApiUrlSetting : EnrollmentApiUrlSetting;
        var value = configuration?[setting];
        if (string.IsNullOrWhiteSpace(value))
            return inCluster
                ? throw new AdministrationConflictException($"In-cluster enrollment codes are not set up: {setting} is not configured.")
                : null;
        if (!Uri.TryCreate(value.EndsWith('/') ? value : value + "/", UriKind.Absolute, out var root) || !AgentEnrollmentCode.IsSafeAddress(root))
            throw new InvalidOperationException($"{setting} must be an https address (http only for localhost or a cluster service name), not '{value}'.");
        return root;
    }

    private async Task<IssuedEnrollmentCode> IssueAsync(Installation installation, Uri? apiUrl, CancellationToken cancellationToken)
    {
        var now = Now;
        await RevokeCredentialsAsync(installation.Id, AgentCredentialKind.Enrollment, now, cancellationToken);
        var secret = NewCode();
        // The VT- prefix is left out inside a VT1 code: the version prefix already says what it is.
        var code = apiUrl is null ? secret : AgentEnrollmentCode.Create(apiUrl, secret[(Prefix.Length + 1)..]);
        var expires = now + EnrollmentCodeLifetime;
        storage.Add(new AgentCredential
        {
            Id = Guid.CreateVersion7(),
            InstallationId = installation.Id,
            Kind = AgentCredentialKind.Enrollment,
            SecretHash = Hash(NormaliseCode(secret)),
            CreatedAt = now,
            ExpiresAt = expires
        });
        _logger.LogInformation("Issued an enrollment code for agent {AgentId}, valid until {ExpiresAt:O}.", installation.AgentId, expires);
        return new IssuedEnrollmentCode(installation.AgentId, code, expires, apiUrl);
    }

    private Task<int> RevokeCredentialsAsync(Guid installationId, AgentCredentialKind? kind, DateTime now, CancellationToken cancellationToken) =>
        storage.Set<AgentCredential>()
            .Where(c => c.InstallationId == installationId && c.RevokedAt == null && (kind == null || c.Kind == kind))
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.RevokedAt, now), cancellationToken);

    private Task InvalidateAsync(Installation installation)
    {
        var identity = TimingInstallationCacheIdentity.Capture(installation);
        return TimingCacheInvalidation.InvalidateAsync(cache, _logger, identity.Keys, identity.Tags, evictionOperations);
    }
}
