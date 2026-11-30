using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.Module.Access.Api.Test;

/// <summary><c>GET /api/access/audit</c>: grant and invite history on one object, for the people who manage it.</summary>
[Collection(nameof(AccessApiCollection))]
public sealed class AccessAuditTests(PostgresFixture database) : IAsyncLifetime
{
    private static readonly Guid Facility = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherFacility = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly Guid admin = Guid.NewGuid(), alice = Guid.NewGuid(), bob = Guid.NewGuid(), carol = Guid.NewGuid(), rider = Guid.NewGuid();
    private AccessApiFactory factory = null!;
    private DateTimeOffset start;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFixture.ConfigurationKey))) return;
        await database.ResetAsync();
        factory = new AccessApiFactory(database);
        start = factory.Clock.Now;
    }

    public async Task DisposeAsync()
    {
        if (factory is not null) await factory.DisposeAsync();
    }

    private HttpClient Admin => factory.ClientFor(admin, AccessRealmRoles.PlatformAdministrator);

    /// <summary>Moves the clock to <paramref name="minutes"/> after the start and returns that instant.</summary>
    private DateTimeOffset At(int minutes) => factory.Clock.Now = start.AddMinutes(minutes);

    private static string AuditUrl(string objectType, Guid? objectId, int? limit = null) =>
        $"{AccessRoutes.Audit}?objectType={objectType}" + (objectId is { } id ? $"&objectId={id}" : "") + (limit is { } l ? $"&limit={l}" : "");

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
    }

    [PostgresFact]
    public async Task Facility_audit_lists_grant_and_invite_changes_newest_first()
    {
        At(0);
        var aliceGrant = await ReadAsync<AccessGrantDTO>(await Admin.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility, SubjectName: "Alice A")),
            HttpStatusCode.Created);
        await Admin.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(carol, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, OtherFacility));
        var aliceClient = factory.ClientFor(alice);

        At(1);
        var invite = await ReadAsync<AccessInviteCreatedDTO>(await aliceClient.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility)), HttpStatusCode.Created);
        At(2);
        var bobClient = factory.ClientFor(bob, new Dictionary<string, string> { ["name"] = "Bob B" });
        var bobGrant = await ReadAsync<AccessGrantDTO>(await bobClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(invite.Token)));
        At(3);
        var withdrawn = await ReadAsync<AccessInviteCreatedDTO>(await aliceClient.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility)), HttpStatusCode.Created);
        At(4);
        Assert.Equal(HttpStatusCode.OK, (await aliceClient.DeleteAsync($"{AccessRoutes.Invites}/{withdrawn.Invite.Id}")).StatusCode);
        At(5);
        Assert.Equal(HttpStatusCode.OK, (await bobClient.DeleteAsync($"{AccessRoutes.Grants}/{bobGrant.Id}")).StatusCode);
        At(6);
        var carolGrant = await ReadAsync<AccessGrantDTO>(await Admin.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(carol, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility)), HttpStatusCode.Created);
        At(7);
        Assert.Equal(HttpStatusCode.OK, (await aliceClient.DeleteAsync($"{AccessRoutes.Grants}/{carolGrant.Id}")).StatusCode);

        var expected = new AccessAuditEventDTO[]
        {
            new(start.AddMinutes(7), AccessAuditKinds.Revoked, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility, alice, carol, null, carolGrant.Id, null),
            new(start.AddMinutes(6), AccessAuditKinds.Granted, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility, admin, carol, null, carolGrant.Id, null),
            new(start.AddMinutes(5), AccessAuditKinds.Left, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility, bob, bob, "Bob B", bobGrant.Id, invite.Invite.Id),
            new(start.AddMinutes(4), AccessAuditKinds.InviteRevoked, AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility, alice, null, null, null, withdrawn.Invite.Id),
            new(start.AddMinutes(3), AccessAuditKinds.InviteCreated, AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility, alice, null, null, null, withdrawn.Invite.Id),
            // Accepting creates the grant at the same instant; the grant (by the invite's creator) is listed first.
            new(start.AddMinutes(2), AccessAuditKinds.Granted, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility, alice, bob, "Bob B", bobGrant.Id, invite.Invite.Id),
            new(start.AddMinutes(2), AccessAuditKinds.InviteAccepted, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility, bob, bob, "Bob B", bobGrant.Id, invite.Invite.Id),
            new(start.AddMinutes(1), AccessAuditKinds.InviteCreated, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility, alice, null, null, null, invite.Invite.Id),
            new(start, AccessAuditKinds.Granted, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility, admin, alice, "Alice A", aliceGrant.Id, null),
        };

        // The facility admin and a platform admin see the same history; the other facility's grant is not in it.
        foreach (var client in new[] { aliceClient, Admin })
            Assert.Equal(expected, await ReadAsync<List<AccessAuditEventDTO>>(await client.GetAsync(AuditUrl(AccessObjectTypes.Facility, Facility))));
        Assert.Equal(expected[..3], await ReadAsync<List<AccessAuditEventDTO>>(await aliceClient.GetAsync(AuditUrl(AccessObjectTypes.Facility, Facility, 3))));
        Assert.Equal(expected[..1], await ReadAsync<List<AccessAuditEventDTO>>(await aliceClient.GetAsync(AuditUrl(AccessObjectTypes.Facility, Facility, 1))));
    }

    [PostgresFact]
    public async Task Facility_admin_sees_only_their_own_facility()
    {
        await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility));
        await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(carol, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, OtherFacility));
        await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(bob, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility));
        var aliceClient = factory.ClientFor(alice);

        await AssertProblemAsync(await aliceClient.GetAsync(AuditUrl(AccessObjectTypes.Facility, OtherFacility)), HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        await AssertProblemAsync(await aliceClient.GetAsync(AuditUrl(AccessObjectTypes.Platform, null)), HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        await AssertProblemAsync(await aliceClient.GetAsync(AccessRoutes.Audit), HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        // A display admin of the facility does not manage access on it.
        await AssertProblemAsync(await factory.ClientFor(bob).GetAsync(AuditUrl(AccessObjectTypes.Facility, Facility)), HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        await AssertProblemAsync(await factory.ClientFor(rider).GetAsync(AuditUrl(AccessObjectTypes.Facility, Facility)), HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);

        var own = await ReadAsync<List<AccessAuditEventDTO>>(await aliceClient.GetAsync(AuditUrl(AccessObjectTypes.Facility, Facility)));
        Assert.Equal([bob, alice], own.Select(e => e.SubjectUserId!.Value).OrderBy(id => id == alice));
        Assert.All(own, e => Assert.Equal((AccessObjectTypes.Facility, (Guid?)Facility, AccessAuditKinds.Granted), (e.ObjectType, e.ObjectId, e.Kind)));

        var platform = await ReadAsync<List<AccessAuditEventDTO>>(await Admin.GetAsync(AuditUrl(AccessObjectTypes.Platform, null)));
        Assert.Empty(platform);
    }

    [PostgresFact]
    public async Task Rider_sees_their_own_coach_history_and_nobody_else_does()
    {
        var riderClient = factory.ClientFor(rider);
        At(0);
        var invite = await ReadAsync<AccessInviteCreatedDTO>(await riderClient.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, rider)), HttpStatusCode.Created);
        At(1);
        var coachClient = factory.ClientFor(bob, new Dictionary<string, string> { ["preferred_username"] = "coach-bob" });
        var grant = await ReadAsync<AccessGrantDTO>(await coachClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(invite.Token)));
        At(2);
        Assert.Equal(HttpStatusCode.OK, (await coachClient.DeleteAsync($"{AccessRoutes.Grants}/{grant.Id}")).StatusCode);

        var events = await ReadAsync<List<AccessAuditEventDTO>>(await riderClient.GetAsync(AuditUrl(AccessObjectTypes.Rider, rider)));
        Assert.Equal([AccessAuditKinds.Left, AccessAuditKinds.Granted, AccessAuditKinds.InviteAccepted, AccessAuditKinds.InviteCreated],
            events.Select(e => e.Kind));
        Assert.Equal([bob, rider, bob, rider], events.Select(e => e.ActorId));
        Assert.All(events.Take(3), e => Assert.Equal(((Guid?)bob, "coach-bob"), (e.SubjectUserId, e.SubjectName)));

        // The coach (even before leaving), a platform admin and other users cannot read a rider's history.
        foreach (var client in new[] { coachClient, Admin, factory.ClientFor(alice) })
            await AssertProblemAsync(await client.GetAsync(AuditUrl(AccessObjectTypes.Rider, rider)), HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
    }

    [PostgresFact]
    public async Task Invalid_objects_and_limits_are_rejected()
    {
        foreach (var url in new[]
                 {
                     AuditUrl(AccessObjectTypes.Platform, Guid.NewGuid()), AuditUrl(AccessObjectTypes.Facility, null), AuditUrl("club", Guid.NewGuid()),
                     AuditUrl(AccessObjectTypes.Platform, null, 0), AuditUrl(AccessObjectTypes.Platform, null, AccessAuditLimits.MaxLimit + 1),
                 })
            await AssertProblemAsync(await Admin.GetAsync(url), HttpStatusCode.BadRequest, AccessProblemCodes.ScopeMismatch);
        Assert.Equal(HttpStatusCode.OK, (await Admin.GetAsync(AuditUrl(AccessObjectTypes.Platform, null, AccessAuditLimits.MaxLimit))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(AccessRoutes.Audit)).StatusCode);
    }
}
