using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Model;

namespace VeloTime.Module.Access.Mapping;

public static class AccessMapper
{
    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static DateTimeOffset? Utc(DateTime? value) => value is { } v ? Utc(v) : null;

    public static AccessGrantDTO ToDto(this AccessGrant grant) => new(grant.Id, grant.SubjectUserId, grant.Role, grant.ObjectType,
        grant.ObjectId, grant.GrantedBy, Utc(grant.GrantedAt), Utc(grant.ExpiresAt), Utc(grant.RevokedAt), grant.RevokedBy,
        grant.SubjectName);

    public static AccessInviteDTO ToDto(this AccessInvite invite) => new(invite.Id, invite.Role, invite.ObjectType, invite.ObjectId,
        invite.CreatedBy, Utc(invite.CreatedAt), Utc(invite.ExpiresAt), Utc(invite.GrantExpiresAt), invite.AcceptedBy,
        Utc(invite.AcceptedAt), Utc(invite.RevokedAt));
}
