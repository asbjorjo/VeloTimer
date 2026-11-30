using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;

namespace VeloTime.TestSupport;

/// <summary>
/// Test-only Access snapshots built from the test principal alone, so test hosts need no Access service. It keeps the
/// pre-Access test vocabulary meaningful: the former realm role names (<c>timing-admin</c>, ...) in <c>realm_access</c>
/// and the former <c>velotime_permission</c> claims map to the platform permissions those roles used to unlock.
/// Linked into each test project; production code never maps these names.
/// </summary>
public static class LegacyTestAccess
{
    public const string PermissionClaimType = "velotime_permission";
    public const string GlobalPermission = "velotime.admin";
    public const string FacilitiesPermission = "facilities.admin";
    public const string TimingPermission = "timing.admin";
    public const string StatisticsPermission = "statistics.admin";
    public const string DisplaysPermission = "displays.admin";
    public const string TimingLinkPermission = "coursepoint-timing-link.write";
    public const string ReferencesPermission = "administration.references.read";
    public const string OwnershipReadPermission = "timing.ownership.read";

    /// <summary>A permission that unlocks nothing but makes the holder "an administrator" for reference lookups.</summary>
    public const string ReferencesOnly = "test.references";

    private static readonly Dictionary<string, string[]> ByLegacyName = new(StringComparer.Ordinal)
    {
        ["facilities-admin"] = [AccessPermissions.FacilityManage, AccessPermissions.TranspondersView],
        [FacilitiesPermission] = [AccessPermissions.FacilityManage, AccessPermissions.TranspondersView],
        ["timing-admin"] = [AccessPermissions.TimingManage, AccessPermissions.TranspondersView],
        [TimingPermission] = [AccessPermissions.TimingManage, AccessPermissions.TranspondersView],
        ["statistics-admin"] = [AccessPermissions.StatisticsDefinitionsManage, AccessPermissions.StatisticsRecompute, AccessPermissions.TranspondersView],
        [StatisticsPermission] = [AccessPermissions.StatisticsDefinitionsManage, AccessPermissions.StatisticsRecompute, AccessPermissions.TranspondersView],
        ["displays-admin"] = [AccessPermissions.DisplaysManage],
        [DisplaysPermission] = [AccessPermissions.DisplaysManage],
        [TimingLinkPermission] = [AccessPermissions.FacilityManage],
        [ReferencesPermission] = [ReferencesOnly],
        [OwnershipReadPermission] = [AccessPermissions.TimingOwnershipRead],
    };

    public static AccessSnapshotDTO Snapshot(ClaimsPrincipal user)
    {
        var snapshot = AccessSnapshotDTO.Empty(AdministrationAuthorization.UserId(user) ?? Guid.Empty);
        var names = AdministrationAuthorization.RealmRoles(user).Concat(user.FindAll(PermissionClaimType).Select(c => c.Value));
        foreach (var name in names)
        {
            if (name is GlobalPermission or AccessRealmRoles.PlatformAdministrator) snapshot.PlatformAdministrator = true;
            if (ByLegacyName.TryGetValue(name, out var permissions))
                snapshot.Merge(new AccessSnapshotDTO
                {
                    Permissions = permissions.Select(p => new AccessPermissionEntry(p, AccessObjectTypes.Platform, null)).ToList()
                });
        }
        // Scoped test grants use the WebUI claim format: new Claim("velotime_access", "displays.manage|facility|{id}").
        return snapshot.Merge(AccessClaims.FromClaims(user));
    }

    /// <summary>A test claim granting <paramref name="permission"/> on one facility.</summary>
    public static Claim FacilityGrant(string permission, Guid facilityId) =>
        new(AccessClaims.ClaimType, $"{permission}|{AccessObjectTypes.Facility}|{facilityId:D}");

    /// <summary>Replaces the Access snapshot source with <see cref="Snapshot"/> (never cached).</summary>
    public static IServiceCollection UseLegacyTestAccess(this IServiceCollection services)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IAccessSnapshotSource)).ToList()) services.Remove(descriptor);
        services.AddScoped<IAccessSnapshotSource, LegacyTestAccessSnapshotSource>();
        return services;
    }
}

public sealed class LegacyTestAccessSnapshotSource : IAccessSnapshotSource
{
    public Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        Task.FromResult(LegacyTestAccess.Snapshot(user));

    public bool Cacheable => false;
}
