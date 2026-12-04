namespace VeloTime.Module.Access.Model;

/// <summary>
/// One role granted to one user on one object (docs/access-control-plan.md "Data"). Rows are never deleted:
/// a revoke stamps <see cref="RevokedAt"/>, so the table is also the audit trail.
/// </summary>
public class AccessGrant
{
    public Guid Id { get; init; }
    public Guid SubjectUserId { get; init; }
    public required string Role { get; init; }
    public required string ObjectType { get; init; }
    /// <summary>Null for platform grants.</summary>
    public Guid? ObjectId { get; init; }
    public Guid GrantedBy { get; init; }
    public DateTime GrantedAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public DateTime? RevokedAt { get; set; }
    public Guid? RevokedBy { get; set; }
    /// <summary>The invite this grant came from, if any.</summary>
    public Guid? InviteId { get; init; }
    /// <summary>
    /// The holder's display name when the grant was made (the accepting token's <c>name</c> or <c>preferred_username</c>,
    /// or the looked-up account for direct grants), so object owners see who holds it without a profile lookup.
    /// </summary>
    public string? SubjectName { get; init; }

    public bool IsLive(DateTime now) => RevokedAt is null && (ExpiresAt is not { } expires || now < expires);
}
