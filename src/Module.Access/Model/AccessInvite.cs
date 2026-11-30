namespace VeloTime.Module.Access.Model;

/// <summary>
/// A single-use invite to take a role on an object. Only the SHA-256 hash of its token is stored; the token is shown
/// once to its creator, who passes the link on. Invites avoid a user search (docs/access-control-plan.md decision 3).
/// </summary>
public class AccessInvite
{
    public Guid Id { get; init; }
    public required byte[] TokenHash { get; init; }
    public required string Role { get; init; }
    public required string ObjectType { get; init; }
    public Guid? ObjectId { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime ExpiresAt { get; init; }
    /// <summary>When the grant created on acceptance ends; null for no end.</summary>
    public DateTime? GrantExpiresAt { get; init; }
    public Guid? AcceptedBy { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public Guid? RevokedBy { get; set; }

    public bool IsOpen(DateTime now) => AcceptedAt is null && RevokedAt is null && now < ExpiresAt;
}
