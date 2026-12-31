namespace VeloTime.Module.Access.Interface;

/// <summary>One permission a user holds on one object. A platform entry has no object id and covers every object.</summary>
public sealed class AccessPermissionEntry
{
    public string Permission { get; set; } = "";
    public string ObjectType { get; set; } = AccessObjectTypes.Platform;
    public Guid? ObjectId { get; set; }

    public AccessPermissionEntry() { }

    public AccessPermissionEntry(string permission, string objectType, Guid? objectId)
    {
        Permission = permission;
        ObjectType = objectType;
        ObjectId = objectType == AccessObjectTypes.Platform ? null : objectId;
    }
}

/// <summary>An object a permission is checked against: the platform, a facility or a rider.</summary>
public readonly record struct AccessScope(string ObjectType, Guid? ObjectId)
{
    public static AccessScope Platform { get; } = new(AccessObjectTypes.Platform, null);
    public static AccessScope Facility(Guid id) => new(AccessObjectTypes.Facility, id);
    public static AccessScope Rider(Guid id) => new(AccessObjectTypes.Rider, id);
}

/// <summary>
/// A user's effective permissions (docs/access-control-plan.md "How a check runs"): built by Access from the user's
/// grants and the break-glass realm role, cached by every module, and evaluated locally. Kept as a flat class with
/// settable properties so the module cache serializer can round-trip it.
/// </summary>
public sealed class AccessSnapshotDTO
{
    public Guid UserId { get; set; }
    public bool PlatformAdministrator { get; set; }
    public List<AccessPermissionEntry> Permissions { get; set; } = [];

    /// <summary>Whether the user holds <paramref name="permission"/> on <paramref name="scope"/> (a platform entry covers every object).</summary>
    public bool Has(string permission, AccessScope scope) =>
        PlatformAdministrator || Permissions.Any(entry => entry.Permission == permission &&
            (entry.ObjectType == AccessObjectTypes.Platform ||
             (entry.ObjectType == scope.ObjectType && entry.ObjectId == scope.ObjectId)));

    /// <summary>
    /// Whether the user holds <paramref name="permission"/> through a grant on exactly <paramref name="scope"/>: platform
    /// entries and platform admin do not count. Coach access to a rider uses this (decision 2: platform admins need an
    /// invite like anyone else).
    /// </summary>
    public bool HasGrantOn(string permission, AccessScope scope) =>
        Permissions.Any(entry => entry.Permission == permission && entry.ObjectType == scope.ObjectType && entry.ObjectId == scope.ObjectId);

    /// <summary>The riders the user may view as a coach (rider grants only).</summary>
    public IReadOnlyList<Guid> CoachedRiders() =>
        Permissions.Where(entry => entry.Permission == AccessPermissions.RiderView && entry.ObjectType == AccessObjectTypes.Rider && entry.ObjectId is not null)
            .Select(entry => entry.ObjectId!.Value).Distinct().ToList();

    /// <summary>Whether the user holds any of <paramref name="permissions"/> on <paramref name="scope"/>.</summary>
    public bool HasAnyOf(AccessScope scope, params string[] permissions) => permissions.Any(permission => Has(permission, scope));

    /// <summary>Whether the user holds <paramref name="permission"/> on any object at all.</summary>
    public bool HasAnywhere(string permission) =>
        PlatformAdministrator || Permissions.Any(entry => entry.Permission == permission);

    /// <summary>Whether the user holds any permission anywhere (any administrator, for reference lookups).</summary>
    public bool HasAny => PlatformAdministrator || Permissions.Count > 0;

    /// <summary>
    /// The objects of <paramref name="objectType"/> the user holds <paramref name="permission"/> on, or null when a platform
    /// entry covers them all. Lists filter with it in SQL.
    /// </summary>
    public IReadOnlyList<Guid>? ObjectsWith(string permission, string objectType)
    {
        if (PlatformAdministrator || Permissions.Any(entry => entry.Permission == permission && entry.ObjectType == AccessObjectTypes.Platform))
            return null;
        return Permissions.Where(entry => entry.Permission == permission && entry.ObjectType == objectType && entry.ObjectId is not null)
            .Select(entry => entry.ObjectId!.Value).Distinct().ToList();
    }

    public static AccessSnapshotDTO Empty(Guid userId) => new() { UserId = userId };

    /// <summary>Adds the permissions of <paramref name="other"/> to this snapshot.</summary>
    public AccessSnapshotDTO Merge(AccessSnapshotDTO other)
    {
        PlatformAdministrator |= other.PlatformAdministrator;
        foreach (var entry in other.Permissions)
            if (!Permissions.Any(existing => existing.Permission == entry.Permission && existing.ObjectType == entry.ObjectType &&
                                             existing.ObjectId == entry.ObjectId))
                Permissions.Add(new AccessPermissionEntry(entry.Permission, entry.ObjectType, entry.ObjectId));
        return this;
    }
}

/// <summary>How a named policy is satisfied: any of its permissions on the platform, or anywhere.</summary>
public enum AccessPolicyScope
{
    /// <summary>Held on the platform (a platform grant or the platform admin).</summary>
    Platform = 1,
    /// <summary>Held on any object.</summary>
    Anywhere = 2,
    /// <summary>Any permission on any object (every administrator).</summary>
    AnyPermission = 3,
}

public sealed record AccessPolicyDefinition(string Name, AccessPolicyScope Scope, IReadOnlyList<string> Permissions)
{
    public bool IsSatisfiedBy(AccessSnapshotDTO snapshot) => Scope switch
    {
        AccessPolicyScope.Platform => Permissions.Any(permission => snapshot.Has(permission, AccessScope.Platform)),
        AccessPolicyScope.Anywhere => Permissions.Any(snapshot.HasAnywhere),
        AccessPolicyScope.AnyPermission => snapshot.HasAny,
        _ => false
    };
}

/// <summary>
/// The named policies APIs, BFF routes and pages use, shared by the servers and the WebAssembly client so they cannot
/// drift. Resource checks on one facility or rider use <see cref="AccessSnapshotDTO.Has"/> with an <see cref="AccessScope"/>.
/// </summary>
public static class AccessPolicies
{
    public const string Facilities = "Facilities.Admin";
    public const string Timing = "Timing.Admin";
    public const string Statistics = "Statistics.Admin";
    public const string Displays = "Displays.Admin";
    public const string TimingLink = "CoursePointTimingLink.Write";
    public const string References = "Administration.References";
    public const string OwnershipRead = "Timing.Ownership.Read";
    public const string TransponderStatus = "Transponder.Status.Admin";
    public const string Notifications = "Notifications.Admin";
    public const string NotificationsSend = "Notifications.Send";
    public const string Access = "Access.Admin";
    public const string Installations = "Timing.Installations.Admin";
    public const string TimingView = "Timing.View";
    public const string TranspondersSeen = "Transponders.Seen";
    public const string EntriesModerate = "Statistics.Entries.Moderate";
    public const string FacilitySubscriptions = "Facilities.Subscriptions.Admin";
    public const string FacilityOverview = "Facility.Overview";
    public const string SessionsExport = "Statistics.Sessions.Export";
    public const string Messaging = "Messaging.Admin";
    public const string Challenges = "Challenges.Admin";
    public const string BugReports = "BugReports.Admin";
    public const string ScoresRead = "Statistics.Scores.Read";

    /// <summary>
    /// Anywhere policies are entry gates (a page or route group opens when the permission is held on any facility);
    /// the handler then checks the object with <see cref="AccessSnapshotDTO.Has"/> and filters lists with
    /// <see cref="AccessSnapshotDTO.ObjectsWith"/>. Platform policies cover cross-facility data (transponder register,
    /// ownerships, statistics definitions).
    /// </summary>
    public static readonly IReadOnlyList<AccessPolicyDefinition> All =
    [
        new(Facilities, AccessPolicyScope.Anywhere, [AccessPermissions.FacilityManage]),
        new(Timing, AccessPolicyScope.Platform, [AccessPermissions.TimingManage]),
        new(Statistics, AccessPolicyScope.Platform, [AccessPermissions.StatisticsDefinitionsManage]),
        new(Displays, AccessPolicyScope.Anywhere, [AccessPermissions.DisplaysManage]),
        new(TimingLink, AccessPolicyScope.Anywhere, [AccessPermissions.FacilityManage, AccessPermissions.TimingManage]),
        new(References, AccessPolicyScope.AnyPermission, []),
        new(OwnershipRead, AccessPolicyScope.Platform, [AccessPermissions.TimingManage, AccessPermissions.TimingOwnershipRead]),
        new(TransponderStatus, AccessPolicyScope.Platform, [AccessPermissions.TranspondersView]),
        // Facility admins write their facilities' notices; the API checks each notice (global notices need the platform).
        new(Notifications, AccessPolicyScope.Anywhere, [AccessPermissions.NotificationsManage]),
        new(NotificationsSend, AccessPolicyScope.Platform, [AccessPermissions.NotificationsSend]),
        new(Access, AccessPolicyScope.Anywhere, [AccessPermissions.AccessManage]),
        new(Installations, AccessPolicyScope.Anywhere, [AccessPermissions.TimingManage]),
        new(TimingView, AccessPolicyScope.Anywhere, [AccessPermissions.TimingView, AccessPermissions.TimingManage]),
        new(TranspondersSeen, AccessPolicyScope.Anywhere, [AccessPermissions.TranspondersView]),
        new(EntriesModerate, AccessPolicyScope.Anywhere, [AccessPermissions.EntriesModerate]),
        new(FacilitySubscriptions, AccessPolicyScope.Platform, [AccessPermissions.FacilitySubscriptionManage]),
        // The Export service reads a rider's own sessions to send them to the rider's services (session-export-plan phase 3).
        new(SessionsExport, AccessPolicyScope.Platform, [AccessPermissions.SessionsExport]),
        // The Challenges service reads riders' scores to rank challenges (docs/challenges-plan.md).
        new(ScoresRead, AccessPolicyScope.Platform, [AccessPermissions.ScoresRead]),
        // Facility admins run their facility's challenges; the API checks every facility a challenge counts.
        new(Challenges, AccessPolicyScope.Anywhere, [AccessPermissions.ChallengesManage]),
        // Dead-lettered messages carry every service's data, so reviewing them is platform-wide.
        new(Messaging, AccessPolicyScope.Platform, [AccessPermissions.MessagingManage]),
        // Bug reports name riders and sessions of every facility, so only notification managers on the platform read them.
        new(BugReports, AccessPolicyScope.Platform, [AccessPermissions.NotificationsManage]),
        // The admin Overview (docs/facility-admin-overview-plan.md) opens for any facility-shaped permission; each card
        // checks its own permission on the chosen facility.
        new(FacilityOverview, AccessPolicyScope.Anywhere, AccessPermissions.FacilityScoped),
    ];

    private static readonly Dictionary<string, AccessPolicyDefinition> ByName = All.ToDictionary(policy => policy.Name, StringComparer.Ordinal);

    public static AccessPolicyDefinition? Find(string name) => ByName.TryGetValue(name, out var policy) ? policy : null;
}

/// <summary>Shared cache keys. Access removes a user's key when their grants change; the backplane evicts every replica.</summary>
public static class AccessCacheKeys
{
    public static string Snapshot(Guid userId) => $"velotime:access:snapshot:v1:{userId:N}";
    public const string SnapshotTag = "velotime:access:snapshot";
    /// <summary>A service's cached resolution of one personal access token; Access evicts it on revocation.</summary>
    public static string PersonalToken(Guid tokenId) => $"velotime:access:pat:v1:{tokenId:N}";
}

/// <summary>
/// Carries a snapshot as claims, so the WebAssembly client (which receives the server's serialized claims) evaluates
/// the same policies. Servers always re-check against a fresh snapshot; these claims only drive what the UI shows.
/// </summary>
public static class AccessClaims
{
    public const string ClaimType = "velotime_access";
    public const string PlatformAdministratorValue = "platform-admin";

    public static IEnumerable<System.Security.Claims.Claim> ToClaims(AccessSnapshotDTO snapshot)
    {
        if (snapshot.PlatformAdministrator) yield return new(ClaimType, PlatformAdministratorValue);
        foreach (var entry in snapshot.Permissions)
            yield return new(ClaimType, $"{entry.Permission}|{entry.ObjectType}|{entry.ObjectId?.ToString("D") ?? ""}");
    }

    public static AccessSnapshotDTO FromClaims(System.Security.Claims.ClaimsPrincipal principal)
    {
        var snapshot = new AccessSnapshotDTO();
        foreach (var claim in principal.FindAll(ClaimType))
        {
            if (claim.Value == PlatformAdministratorValue)
            {
                snapshot.PlatformAdministrator = true;
                continue;
            }
            var parts = claim.Value.Split('|');
            if (parts.Length != 3 || !AccessObjectTypes.IsKnown(parts[1])) continue;
            Guid? id = Guid.TryParse(parts[2], out var parsed) ? parsed : null;
            if (parts[1] != AccessObjectTypes.Platform && id is null) continue;
            snapshot.Permissions.Add(new AccessPermissionEntry(parts[0], parts[1], id));
        }
        return snapshot;
    }
}
