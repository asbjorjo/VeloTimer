using System.Security.Claims;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Model;
using VeloTime.Module.Access.Service;

namespace VeloTime.Module.Access.Api.Test;

public sealed class AccessCatalogTests
{
    private static readonly Guid Facility = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherFacility = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Every_role_permission_is_known_and_every_policy_exists()
    {
        foreach (var role in AccessRoles.All)
        {
            Assert.True(AccessObjectTypes.IsKnown(role.ObjectType), role.Name);
            Assert.All(role.Permissions, permission => Assert.Contains(permission, AccessPermissions.All));
        }
        Assert.Equal(AccessPolicies.All.Count, AccessPolicies.All.Select(p => p.Name).Distinct().Count());
        Assert.All(AccessPolicies.All, policy => Assert.Same(policy, AccessPolicies.Find(policy.Name)));
    }

    [Fact]
    public void Facility_display_admin_gets_displays_on_that_facility_only()
    {
        var snapshot = Build(Grant(AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility));

        Assert.True(snapshot.Has(AccessPermissions.DisplaysManage, AccessScope.Facility(Facility)));
        Assert.False(snapshot.Has(AccessPermissions.DisplaysManage, AccessScope.Facility(OtherFacility)));
        Assert.False(snapshot.Has(AccessPermissions.FacilityManage, AccessScope.Facility(Facility)));
        Assert.Equal([Facility], snapshot.ObjectsWith(AccessPermissions.DisplaysManage, AccessObjectTypes.Facility));
        // The Displays policy is an entry gate; the facility is checked per display.
        Assert.True(AccessPolicies.Find(AccessPolicies.Displays)!.IsSatisfiedBy(snapshot));
        Assert.False(AccessPolicies.Find(AccessPolicies.Facilities)!.IsSatisfiedBy(snapshot));
        Assert.False(AccessPolicies.Find(AccessPolicies.Timing)!.IsSatisfiedBy(snapshot));
        Assert.True(AccessPolicies.Find(AccessPolicies.References)!.IsSatisfiedBy(snapshot));
    }

    [Fact]
    public void Timing_viewer_can_view_but_not_manage()
    {
        var snapshot = Build(Grant(AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility));

        Assert.True(snapshot.Has(AccessPermissions.TranspondersView, AccessScope.Facility(Facility)));
        Assert.True(snapshot.Has(AccessPermissions.TimingView, AccessScope.Facility(Facility)));
        Assert.False(snapshot.HasAnywhere(AccessPermissions.TimingManage));
        Assert.True(AccessPolicies.Find(AccessPolicies.TimingView)!.IsSatisfiedBy(snapshot));
        Assert.True(AccessPolicies.Find(AccessPolicies.TranspondersSeen)!.IsSatisfiedBy(snapshot));
        Assert.False(AccessPolicies.Find(AccessPolicies.TransponderStatus)!.IsSatisfiedBy(snapshot));
        Assert.False(AccessPolicies.Find(AccessPolicies.Installations)!.IsSatisfiedBy(snapshot));
    }

    [Fact]
    public void Platform_admin_grant_covers_everything()
    {
        var snapshot = Build(Grant(AccessRoles.PlatformAdmin, AccessObjectTypes.Platform, null));

        Assert.True(snapshot.PlatformAdministrator);
        Assert.Null(snapshot.ObjectsWith(AccessPermissions.FacilityManage, AccessObjectTypes.Facility));
        Assert.All(AccessPolicies.All, policy => Assert.True(policy.IsSatisfiedBy(snapshot), policy.Name));
    }

    [Fact]
    public void Statistics_definitions_admin_satisfies_only_its_policies()
    {
        var snapshot = Build(Grant(AccessRoles.StatisticsDefinitionsAdmin, AccessObjectTypes.Platform, null));

        Assert.True(AccessPolicies.Find(AccessPolicies.Statistics)!.IsSatisfiedBy(snapshot));
        Assert.False(AccessPolicies.Find(AccessPolicies.Facilities)!.IsSatisfiedBy(snapshot));
        Assert.False(AccessPolicies.Find(AccessPolicies.Access)!.IsSatisfiedBy(snapshot));
    }

    [Fact]
    public void Grant_with_mismatched_object_type_is_ignored()
    {
        var snapshot = Build(Grant(AccessRoles.FacilityAdmin, AccessObjectTypes.Platform, null));
        Assert.Empty(snapshot.Permissions);
    }

    [Fact]
    public void Claims_round_trip_preserves_the_snapshot()
    {
        var snapshot = Build(Grant(AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility),
            Grant(AccessRoles.Coach, AccessObjectTypes.Rider, OtherFacility));
        snapshot.PlatformAdministrator = false;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(AccessClaims.ToClaims(snapshot), "test"));

        var copy = AccessClaims.FromClaims(principal);

        Assert.Equal(
            snapshot.Permissions.Select(p => (p.Permission, p.ObjectType, p.ObjectId)),
            copy.Permissions.Select(p => (p.Permission, p.ObjectType, p.ObjectId)));
        Assert.False(copy.PlatformAdministrator);
    }

    [Fact]
    public void Malformed_claims_are_dropped()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(AccessClaims.ClaimType, "displays.manage|facility|"),
            new Claim(AccessClaims.ClaimType, "displays.manage|galaxy|" + Facility),
            new Claim(AccessClaims.ClaimType, "nonsense"),
        ], "test"));

        Assert.Empty(AccessClaims.FromClaims(principal).Permissions);
    }

    [Fact]
    public void Realm_roles_map_to_break_glass_and_service_permissions()
    {
        var admin = Principal("velotime-admin");
        var processor = Principal("statistics-processor");
        var removedHumanRole = Principal("facilities-admin");

        Assert.True(Common.AdministrationAuthorization.RealmSnapshot(admin).PlatformAdministrator);
        Assert.True(Common.AdministrationAuthorization.RealmSnapshot(processor)
            .Has(AccessPermissions.TimingOwnershipRead, AccessScope.Platform));
        Assert.False(Common.AdministrationAuthorization.RealmSnapshot(removedHumanRole).HasAny);
    }

    [Fact]
    public void HeldRolesFollowGrantsPerObject()
    {
        Assert.Equal([AccessRoles.FacilityAdmin, AccessRoles.FacilityDisplayAdmin, AccessRoles.FacilityTimingViewer],
            AccessRoles.HeldBy(Build(Grant(AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility))));
        Assert.Equal([AccessRoles.Coach], AccessRoles.HeldBy(Build(Grant(AccessRoles.Coach, AccessObjectTypes.Rider, Guid.NewGuid()))));
        Assert.Equal([AccessRoles.PlatformAdmin, AccessRoles.StatisticsDefinitionsAdmin],
            AccessRoles.HeldBy(new AccessSnapshotDTO { PlatformAdministrator = true }));
        Assert.Equal([AccessRoles.StatisticsDefinitionsAdmin],
            AccessRoles.HeldBy(Build(Grant(AccessRoles.StatisticsDefinitionsAdmin, AccessObjectTypes.Platform, null))));

        // Permissions split across two facilities do not add up to a role on either.
        var split = new AccessSnapshotDTO
        {
            Permissions = [new(AccessPermissions.TimingView, AccessObjectTypes.Facility, Facility),
                new(AccessPermissions.TranspondersView, AccessObjectTypes.Facility, OtherFacility)]
        };
        Assert.Empty(AccessRoles.HeldBy(split));
        Assert.Empty(AccessRoles.HeldBy(AccessSnapshotDTO.Empty(Guid.NewGuid())));
    }

    private static ClaimsPrincipal Principal(string role) => new(new ClaimsIdentity(
        [new Claim("sub", Guid.NewGuid().ToString()), new Claim("realm_access", $$"""{"roles":["{{role}}"]}""")], "test"));

    private static AccessSnapshotDTO Build(params AccessGrant[] grants) => AccessService.BuildSnapshot(Guid.NewGuid(), grants);

    private static AccessGrant Grant(string role, string objectType, Guid? objectId) => new()
    {
        Id = Guid.NewGuid(), SubjectUserId = Guid.NewGuid(), Role = role, ObjectType = objectType, ObjectId = objectId,
        GrantedBy = Guid.NewGuid(), GrantedAt = DateTime.UtcNow
    };
}
