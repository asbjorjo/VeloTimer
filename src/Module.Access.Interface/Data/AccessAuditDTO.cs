namespace VeloTime.Module.Access.Interface.Data;

/// <summary>
/// One change to the access on an object, derived from the grant and invite rows (revoked rows are kept as the audit
/// trail). <paramref name="Kind"/> is one of <see cref="AccessAuditKinds"/>; <paramref name="ActorId"/> is who made the
/// change (for <see cref="AccessAuditKinds.Granted"/> through an invite, the invite's creator). <paramref name="SubjectUserId"/>
/// and <paramref name="SubjectName"/> are the grant holder (or the invitee once an invite is accepted); invite creation
/// and revocation have none. <paramref name="InviteId"/> on a grant event means the grant came from that invite.
/// </summary>
public sealed record AccessAuditEventDTO(
    DateTimeOffset At,
    string Kind,
    string Role,
    string ObjectType,
    Guid? ObjectId,
    Guid ActorId,
    Guid? SubjectUserId,
    string? SubjectName,
    Guid? GrantId,
    Guid? InviteId);

/// <summary>The kinds of <see cref="AccessAuditEventDTO"/>.</summary>
public static class AccessAuditKinds
{
    /// <summary>A grant was made, directly or by accepting an invite.</summary>
    public const string Granted = "granted";
    /// <summary>A grant was revoked by someone other than its holder (or closed when an expired grant was replaced).</summary>
    public const string Revoked = "revoked";
    /// <summary>The holder revoked their own grant (a coach leaving, an admin stepping down).</summary>
    public const string Left = "left";
    public const string InviteCreated = "invite_created";
    public const string InviteRevoked = "invite_revoked";
    public const string InviteAccepted = "invite_accepted";

    public static IReadOnlyList<string> All { get; } = [Granted, Revoked, Left, InviteCreated, InviteRevoked, InviteAccepted];
}

/// <summary>Bounds of <c>GET /api/access/audit</c>.</summary>
public static class AccessAuditLimits
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 200;
}
