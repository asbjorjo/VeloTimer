namespace VeloTime.Module.Access.Interface;

/// <summary>
/// The scopes a grant can attach to (docs/access-control-plan.md "Model"). A grant names one object:
/// the platform itself, one facility, or one rider (a user id).
/// </summary>
public static class AccessObjectTypes
{
    public const string Platform = "platform";
    public const string Facility = "facility";
    public const string Rider = "rider";

    public static readonly IReadOnlyList<string> All = [Platform, Facility, Rider];

    public static bool IsKnown(string? type) => type is Platform or Facility or Rider;
}

/// <summary>Permissions checked by APIs, BFF routes and pages. APIs check these, never roles.</summary>
public static class AccessPermissions
{
    /// <summary>Grant and revoke roles on the scope (facility admins: facility roles only).</summary>
    public const string AccessManage = "access.manage";
    public const string FacilityManage = "facility.manage";
    public const string DisplaysManage = "displays.manage";
    public const string TimingView = "timing.view";
    public const string TimingManage = "timing.manage";
    public const string TranspondersView = "transponders.view";
    public const string EntriesModerate = "entries.moderate";
    public const string StatisticsDefinitionsManage = "statistics.definitions.manage";
    public const string StatisticsRecompute = "statistics.recompute";
    public const string NotificationsManage = "notifications.manage";
    public const string RiderView = "rider.view";
    /// <summary>Switch a facility's paid features on or off (docs/facility-subscription-plan.md). Platform admins only.</summary>
    public const string FacilitySubscriptionManage = "facility.subscription.manage";

    /// <summary>Review, resubmit and delete dead-lettered messages of every service. Platform admins only.</summary>
    public const string MessagingManage = "messaging.manage";

    /// <summary>Service clients only (Statistics processor ownership lookups).</summary>
    public const string TimingOwnershipRead = "timing.ownership.read";

    /// <summary>Service clients only: send a notice to one user (Statistics processor transponder battery warnings).</summary>
    public const string NotificationsSend = "notifications.send";

    /// <summary>Service clients only: read a rider's own sessions to send them to the rider's connected services (Export,
    /// docs/session-export-plan.md phase 3).</summary>
    public const string SessionsExport = "statistics.sessions.export";

    /// <summary>Run a facility's challenges (docs/challenges-plan.md). On the platform: also across facilities, and
    /// withdrawing trophies.</summary>
    public const string ChallengesManage = "challenges.manage";

    /// <summary>Service clients only: read riders' scores for a period, private riders included (Challenges).</summary>
    public const string ScoresRead = "statistics.scores.read";

    public static readonly IReadOnlyList<string> All =
    [
        AccessManage, FacilityManage, DisplaysManage, TimingView, TimingManage, TranspondersView, EntriesModerate,
        StatisticsDefinitionsManage, StatisticsRecompute, NotificationsManage, RiderView, TimingOwnershipRead, FacilitySubscriptionManage,
        NotificationsSend, SessionsExport, MessagingManage, ChallengesManage, ScoresRead
    ];

    /// <summary>The permissions the facility roles grant on a facility; any of them opens the admin Overview.</summary>
    public static readonly string[] FacilityScoped =
    [
        FacilityManage, DisplaysManage, TimingView, TimingManage, TranspondersView, EntriesModerate, AccessManage, NotificationsManage,
        ChallengesManage
    ];
}

/// <summary>A role in the fixed catalogue: the one scope type it attaches to and the permissions it grants there.</summary>
public sealed record AccessRoleDefinition(string Name, string ObjectType, IReadOnlyList<string> Permissions);

/// <summary>
/// The fixed role catalogue. Roles live in code; a grant attaches one of these roles to a user on one object of the
/// role's scope type. Adding a role is one entry here (docs/access-control-plan.md "Roles").
/// </summary>
public static class AccessRoles
{
    public const string PlatformAdmin = "platform-admin";
    public const string StatisticsDefinitionsAdmin = "statistics-definitions-admin";
    public const string FacilityAdmin = "facility-admin";
    public const string FacilityDisplayAdmin = "facility-display-admin";
    public const string FacilityTimingViewer = "facility-timing-viewer";
    public const string Coach = "coach";

    public static readonly IReadOnlyList<AccessRoleDefinition> All =
    [
        new(PlatformAdmin, AccessObjectTypes.Platform, AccessPermissions.All),
        new(StatisticsDefinitionsAdmin, AccessObjectTypes.Platform,
            [AccessPermissions.StatisticsDefinitionsManage, AccessPermissions.StatisticsRecompute]),
        new(FacilityAdmin, AccessObjectTypes.Facility,
        [
            AccessPermissions.FacilityManage, AccessPermissions.DisplaysManage, AccessPermissions.TimingView,
            AccessPermissions.TimingManage, AccessPermissions.TranspondersView, AccessPermissions.EntriesModerate,
            AccessPermissions.AccessManage, AccessPermissions.NotificationsManage, AccessPermissions.ChallengesManage
        ]),
        new(FacilityDisplayAdmin, AccessObjectTypes.Facility, [AccessPermissions.DisplaysManage]),
        new(FacilityTimingViewer, AccessObjectTypes.Facility, [AccessPermissions.TimingView, AccessPermissions.TranspondersView]),
        new(Coach, AccessObjectTypes.Rider, [AccessPermissions.RiderView]),
    ];

    private static readonly Dictionary<string, AccessRoleDefinition> ByName = All.ToDictionary(role => role.Name, StringComparer.Ordinal);

    public static AccessRoleDefinition? Find(string? name) =>
        name is not null && ByName.TryGetValue(name, out var role) ? role : null;

    /// <summary>
    /// The catalogue roles a snapshot amounts to: a role is held when one object of the role's scope type carries every
    /// permission of the role (a grant of a broader role counts, so a facility admin also holds facility-display-admin).
    /// The break-glass platform admin holds every platform role. Notices addressed to a role use this.
    /// </summary>
    public static IReadOnlyList<string> HeldBy(AccessSnapshotDTO snapshot)
    {
        var held = new List<string>();
        foreach (var role in All)
        {
            if (snapshot.PlatformAdministrator && role.ObjectType == AccessObjectTypes.Platform) { held.Add(role.Name); continue; }
            var objects = snapshot.Permissions.Where(entry => entry.ObjectType == role.ObjectType)
                .GroupBy(entry => entry.ObjectId, entry => entry.Permission);
            if (objects.Any(permissions => role.Permissions.All(permissions.Contains))) held.Add(role.Name);
        }
        return held;
    }
}

/// <summary>
/// Keycloak realm roles that still carry meaning. <see cref="PlatformAdministrator"/> is the break-glass platform admin;
/// the others are service clients, mapped to platform permissions locally without asking Access.
/// </summary>
public static class AccessRealmRoles
{
    public const string PlatformAdministrator = "velotime-admin";
    public const string StatisticsProcessor = "statistics-processor";
    /// <summary>The Export API's service client (<c>velotime.export.api</c>).</summary>
    public const string ExportApi = "export-api";
    /// <summary>The Challenges API's service client (<c>velotime.challenges.api</c>).</summary>
    public const string ChallengesApi = "challenges-api";

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ServicePermissions =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [StatisticsProcessor] = [AccessPermissions.TimingOwnershipRead, AccessPermissions.NotificationsSend],
            [ExportApi] = [AccessPermissions.SessionsExport, AccessPermissions.NotificationsSend],
            [ChallengesApi] = [AccessPermissions.ScoresRead, AccessPermissions.NotificationsSend],
        };
}
