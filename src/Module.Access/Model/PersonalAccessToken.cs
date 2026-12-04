namespace VeloTime.Module.Access.Model;

/// <summary>
/// A personal access token for scripts and apps (docs/live-rider-feed-plan.md "Third-party sign-in"). The token
/// <c>vt_pat_&lt;id&gt;_&lt;secret&gt;</c> is shown once to its owner; only the SHA-256 hash of the secret is stored.
/// Revoked rows are kept as the audit trail.
/// </summary>
public class PersonalAccessToken
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Name { get; init; }
    public required byte[] SecretHash { get; init; }
    /// <summary>Space-separated scopes, for now only <c>live:read</c>.</summary>
    public required string Scopes { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    /// <summary>When the token was last accepted, written at most once a minute.</summary>
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && (ExpiresAt is null || now < ExpiresAt);
}
