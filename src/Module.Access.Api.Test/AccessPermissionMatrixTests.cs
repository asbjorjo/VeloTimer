using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Model;
using VeloTime.Module.Access.Service;
using VeloTime.Module.Common;

namespace VeloTime.Module.Access.Api.Test;

/// <summary>
/// Requirement tests for access control (docs/access-control-plan.md phase 4): the permission matrix. Each row is a
/// principal (every catalogue role on its scope, the break-glass and service realm roles, a plain user and an
/// anonymous caller); the columns are every named policy and the object checks APIs make. The expectations are written
/// out from api/access-contract.md, not derived from <see cref="AccessRoles"/> or <see cref="AccessPolicies"/>, so a
/// catalogue or policy change fails here until the matrix (and the contract) is updated deliberately.
/// The grant part runs through <see cref="AccessService.BuildSnapshot"/> and the server pipeline
/// (<c>AddAdministrationAuthorization</c>, <see cref="AccessSnapshotResolver"/>, <see cref="AccessAuthorizationHandler"/>).
/// </summary>
public sealed class AccessPermissionMatrixTests
{
    private static readonly Guid UserId = Guid.Parse("a1a1a1a1-0000-4000-8000-000000000001");
    private static readonly Guid FacilityF = Guid.Parse("f0f0f0f0-0000-4000-8000-00000000000f");
    private static readonly Guid OtherFacility = Guid.Parse("f0f0f0f0-0000-4000-8000-0000000000aa");
    private static readonly Guid RiderR = Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b");
    private static readonly Guid OtherRider = Guid.Parse("b2b2b2b2-0000-4000-8000-0000000000bb");

    // Literal names on purpose: these are the contract, not the code under test.
    private static readonly string[] Policies =
    [
        "Facilities.Admin", "Timing.Admin", "Statistics.Admin", "Displays.Admin", "CoursePointTimingLink.Write",
        "Administration.References", "Timing.Ownership.Read", "Transponder.Status.Admin", "Notifications.Admin", "Access.Admin",
        "Timing.Installations.Admin", "Timing.View", "Transponders.Seen", "Statistics.Entries.Moderate", "Facilities.Subscriptions.Admin",
        "Notifications.Send", "Facility.Overview", "Statistics.Sessions.Export", "Messaging.Admin",
        "Challenges.Admin", "Statistics.Scores.Read", "BugReports.Admin"
    ];

    private static readonly string[] Permissions =
    [
        "access.manage", "facility.manage", "displays.manage", "timing.view", "timing.manage", "transponders.view",
        "entries.moderate", "statistics.definitions.manage", "statistics.recompute", "notifications.manage", "rider.view",
        "timing.ownership.read", "facility.subscription.manage", "notifications.send", "statistics.sessions.export", "messaging.manage",
        "challenges.manage", "statistics.scores.read"
    ];

    private static readonly string[] FacilityAdminPermissions =
        ["facility.manage", "displays.manage", "timing.view", "timing.manage", "transponders.view", "entries.moderate", "access.manage",
         "notifications.manage", "challenges.manage"];

    /// <summary>
    /// One row of the matrix. The permission sets say what <c>Has(permission, scope)</c> answers on facility F, another
    /// facility, the platform, rider R and another rider; <see cref="CoachOfRider"/> is <c>HasGrantOn("rider.view", Rider(R))</c>.
    /// </summary>
    public sealed record Expectation(
        string[] Policies,
        string[] OnFacility,
        string[] OnOtherFacility,
        string[] OnPlatform,
        string[] OnRider,
        string[] OnOtherRider,
        bool CoachOfRider);

    private static Expectation Everywhere(string[] policies, string[] permissions, bool coach = false) =>
        new(policies, permissions, permissions, permissions, permissions, permissions, coach);

    private static readonly Dictionary<string, (Func<ClaimsPrincipal> Principal, AccessGrant[] Grants, Expectation Expected)> Matrix = new()
    {
        // Platform admin: every policy and every permission on every object, but no coach view without an invite (decision 2).
        ["platform-admin on the platform"] = (User, [Grant("platform-admin", "platform", null)],
            Everywhere(Policies, Permissions)),

        // Platform grants cover every object; only the definitions policy (and reference lookups) open.
        ["statistics-definitions-admin on the platform"] = (User, [Grant("statistics-definitions-admin", "platform", null)],
            Everywhere(["Statistics.Admin", "Administration.References"], ["statistics.definitions.manage", "statistics.recompute"])),

        // Facility grants open the Anywhere entry gates only; the Platform policies stay closed (contract "Facility scope").
        ["facility-admin on F"] = (User, [Grant("facility-admin", "facility", FacilityF)],
            new(["Facilities.Admin", "Displays.Admin", "CoursePointTimingLink.Write", "Access.Admin", "Timing.Installations.Admin", "Notifications.Admin",
                    "Timing.View", "Transponders.Seen", "Statistics.Entries.Moderate", "Administration.References", "Facility.Overview", "Challenges.Admin"],
                FacilityAdminPermissions, [], [], [], [], false)),

        ["facility-display-admin on F"] = (User, [Grant("facility-display-admin", "facility", FacilityF)],
            new(["Displays.Admin", "Administration.References", "Facility.Overview"], ["displays.manage"], [], [], [], [], false)),

        ["facility-timing-viewer on F"] = (User, [Grant("facility-timing-viewer", "facility", FacilityF)],
            new(["Timing.View", "Transponders.Seen", "Administration.References", "Facility.Overview"], ["timing.view", "transponders.view"], [], [], [], [], false)),

        // A coach holds rider.view on that rider only, and that is a grant on exactly the rider.
        ["coach on R"] = (User, [Grant("coach", "rider", RiderR)],
            new(["Administration.References"], [], [], [], ["rider.view"], [], true)),

        // Break-glass realm role: a platform admin from the token, no coach view without a coach grant.
        ["velotime-admin realm role"] = (() => User("velotime-admin"), [],
            Everywhere(Policies, Permissions)),

        // Service realm roles map to platform permissions locally.
        ["statistics-processor service account"] = (() => ServiceAccount("statistics-processor"), [],
            Everywhere(["Timing.Ownership.Read", "Notifications.Send", "Administration.References"],
                ["timing.ownership.read", "notifications.send"])),

        ["export-api service account"] = (() => ServiceAccount("export-api"), [],
            Everywhere(["Notifications.Send", "Statistics.Sessions.Export", "Administration.References"],
                ["statistics.sessions.export", "notifications.send"])),

        ["challenges-api service account"] = (() => ServiceAccount("challenges-api"), [],
            Everywhere(["Notifications.Send", "Statistics.Scores.Read", "Administration.References"],
                ["statistics.scores.read", "notifications.send"])),

        // A signed-in user with no grants, and a removed human realm role that must no longer mean anything.
        ["plain user"] = (User, [], Everywhere([], [])),
        ["removed timing-admin realm role"] = (() => User("timing-admin"), [], Everywhere([], [])),

        // Not signed in: the policies require an authenticated user; resource checks fail too.
        ["anonymous"] = (() => new ClaimsPrincipal(new ClaimsIdentity()), [], Everywhere([], [])),
    };

    public static TheoryData<string> Rows() => [.. Matrix.Keys];

    [Fact]
    public void Matrix_columns_cover_every_policy_permission_and_role()
    {
        Assert.Equal(Policies.Order(StringComparer.Ordinal), AccessPolicies.All.Select(policy => policy.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Permissions.Order(StringComparer.Ordinal), AccessPermissions.All.Order(StringComparer.Ordinal));
        var rolesInMatrix = Matrix.Values.SelectMany(row => row.Grants).Select(grant => grant.Role).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(rolesInMatrix, AccessRoles.All.Select(role => role.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "challenges-api", "export-api", "statistics-processor" }, AccessRealmRoles.ServicePermissions.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Named_policies_match_the_matrix(string row)
    {
        var (principal, grants, expected) = Matrix[row];
        using var provider = Services(grants);
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var user = principal();

        var actual = new List<string>();
        foreach (var policy in Policies)
            if ((await authorization.AuthorizeAsync(user, policy)).Succeeded) actual.Add(policy);

        Assert.Equal(expected.Policies.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Object_checks_match_the_matrix(string row)
    {
        var (principal, grants, expected) = Matrix[row];
        using var provider = Services(grants);
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var user = principal();
        var snapshot = await provider.CreateScope().ServiceProvider.GetRequiredService<IAccessSnapshotResolver>()
            .GetAsync(user, CancellationToken.None);

        foreach (var (scope, permissions, label) in new[]
                 {
                     (AccessScope.Facility(FacilityF), expected.OnFacility, "Facility(F)"),
                     (AccessScope.Facility(OtherFacility), expected.OnOtherFacility, "Facility(other)"),
                     (AccessScope.Platform, expected.OnPlatform, "Platform"),
                     (AccessScope.Rider(RiderR), expected.OnRider, "Rider(R)"),
                     (AccessScope.Rider(OtherRider), expected.OnOtherRider, "Rider(other)"),
                 })
        {
            var held = new List<string>();
            var authorized = new List<string>();
            foreach (var permission in Permissions)
            {
                if (snapshot.Has(permission, scope)) held.Add(permission);
                if ((await authorization.AuthorizeAsync(user, scope, AdministrationAuthorization.Permission(permission))).Succeeded)
                    authorized.Add(permission);
            }
            // Anonymous callers resolve an empty snapshot and are refused by the handler before it is consulted.
            Assert.True(permissions.Order(StringComparer.Ordinal).SequenceEqual(authorized.Order(StringComparer.Ordinal)),
                $"{row}: AuthorizeAsync on {label} expected [{string.Join(", ", permissions)}], got [{string.Join(", ", authorized)}].");
            if (user.Identity?.IsAuthenticated == true)
                Assert.True(permissions.Order(StringComparer.Ordinal).SequenceEqual(held.Order(StringComparer.Ordinal)),
                    $"{row}: Has on {label} expected [{string.Join(", ", permissions)}], got [{string.Join(", ", held)}].");
        }

        Assert.Equal(expected.CoachOfRider, snapshot.HasGrantOn("rider.view", AccessScope.Rider(RiderR)));
        Assert.False(snapshot.HasGrantOn("rider.view", AccessScope.Rider(OtherRider)));
        Assert.Equal(expected.CoachOfRider ? new[] { RiderR } : Array.Empty<Guid>(), snapshot.CoachedRiders());
    }

    private static ServiceProvider Services(AccessGrant[] grants)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdministrationAuthorization();
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IAccessSnapshotSource)).ToList()) services.Remove(descriptor);
        services.AddSingleton<IAccessSnapshotSource>(new GrantSource(grants));
        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal User() => User([]);

    private static ClaimsPrincipal User(params string[] realmRoles)
    {
        List<Claim> claims = [new("sub", UserId.ToString()), new("preferred_username", "rider@example.test")];
        if (realmRoles.Length > 0) claims.Add(new Claim("realm_access", JsonSerializer.Serialize(new { roles = realmRoles })));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static ClaimsPrincipal ServiceAccount(string realmRole) => new(new ClaimsIdentity(
    [
        new Claim("sub", UserId.ToString()), new Claim("preferred_username", $"service-account-{realmRole}"),
        new Claim("realm_access", JsonSerializer.Serialize(new { roles = new[] { realmRole } }))
    ], "test"));

    private static AccessGrant Grant(string role, string objectType, Guid? objectId) => new()
    {
        Id = Guid.NewGuid(), SubjectUserId = UserId, Role = role, ObjectType = objectType, ObjectId = objectId,
        GrantedBy = Guid.NewGuid(), GrantedAt = DateTime.UtcNow
    };

    /// <summary>Access's own grant expansion over the row's grants, as <c>GET /api/access/me/snapshot</c> would answer.</summary>
    private sealed class GrantSource(AccessGrant[] grants) : IAccessSnapshotSource
    {
        public bool Cacheable => false;

        public Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult(AccessService.BuildSnapshot(AdministrationAuthorization.UserId(user) ?? Guid.Empty, grants));
    }
}
