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

    private DateTime Now => time.GetUtcNow().UtcDateTime;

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
        // Only riders share their own data (decision 2: platform admins need an invite like anyone else).
        AccessObjectTypes.Rider => objectId == actor.UserId,
        _ => false
    };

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
        // Direct grants by user id are for platform admins (decision 3); everyone else uses invites.
        if (!actor.IsPlatformAdministrator || !CanManage(actor, role, request.ObjectId)) throw Forbidden();
        if (request.UserId == Guid.Empty) throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "A user id is required.");
        if (role.ObjectType == AccessObjectTypes.Rider && request.UserId == request.ObjectId)
            throw new AccessException(AccessProblemCodes.ScopeMismatch, 400, "Riders always see their own data.");
        var expires = request.ExpiresAt?.UtcDateTime;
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
        var grantExpires = request.GrantExpiresAt?.UtcDateTime;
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
    private static string? DisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var name = value.Trim();
        return name.Length <= AccessGrantLimits.SubjectNameMaxLength ? name : name[..AccessGrantLimits.SubjectNameMaxLength].TrimEnd();
    }

    private Task EvictAsync(Guid userId, CancellationToken cancellationToken) =>
        cache.RemoveAsync(AccessCacheKeys.Snapshot(userId), cancellationToken).AsTask();

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
