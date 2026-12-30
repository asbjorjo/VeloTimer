using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Mapping;
using VeloTime.Module.Access.Model;
using VeloTime.Module.Access.Storage;

namespace VeloTime.Module.Access.Service;

/// <summary>
/// The caller of an Access operation: their user id, effective permissions (grants plus realm roles) and display name
/// from the token (<c>name</c>, else <c>preferred_username</c>), recorded on grants they accept.
/// </summary>
public sealed record AccessActor(Guid UserId, AccessSnapshotDTO Snapshot, string? DisplayName = null)
{
    public bool IsPlatformAdministrator => Snapshot.PlatformAdministrator;
}

public sealed class AccessException(string code, int status, string message) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

/// <summary>
/// Grants, invites and snapshots (docs/access-control-plan.md "Model"). Every write evicts the affected user's snapshot
/// from the shared module cache, so other services see the change on their next check.
/// </summary>
public sealed class AccessService(AccessDbContext db, HybridCache cache, TimeProvider time)
{
    public static readonly TimeSpan InviteLifetime = TimeSpan.FromDays(7);
    private const int TokenBytes = 32;

    /// <summary>The current UTC time at PostgreSQL precision (1 µs), so responses carry the stored value.</summary>
    private DateTime Now => Microseconds(time.GetUtcNow().UtcDateTime);

    private static DateTime Microseconds(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);

    /// <summary>The permissions <paramref name="userId"/> holds through live grants (realm roles are added by the caller's host).</summary>
    public async Task<AccessSnapshotDTO> SnapshotAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = Now;
        var grants = await db.Grants.AsNoTracking()
            .Where(g => g.SubjectUserId == userId && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now))
            .ToListAsync(cancellationToken);
        return BuildSnapshot(userId, grants);
    }

    public static AccessSnapshotDTO BuildSnapshot(Guid userId, IEnumerable<AccessGrant> grants)
    {
        var snapshot = AccessSnapshotDTO.Empty(userId);
        foreach (var grant in grants)
        {
            if (AccessRoles.Find(grant.Role) is not { } role || role.ObjectType != grant.ObjectType) continue;
            if (role.Name == AccessRoles.PlatformAdmin) snapshot.PlatformAdministrator = true;
            snapshot.Merge(new AccessSnapshotDTO
            {
                Permissions = role.Permissions.Select(permission => new AccessPermissionEntry(permission, grant.ObjectType, grant.ObjectId)).ToList()
            });
        }
        snapshot.Permissions = snapshot.Permissions.OrderBy(p => p.ObjectType, StringComparer.Ordinal)
            .ThenBy(p => p.ObjectId).ThenBy(p => p.Permission, StringComparer.Ordinal).ToList();
        return snapshot;
    }

    /// <summary>Whether <paramref name="actor"/> may grant, revoke and invite <paramref name="role"/> on the object.</summary>
    public static bool CanManage(AccessActor actor, AccessRoleDefinition role, Guid? objectId) => role.ObjectType switch
    {
        AccessObjectTypes.Platform => actor.Snapshot.Has(AccessPermissions.AccessManage, AccessScope.Platform),
        AccessObjectTypes.Facility => objectId is { } facility && actor.Snapshot.Has(AccessPermissions.AccessManage, AccessScope.Facility(facility)),
        // Only riders share their own data (decision 2). Platform admins may only coach themselves in, see IsAdminSelfCoach.
        AccessObjectTypes.Rider => objectId == actor.UserId,
        _ => false
    };

    /// <summary>
    /// A platform admin granting themselves the coach role on a rider: allowed on any rider without an invite, so admins
    /// can test the coach views. The grant shows in the rider's coach list and history, and the rider can revoke it.
    /// </summary>
    public static bool IsAdminSelfCoach(AccessActor actor, AccessRoleDefinition role, Guid subject) =>
        actor.IsPlatformAdministrator && role.Name == AccessRoles.Coach && subject == actor.UserId;

    /// <summary>Whether <paramref name="actor"/> may list the grants and invites on an object.</summary>
    public static bool CanView(AccessActor actor, string objectType, Guid? objectId) => objectType switch
    {
        AccessObjectTypes.Platform => actor.Snapshot.Has(AccessPermissions.AccessManage, AccessScope.Platform),
        AccessObjectTypes.Facility => objectId is { } facility && actor.Snapshot.Has(AccessPermissions.AccessManage, AccessScope.Facility(facility)),
        AccessObjectTypes.Rider => objectId == actor.UserId,
        _ => false
    };

    public static AccessRoleDefinition ValidateTarget(string role, string objectType, Guid? objectId)
    {
        var definition = AccessRoles.Find(role) ?? throw new AccessException(AccessProblemCodes.UnknownRole, 400, $"Unknown role '{role}'.");
        if (definition.ObjectType != objectType)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, $"Role '{role}' attaches to a {definition.ObjectType}, not a {objectType}.");
        if ((objectType == AccessObjectTypes.Platform) != (objectId is null) || objectId == Guid.Empty)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400,
                objectType == AccessObjectTypes.Platform ? "Platform grants take no object id." : "An object id is required.");
        return definition;
    }

    private static AccessException Forbidden() => new(AccessProblemCodes.Forbidden, 403, "You cannot manage access on this object.");

    public async Task<IReadOnlyList<AccessGrantDTO>> ListGrantsAsync(AccessActor actor, string objectType, Guid? objectId, bool includeRevoked,
        CancellationToken cancellationToken)
    {
        if (!AccessObjectTypes.IsKnown(objectType) || (objectType == AccessObjectTypes.Platform) != (objectId is null))
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "Unknown object.");
        if (!CanView(actor, objectType, objectId)) throw Forbidden();
        var query = db.Grants.AsNoTracking().Where(g => g.ObjectType == objectType && g.ObjectId == objectId);
        if (!includeRevoked) query = query.Where(g => g.RevokedAt == null);
        var grants = await query.OrderByDescending(g => g.GrantedAt).ToListAsync(cancellationToken);
        return grants.Select(g => g.ToDto()).ToList();
    }

    /// <summary>The live grants <paramref name="actor"/> holds (for example the riders they coach).</summary>
    public async Task<IReadOnlyList<AccessGrantDTO>> ListMyGrantsAsync(AccessActor actor, CancellationToken cancellationToken)
    {
        var now = Now;
        var grants = await db.Grants.AsNoTracking()
            .Where(g => g.SubjectUserId == actor.UserId && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now))
            .OrderByDescending(g => g.GrantedAt).ToListAsync(cancellationToken);
        return grants.Select(g => g.ToDto()).ToList();
    }

    public async Task<AccessGrantDTO> GrantAsync(AccessActor actor, CreateAccessGrantRequest request, CancellationToken cancellationToken)
    {
        var role = ValidateTarget(request.Role, request.ObjectType, request.ObjectId);
        // Anyone who manages the object may grant directly to an existing user, like an invite (decision 3). Platform
        // admins may also make themselves coach of any rider without the rider's consent (testing); never someone else.
        if (!CanManage(actor, role, request.ObjectId) && !IsAdminSelfCoach(actor, role, request.UserId)) throw Forbidden();
        if (request.UserId == Guid.Empty) throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "A user id is required.");
        if (role.ObjectType == AccessObjectTypes.Rider && request.UserId == request.ObjectId)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "Riders always see their own data.");
        var expires = request.ExpiresAt is { } requested ? Microseconds(requested.UtcDateTime) : (DateTime?)null;
        if (expires is { } end && end <= Now) throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "The end date is in the past.");
        var name = string.IsNullOrWhiteSpace(request.SubjectName) ? null : request.SubjectName.Trim();
        if (name?.Length > AccessGrantLimits.SubjectNameMaxLength)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400,
                $"The subject name is longer than {AccessGrantLimits.SubjectNameMaxLength} characters.");

        var grant = await AddGrantAsync(actor.UserId, request.UserId, role, request.ObjectId, expires, inviteId: null, name, cancellationToken);
        return grant.ToDto();
    }

    private async Task<AccessGrant> AddGrantAsync(Guid grantedBy, Guid subject, AccessRoleDefinition role, Guid? objectId, DateTime? expires,
        Guid? inviteId, string? subjectName, CancellationToken cancellationToken)
    {
        var now = Now;
        var existing = await db.Grants.Where(g => g.SubjectUserId == subject && g.Role == role.Name && g.ObjectType == role.ObjectType &&
                                                   g.ObjectId == objectId && g.RevokedAt == null)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            if (existing.IsLive(now)) throw new AccessException(AccessProblemCodes.AlreadyGranted, 409, "The user already holds this role here.");
            // An expired grant is closed before a new one is added, so the unique live index holds.
            existing.RevokedAt = now;
            existing.RevokedBy = grantedBy;
        }

        var grant = new AccessGrant
        {
            Id = Guid.CreateVersion7(),
            SubjectUserId = subject,
            Role = role.Name,
            ObjectType = role.ObjectType,
            ObjectId = objectId,
            GrantedBy = grantedBy,
            GrantedAt = now,
            ExpiresAt = expires,
            InviteId = inviteId,
            SubjectName = subjectName,
        };
        db.Grants.Add(grant);
        await db.SaveChangesAsync(cancellationToken);
        await EvictAsync(subject, cancellationToken);
        return grant;
    }

    public async Task<AccessGrantDTO> RevokeGrantAsync(AccessActor actor, Guid grantId, CancellationToken cancellationToken)
    {
        var grant = await db.Grants.FirstOrDefaultAsync(g => g.Id == grantId, cancellationToken)
                    ?? throw new AccessException(AccessProblemCodes.GrantNotFound, 404, "Grant not found.");
        var role = AccessRoles.Find(grant.Role);
        var ownGrant = grant.SubjectUserId == actor.UserId;
        // Holders may drop their own grants (a coach leaving); managers may revoke any grant on their object.
        if (!ownGrant && (role is null ? !actor.IsPlatformAdministrator : !CanManage(actor, role, grant.ObjectId))) throw Forbidden();
        if (grant.RevokedAt is not null) return grant.ToDto();

        var now = Now;
        if (grant.Role == AccessRoles.FacilityAdmin && !actor.IsPlatformAdministrator)
        {
            var others = await db.Grants.AnyAsync(g => g.Id != grant.Id && g.Role == AccessRoles.FacilityAdmin &&
                                                       g.ObjectType == grant.ObjectType && g.ObjectId == grant.ObjectId &&
                                                       g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now), cancellationToken);
            if (!others)
                throw new AccessException(AccessProblemCodes.LastFacilityAdmin, 409, "A facility keeps at least one facility admin.");
        }

        grant.RevokedAt = now;
        grant.RevokedBy = actor.UserId;
        await db.SaveChangesAsync(cancellationToken);
        await EvictAsync(grant.SubjectUserId, cancellationToken);
        return grant.ToDto();
    }

    /// <summary>
    /// Changes to the access on one object, newest first, derived from the grant and invite rows: grants made, revoked
    /// or left, and invites created, revoked or accepted. Visible to the same callers as the object's grants
    /// (<see cref="CanView"/>). Each query takes at most <paramref name="limit"/> rows per timestamp column, which always
    /// covers the <paramref name="limit"/> newest events.
    /// </summary>
    public async Task<IReadOnlyList<AccessAuditEventDTO>> ListAuditAsync(AccessActor actor, string objectType, Guid? objectId, int limit,
        CancellationToken cancellationToken)
    {
        if (!AccessObjectTypes.IsKnown(objectType) || (objectType == AccessObjectTypes.Platform) != (objectId is null))
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "Unknown object.");
        if (limit is < 1 or > AccessAuditLimits.MaxLimit)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, $"The limit must be 1 to {AccessAuditLimits.MaxLimit}.");
        if (!CanView(actor, objectType, objectId)) throw Forbidden();

        var grants = db.Grants.AsNoTracking().Where(g => g.ObjectType == objectType && g.ObjectId == objectId);
        var grantRows = (await grants.OrderByDescending(g => g.GrantedAt).Take(limit).ToListAsync(cancellationToken))
            .Concat(await grants.Where(g => g.RevokedAt != null).OrderByDescending(g => g.RevokedAt).Take(limit).ToListAsync(cancellationToken))
            .DistinctBy(g => g.Id).ToList();
        var invites = db.Invites.AsNoTracking().Where(i => i.ObjectType == objectType && i.ObjectId == objectId);
        var inviteRows = (await invites.OrderByDescending(i => i.CreatedAt).Take(limit).ToListAsync(cancellationToken))
            .Concat(await invites.Where(i => i.RevokedAt != null).OrderByDescending(i => i.RevokedAt).Take(limit).ToListAsync(cancellationToken))
            .Concat(await invites.Where(i => i.AcceptedAt != null).OrderByDescending(i => i.AcceptedAt).Take(limit).ToListAsync(cancellationToken))
            .DistinctBy(i => i.Id).ToList();

        // The grant an accepted invite created carries the invitee's recorded name.
        var acceptedIds = inviteRows.Where(i => i.AcceptedAt is not null).Select(i => (Guid?)i.Id).ToList();
        var fromInvites = await db.Grants.AsNoTracking()
            .Where(g => g.InviteId != null && acceptedIds.Contains(g.InviteId))
            .Select(g => new { g.InviteId, g.Id, g.SubjectName }).ToListAsync(cancellationToken);
        var grantByInvite = fromInvites.GroupBy(g => g.InviteId!.Value).ToDictionary(g => g.Key, g => g.First());

        var events = new List<(AccessAuditEventDTO Event, int Order)>();
        foreach (var grant in grantRows)
        {
            events.Add((new AccessAuditEventDTO(Utc(grant.GrantedAt), AccessAuditKinds.Granted, grant.Role, grant.ObjectType, grant.ObjectId,
                grant.GrantedBy, grant.SubjectUserId, grant.SubjectName, grant.Id, grant.InviteId), AuditOrder.Granted));
            if (grant.RevokedAt is { } revokedAt)
            {
                var left = grant.RevokedBy == grant.SubjectUserId;
                events.Add((new AccessAuditEventDTO(Utc(revokedAt), left ? AccessAuditKinds.Left : AccessAuditKinds.Revoked, grant.Role,
                    grant.ObjectType, grant.ObjectId, grant.RevokedBy ?? Guid.Empty, grant.SubjectUserId, grant.SubjectName, grant.Id,
                    grant.InviteId), AuditOrder.Ended));
            }
        }
        foreach (var invite in inviteRows)
        {
            events.Add((new AccessAuditEventDTO(Utc(invite.CreatedAt), AccessAuditKinds.InviteCreated, invite.Role, invite.ObjectType,
                invite.ObjectId, invite.CreatedBy, null, null, null, invite.Id), AuditOrder.InviteCreated));
            if (invite.RevokedAt is { } revokedAt)
                events.Add((new AccessAuditEventDTO(Utc(revokedAt), AccessAuditKinds.InviteRevoked, invite.Role, invite.ObjectType,
                    invite.ObjectId, invite.RevokedBy ?? Guid.Empty, null, null, null, invite.Id), AuditOrder.InviteEnded));
            if (invite.AcceptedAt is { } acceptedAt)
            {
                var grant = grantByInvite.GetValueOrDefault(invite.Id);
                events.Add((new AccessAuditEventDTO(Utc(acceptedAt), AccessAuditKinds.InviteAccepted, invite.Role, invite.ObjectType,
                    invite.ObjectId, invite.AcceptedBy ?? Guid.Empty, invite.AcceptedBy, grant?.SubjectName, grant?.Id, invite.Id),
                    AuditOrder.InviteEnded));
            }
        }
        // A rider's own object also records their personal access tokens: created, revoked and last used.
        if (objectType == AccessObjectTypes.Rider && objectId is { } owner)
        {
            var tokens = db.PersonalTokens.AsNoTracking().Where(t => t.UserId == owner);
            var tokenRows = (await tokens.OrderByDescending(t => t.CreatedAt).Take(limit).ToListAsync(cancellationToken))
                .Concat(await tokens.Where(t => t.RevokedAt != null).OrderByDescending(t => t.RevokedAt).Take(limit).ToListAsync(cancellationToken))
                .Concat(await tokens.Where(t => t.LastUsedAt != null).OrderByDescending(t => t.LastUsedAt).Take(limit).ToListAsync(cancellationToken))
                .DistinctBy(t => t.Id).ToList();
            foreach (var token in tokenRows)
            {
                AccessAuditEventDTO Event(DateTime at, string kind) => new(Utc(at), kind, token.Scopes, objectType, owner, owner, null, null,
                    null, null, token.Id, token.Name);
                events.Add((Event(token.CreatedAt, AccessAuditKinds.TokenCreated), AuditOrder.InviteCreated));
                if (token.LastUsedAt is { } usedAt) events.Add((Event(usedAt, AccessAuditKinds.TokenUsed), AuditOrder.Granted));
                if (token.RevokedAt is { } revokedAt) events.Add((Event(revokedAt, AccessAuditKinds.TokenRevoked), AuditOrder.Ended));
            }
        }
        // Newest first; at the same instant the later step of a flow comes first (an end, then the grant, then the invite step).
        return events.OrderByDescending(e => e.Event.At).ThenByDescending(e => e.Order)
            .ThenBy(e => e.Event.GrantId ?? e.Event.InviteId ?? e.Event.TokenId).Take(limit).Select(e => e.Event).ToList();
    }

    /// <summary>The order of audit events that share a timestamp, earliest step first.</summary>
    private static class AuditOrder
    {
        public const int InviteCreated = 0;
        public const int InviteEnded = 1;
        public const int Granted = 2;
        public const int Ended = 3;
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public async Task<IReadOnlyList<AccessInviteDTO>> ListInvitesAsync(AccessActor actor, string objectType, Guid? objectId,
        CancellationToken cancellationToken)
    {
        if (!AccessObjectTypes.IsKnown(objectType) || (objectType == AccessObjectTypes.Platform) != (objectId is null))
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "Unknown object.");
        if (!CanView(actor, objectType, objectId)) throw Forbidden();
        var invites = await db.Invites.AsNoTracking().Where(i => i.ObjectType == objectType && i.ObjectId == objectId)
            .OrderByDescending(i => i.CreatedAt).Take(200).ToListAsync(cancellationToken);
        return invites.Select(i => i.ToDto()).ToList();
    }

    public async Task<AccessInviteCreatedDTO> CreateInviteAsync(AccessActor actor, CreateAccessInviteRequest request, CancellationToken cancellationToken)
    {
        var role = ValidateTarget(request.Role, request.ObjectType, request.ObjectId);
        if (!CanManage(actor, role, request.ObjectId)) throw Forbidden();
        var now = Now;
        var grantExpires = request.GrantExpiresAt is { } requested ? Microseconds(requested.UtcDateTime) : (DateTime?)null;
        if (grantExpires is { } end && end <= now) throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "The end date is in the past.");

        var token = Base64Url(RandomNumberGenerator.GetBytes(TokenBytes));
        var invite = new AccessInvite
        {
            Id = Guid.CreateVersion7(),
            TokenHash = Hash(token),
            Role = role.Name,
            ObjectType = role.ObjectType,
            ObjectId = request.ObjectId,
            CreatedBy = actor.UserId,
            CreatedAt = now,
            ExpiresAt = now + InviteLifetime,
            GrantExpiresAt = grantExpires,
        };
        db.Invites.Add(invite);
        await db.SaveChangesAsync(cancellationToken);
        return new AccessInviteCreatedDTO(invite.ToDto(), token);
    }

    public async Task<AccessInviteDTO> RevokeInviteAsync(AccessActor actor, Guid inviteId, CancellationToken cancellationToken)
    {
        var invite = await db.Invites.FirstOrDefaultAsync(i => i.Id == inviteId, cancellationToken)
                     ?? throw new AccessException(AccessProblemCodes.InviteNotFound, 404, "Invite not found.");
        if (AccessRoles.Find(invite.Role) is not { } role || !CanManage(actor, role, invite.ObjectId)) throw Forbidden();
        if (invite.RevokedAt is null && invite.AcceptedAt is null)
        {
            invite.RevokedAt = Now;
            invite.RevokedBy = actor.UserId;
            await db.SaveChangesAsync(cancellationToken);
        }
        return invite.ToDto();
    }

    public async Task<AccessInvitePreviewDTO> PreviewInviteAsync(string token, CancellationToken cancellationToken)
    {
        var invite = await FindInviteAsync(token, cancellationToken);
        return new AccessInvitePreviewDTO(invite.Role, invite.ObjectType, invite.ObjectId,
            new DateTimeOffset(DateTime.SpecifyKind(invite.ExpiresAt, DateTimeKind.Utc)), Status(invite, Now));
    }

    public async Task<AccessGrantDTO> AcceptInviteAsync(AccessActor actor, string token, CancellationToken cancellationToken)
    {
        var invite = await FindInviteAsync(token, cancellationToken);
        var now = Now;
        if (!invite.IsOpen(now)) throw new AccessException(AccessProblemCodes.InviteUnavailable, 409, $"The invite is {Status(invite, now)}.");
        var role = AccessRoles.Find(invite.Role) ?? throw new AccessException(AccessProblemCodes.InviteUnavailable, 409, "The invite's role no longer exists.");
        if (role.ObjectType == AccessObjectTypes.Rider && invite.ObjectId == actor.UserId)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "Riders always see their own data.");

        invite.AcceptedBy = actor.UserId;
        invite.AcceptedAt = now;
        var grant = await AddGrantAsync(invite.CreatedBy, actor.UserId, role, invite.ObjectId, invite.GrantExpiresAt, invite.Id,
            DisplayName(actor.DisplayName), cancellationToken);
        return grant.ToDto();
    }

    private async Task<AccessInvite> FindInviteAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
            throw new AccessException(AccessProblemCodes.InviteNotFound, 404, "Invite not found.");
        var hash = Hash(token.Trim());
        return await db.Invites.FirstOrDefaultAsync(i => i.TokenHash == hash, cancellationToken)
               ?? throw new AccessException(AccessProblemCodes.InviteNotFound, 404, "Invite not found.");
    }

    private static string Status(AccessInvite invite, DateTime now) =>
        invite.AcceptedAt is not null ? AccessInviteStatuses.Accepted
        : invite.RevokedAt is not null ? AccessInviteStatuses.Revoked
        : now >= invite.ExpiresAt ? AccessInviteStatuses.Expired
        : AccessInviteStatuses.Open;

    /// <summary>A token display name trimmed and cut to the stored length; blank names are not recorded.</summary>
    internal static string? DisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var name = value.Trim();
        return name.Length <= AccessGrantLimits.SubjectNameMaxLength ? name : name[..AccessGrantLimits.SubjectNameMaxLength].TrimEnd();
    }

    private Task EvictAsync(Guid userId, CancellationToken cancellationToken) =>
        cache.RemoveAsync(AccessCacheKeys.Snapshot(userId), cancellationToken).AsTask();

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
