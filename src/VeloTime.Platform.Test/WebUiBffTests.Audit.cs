using System.Net;
using System.Security.Claims;
using System.Text.Json;
using VeloTime.Module.Access.Client;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using Wire = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

/// <summary>
/// The access audit through the BFF (api/access-contract.md "Audit"): <c>GET /api/admin/access/audit</c> behind
/// <c>Access.Admin</c>, forwarding to Access <c>ListAccessAudit</c> with the user's token and adding display names from
/// Statistics or the recorded holder names, never emails; and <c>GET /api/access/me/coach-history</c>, the same for the
/// signed-in rider's own rider object without <c>Access.Admin</c>.
/// </summary>
public sealed partial class WebUiBffTests
{
    private static readonly Guid AuditFacility = Guid.Parse("a0d10000-0000-4000-8000-0000000000f1");
    private static readonly Guid AuditAdmin = Guid.Parse("a0d10000-0000-4000-8000-0000000000a1");
    private static readonly Guid AuditHolder = Guid.Parse("a0d10000-0000-4000-8000-0000000000b1");
    private static readonly Guid AuditStranger = Guid.Parse("a0d10000-0000-4000-8000-0000000000c1");

    private static Claim AuditManager => new(AccessClaims.ClaimType, $"{AccessPermissions.AccessManage}|{AccessObjectTypes.Facility}|{AuditFacility:D}");

    [Fact]
    public async Task AccessAudit_ForwardsToAccessAndNamesThePeopleInIt()
    {
        var at = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var grantId = Guid.NewGuid();
        var events = new List<AccessAuditEventDTO>
        {
            // The holder left: their own recorded name names them as the actor too.
            new(at.AddMinutes(2), AccessAuditKinds.Left, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, AuditFacility,
                AuditHolder, AuditHolder, "Hanne Holder", grantId, null),
            // A direct grant by an admin with a public profile; the stranger has neither a profile name nor a recorded one.
            new(at.AddMinutes(1), AccessAuditKinds.Granted, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, AuditFacility,
                AuditAdmin, AuditHolder, "Hanne Holder", grantId, null),
            new(at, AccessAuditKinds.InviteCreated, AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, AuditFacility,
                AuditStranger, null, null, null, Guid.NewGuid()),
        };
        var access = PlatformServiceTests.TestProxy.Create<IAccessClient>((method, args) =>
        {
            Assert.Equal(nameof(IAccessClient.ListAccessAuditAsync), method.Name);
            Assert.Equal((AccessObjectTypes.Facility, (Guid?)AuditFacility, (int?)AccessAuditLimits.DefaultLimit), ((string?)args[0], (Guid?)args[1], (int?)args[2]));
            return (ICollection<AccessAuditEventDTO>)events;
        });
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) =>
        {
            Assert.Equal(nameof(Wire.IStatisticsClient.ResolveOwnerProfilesAsync), method.Name);
            Assert.Equal(new[] { AuditAdmin, AuditHolder, AuditStranger }.Order(), ((Wire.ResolveOwnerProfilesRequest)args[0]!).UserIds.Order());
            return (ICollection<Wire.OwnerProfileDTO>)[new Wire.OwnerProfileDTO { UserId = AuditAdmin, ProfileName = "Ada Admin" }];
        });
        await using var app = await CreateCoachAppAsync(statistics, access, [AuditManager]);
        using var client = CreateClient(app);
        await client.GetAsync("signin");

        using var response = await client.GetAsync($"api/admin/access/audit?objectType=facility&objectId={AuditFacility}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("@", await response.Content.ReadAsStringAsync());

        var audit = await new AccessAdministrationHttpService(client).ListAuditAsync(AccessObjectTypes.Facility, AuditFacility, CancellationToken.None);
        Assert.Equal(events, audit.Select(view => view.Event));
        Assert.Equal([("Hanne Holder", "Hanne Holder"), ("Ada Admin", "Hanne Holder"), (null, null)],
            audit.Select(view => (view.ActorName, view.SubjectDisplayName)));
    }

    [Fact]
    public async Task AccessAudit_NeedsAccessAdminAndForwardsAccessRefusals()
    {
        var access = PlatformServiceTests.TestProxy.Create<IAccessClient>((_, _) =>
            throw new ApiException<ProblemDetails>("forbidden", 403, "", new Dictionary<string, IEnumerable<string>>(),
                new ProblemDetails { Code = AccessProblemCodes.Forbidden }, null));

        // A rider without access.manage anywhere does not pass the BFF gate; Access is never asked.
        await using (var app = await CreateCoachAppAsync(access: access))
        {
            using var client = CreateClient(app);
            await client.GetAsync("signin");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"api/admin/access/audit?objectType=facility&objectId={AuditFacility}")).StatusCode);
            Assert.Empty(((PlatformServiceTests.TestProxy)(object)access).Calls);
        }

        // A facility admin asking about another object gets Access's 403 and its code.
        await using (var app = await CreateCoachAppAsync(access: access, extraClaims: [AuditManager]))
        {
            using var client = CreateClient(app);
            await client.GetAsync("signin");
            using var response = await client.GetAsync($"api/admin/access/audit?objectType=facility&objectId={Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(AccessProblemCodes.Forbidden, body.RootElement.GetProperty("code").GetString());
            var exception = await Assert.ThrowsAsync<AccessUiException>(() =>
                new AccessAdministrationHttpService(client).ListAuditAsync(AccessObjectTypes.Platform, null, CancellationToken.None));
            Assert.Equal((403, AccessProblemCodes.Forbidden), (exception.Status, exception.Code));
        }
    }

    [Fact]
    public async Task CoachHistory_ReadsOnlyTheCallersOwnRiderObject()
    {
        var at = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var coach = Guid.NewGuid();
        var invite = Guid.NewGuid();
        var events = new List<AccessAuditEventDTO>
        {
            new(at.AddMinutes(1), AccessAuditKinds.InviteAccepted, AccessRoles.Coach, AccessObjectTypes.Rider, CoachSelf, coach, coach, "Coach Carter", Guid.NewGuid(), invite),
            new(at, AccessAuditKinds.InviteCreated, AccessRoles.Coach, AccessObjectTypes.Rider, CoachSelf, CoachSelf, null, null, null, invite),
            // Never another object's events, even if Access returned one.
            new(at, AccessAuditKinds.Granted, AccessRoles.Coach, AccessObjectTypes.Rider, CoachRider, CoachRider, Guid.NewGuid(), "Someone else", Guid.NewGuid(), null),
            // Personal token events belong to the token list, not the coach history.
            new(at, AccessAuditKinds.TokenCreated, PersonalTokenScopes.LiveRead, AccessObjectTypes.Rider, CoachSelf, CoachSelf, null, null, null, null,
                Guid.NewGuid(), "Pacing app"),
        };
        var access = PlatformServiceTests.TestProxy.Create<IAccessClient>((method, args) =>
        {
            Assert.Equal(nameof(IAccessClient.ListAccessAuditAsync), method.Name);
            return (ICollection<AccessAuditEventDTO>)events;
        });
        // The rider may not resolve owner profiles: names fall back to the recorded ones.
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((_, _) =>
            throw new Wire.ApiException("forbidden", 403, "", new Dictionary<string, IEnumerable<string>>(), null));
        // A plain rider: no access.manage anywhere, so the admin route is closed to them.
        await using var app = await CreateCoachAppAsync(statistics, access);
        using var client = CreateClient(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/access/me/coach-history")).StatusCode);
        await client.GetAsync("signin");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"api/admin/access/audit?objectType=rider&objectId={CoachSelf}")).StatusCode);

        // A query naming another rider is ignored: the object is always the caller.
        using var response = await client.GetAsync($"api/access/me/coach-history?objectType=rider&objectId={CoachRider}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var history = await new AccessAdministrationHttpService(client).MyCoachHistoryAsync(CancellationToken.None);

        Assert.Equal(events.Take(2), history.Select(view => view.Event));
        Assert.Equal([("Coach Carter", "Coach Carter"), (null, null)], history.Select(view => (view.ActorName, view.SubjectDisplayName)));
        var calls = ((PlatformServiceTests.TestProxy)(object)access).Calls;
        Assert.Equal(2, calls.Count);
        Assert.All(calls, call => Assert.Equal((AccessObjectTypes.Rider, (Guid?)CoachSelf, (int?)AccessAuditLimits.DefaultLimit),
            ((string?)call.Arguments[0], (Guid?)call.Arguments[1], (int?)call.Arguments[2])));
    }

    [Fact]
    public async Task CoachHistory_ForwardsAccessRefusals()
    {
        var access = PlatformServiceTests.TestProxy.Create<IAccessClient>((_, _) =>
            throw new ApiException<ProblemDetails>("forbidden", 403, "", new Dictionary<string, IEnumerable<string>>(),
                new ProblemDetails { Code = AccessProblemCodes.Forbidden }, null));
        await using var app = await CreateCoachAppAsync(access: access);
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var exception = await Assert.ThrowsAsync<AccessUiException>(() => new AccessAdministrationHttpService(client).MyCoachHistoryAsync(CancellationToken.None));
        Assert.Equal((403, AccessProblemCodes.Forbidden), (exception.Status, exception.Code));
    }
}
