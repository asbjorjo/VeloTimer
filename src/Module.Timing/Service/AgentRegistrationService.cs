using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>A freshly issued enrollment code. The code is shown once; only its hash is stored.</summary>
public sealed record IssuedEnrollmentCode(string AgentId, string Code, DateTime ExpiresAtUtc);

/// <summary>
/// Agent onboarding by administrators (docs/agent-onboarding-plan.md, phase 1): one-time enrollment codes, revoking
/// and reactivating an installation's agent. Codes are traded for an agent credential by the enrollment endpoint
/// (phase 2).
/// </summary>
public sealed class AgentRegistrationService(TimingDbContext storage, HybridCache cache, TimeProvider? timeProvider = null,
    ILogger<AgentRegistrationService>? logger = null, ICacheInvalidationOperations? evictionOperations = null)
{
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
    public async Task<IssuedEnrollmentCode> IssueEnrollmentCodeAsync(Guid installationId, CancellationToken cancellationToken)
    {
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var installation = await storage.Set<Installation>().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        if (installation.AgentStatus == AgentStatus.Revoked)
            throw new AdministrationConflictException("This agent is revoked. Reactivate it to issue a new enrollment code.");
        var issued = await IssueAsync(installation, cancellationToken);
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
    public async Task<IssuedEnrollmentCode> ReactivateAsync(Guid installationId, CancellationToken cancellationToken)
    {
        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        var installation = await storage.Set<Installation>().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        if (installation.AgentStatus != AgentStatus.Revoked)
            throw new AdministrationConflictException("Only a revoked agent can be reactivated.");
        installation.AgentStatus = AgentStatus.Pending;
        var issued = await IssueAsync(installation, cancellationToken);
        await storage.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await InvalidateAsync(installation);
        _logger.LogInformation("Reactivated agent {AgentId} (installation {InstallationId}).", installation.AgentId, installation.Id);
        return issued;
    }

    /// <summary>The normalised form a code is hashed in: upper case, without the prefix, separators or spaces.</summary>
    public static string NormaliseCode(string code)
    {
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

    private async Task<IssuedEnrollmentCode> IssueAsync(Installation installation, CancellationToken cancellationToken)
    {
        var now = Now;
        await RevokeCredentialsAsync(installation.Id, AgentCredentialKind.Enrollment, now, cancellationToken);
        var code = NewCode();
        var expires = now + EnrollmentCodeLifetime;
        storage.Add(new AgentCredential
        {
            Id = Guid.CreateVersion7(),
            InstallationId = installation.Id,
            Kind = AgentCredentialKind.Enrollment,
            SecretHash = Hash(NormaliseCode(code)),
            CreatedAt = now,
            ExpiresAt = expires
        });
        _logger.LogInformation("Issued an enrollment code for agent {AgentId}, valid until {ExpiresAt:O}.", installation.AgentId, expires);
        return new IssuedEnrollmentCode(installation.AgentId, code, expires);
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
