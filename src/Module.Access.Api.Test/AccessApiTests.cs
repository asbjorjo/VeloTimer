using System.Net;
using VeloTime.Module.Access.Service;
using System.Net.Http.Json;
using System.Text.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.TestSupport;

namespace VeloTime.Module.Access.Api.Test;

[CollectionDefinition(nameof(AccessApiCollection))]
public sealed class AccessApiCollection : ICollectionFixture<PostgresFixture>;

[Collection(nameof(AccessApiCollection))]
public sealed class AccessApiTests(PostgresFixture database) : IAsyncLifetime
{
    private static readonly Guid Facility = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherFacility = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly Guid admin = Guid.NewGuid(), alice = Guid.NewGuid(), bob = Guid.NewGuid(), rider = Guid.NewGuid();
    private AccessApiFactory factory = null!;

    public async Task InitializeAsync()
    {
        if (IntegrationEnvironment.IsMissing(PostgresFixture.ConfigurationKey)) return;
        await database.ResetAsync();
        factory = new AccessApiFactory(database);
    }

    public async Task DisposeAsync()
    {
        if (factory is not null) await factory.DisposeAsync();
    }

    private HttpClient Admin => factory.ClientFor(admin, AccessRealmRoles.PlatformAdministrator);

    private async Task<AccessGrantDTO> GrantAsync(Guid user, string role, string objectType, Guid? objectId)
    {
        var response = await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(user, role, objectType, objectId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccessGrantDTO>())!;
    }

    private static async Task<AccessSnapshotDTO> SnapshotAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AccessSnapshotDTO>(AccessRoutes.MySnapshot))!;

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
    }

    [PostgresFact]
    public async Task Anonymous_callers_are_rejected()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(AccessRoutes.MySnapshot)).StatusCode);
    }

    [PostgresFact]
    public async Task Direct_grant_shows_in_the_snapshot_and_revoke_removes_it()
    {
        var aliceClient = factory.ClientFor(alice);
        Assert.Empty((await SnapshotAsync(aliceClient)).Permissions);

        var grant = await GrantAsync(alice, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility);
        var snapshot = await SnapshotAsync(aliceClient);
        Assert.True(snapshot.Has(AccessPermissions.DisplaysManage, AccessScope.Facility(Facility)));
        Assert.False(snapshot.Has(AccessPermissions.DisplaysManage, AccessScope.Facility(OtherFacility)));

        var revoked = await Admin.DeleteAsync($"{AccessRoutes.Grants}/{grant.Id}");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Empty((await SnapshotAsync(aliceClient)).Permissions);
    }

    [PostgresFact]
    public async Task Duplicate_live_grant_conflicts()
    {
        await GrantAsync(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility);
        var again = await Admin.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility));
        await AssertProblemAsync(again, HttpStatusCode.Conflict, AccessProblemCodes.AlreadyGranted);
    }

    [PostgresFact]
    public async Task Facility_admins_grant_directly_on_their_own_facility_only()
    {
        await GrantAsync(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility);
        var aliceClient = factory.ClientFor(alice);
        var granted = await aliceClient.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(bob, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility, SubjectName: "Bob"));
        Assert.Equal(HttpStatusCode.Created, granted.StatusCode);
        var grant = (await granted.Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        Assert.Equal((bob, alice, "Bob"), (grant.UserId, grant.GrantedBy, grant.SubjectName));
        Assert.True((await SnapshotAsync(factory.ClientFor(bob))).Has(AccessPermissions.DisplaysManage, AccessScope.Facility(Facility)));

        await AssertProblemAsync(await aliceClient.PostAsJsonAsync(AccessRoutes.Grants,
                new CreateAccessGrantRequest(bob, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, OtherFacility)),
            HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        await AssertProblemAsync(await aliceClient.PostAsJsonAsync(AccessRoutes.Grants,
                new CreateAccessGrantRequest(bob, AccessRoles.PlatformAdmin, AccessObjectTypes.Platform, null)),
            HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        // A user without Access management may not grant at all.
        await AssertProblemAsync(await factory.ClientFor(bob).PostAsJsonAsync(AccessRoutes.Grants,
                new CreateAccessGrantRequest(rider, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility)),
            HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
    }

    [PostgresFact]
    public async Task Riders_add_a_coach_directly_and_nobody_else_can()
    {
        var riderClient = factory.ClientFor(rider);
        var granted = await riderClient.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(bob, AccessRoles.Coach, AccessObjectTypes.Rider, rider, SubjectName: "Coach Bob"));
        Assert.Equal(HttpStatusCode.Created, granted.StatusCode);
        Assert.True((await SnapshotAsync(factory.ClientFor(bob))).HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(rider)));

        // Platform admins and other users may not hand out coach access to someone else's data (decision 2); admins may
        // only coach themselves in (see the next test).
        await AssertProblemAsync(await Admin.PostAsJsonAsync(AccessRoutes.Grants,
                new CreateAccessGrantRequest(alice, AccessRoles.Coach, AccessObjectTypes.Rider, rider)),
            HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        await AssertProblemAsync(await factory.ClientFor(alice).PostAsJsonAsync(AccessRoutes.Grants,
                new CreateAccessGrantRequest(alice, AccessRoles.Coach, AccessObjectTypes.Rider, rider)),
            HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        await AssertProblemAsync(await riderClient.PostAsJsonAsync(AccessRoutes.Grants,
                new CreateAccessGrantRequest(rider, AccessRoles.Coach, AccessObjectTypes.Rider, rider)),
            HttpStatusCode.BadRequest, AccessProblemCodes.ScopeMismatch);
    }

    [PostgresFact]
    public async Task Platform_admins_make_themselves_coach_of_any_rider_without_an_invite()
    {
        var granted = await Admin.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(admin, AccessRoles.Coach, AccessObjectTypes.Rider, rider, SubjectName: "Admin"));
        Assert.Equal(HttpStatusCode.Created, granted.StatusCode);
        var grant = (await granted.Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        Assert.True((await SnapshotAsync(Admin)).HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(rider)));

        // The rider sees the admin among their coaches and can revoke the grant; the admin can drop it too.
        var riderClient = factory.ClientFor(rider);
        var coaches = await riderClient.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Rider}&objectId={rider}");
        Assert.Contains(coaches!, g => g.Id == grant.Id && g.UserId == admin);
        Assert.Equal(HttpStatusCode.OK, (await riderClient.DeleteAsync($"{AccessRoutes.Grants}/{grant.Id}")).StatusCode);
        Assert.False((await SnapshotAsync(Admin)).HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(rider)));

        // Only the coach role, and only for themselves.
        await AssertProblemAsync(await Admin.PostAsJsonAsync(AccessRoutes.Grants,
                new CreateAccessGrantRequest(bob, AccessRoles.Coach, AccessObjectTypes.Rider, rider)),
            HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        // A platform-admin grant (not only the break-glass realm role) counts too.
        await GrantAsync(alice, AccessRoles.PlatformAdmin, AccessObjectTypes.Platform, null);
        Assert.Equal(HttpStatusCode.Created, (await factory.ClientFor(alice).PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(alice, AccessRoles.Coach, AccessObjectTypes.Rider, rider))).StatusCode);
    }

    [PostgresFact]
    public async Task Role_on_the_wrong_object_type_is_rejected()
    {
        var unknown = await Admin.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(alice, "wizard", AccessObjectTypes.Platform, null));
        await AssertProblemAsync(unknown, HttpStatusCode.BadRequest, AccessProblemCodes.UnknownRole);

        var mismatch = await Admin.PostAsJsonAsync(AccessRoutes.Grants,
            new CreateAccessGrantRequest(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Platform, null));
        await AssertProblemAsync(mismatch, HttpStatusCode.BadRequest, AccessProblemCodes.ScopeMismatch);
    }

    [PostgresFact]
    public async Task Facility_admin_invites_a_display_admin_who_accepts_once()
    {
        await GrantAsync(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility);
        var aliceClient = factory.ClientFor(alice);

        var created = await aliceClient.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var invite = (await created.Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;
        Assert.False(string.IsNullOrWhiteSpace(invite.Token));

        var bobClient = factory.ClientFor(bob);
        var preview = await (await bobClient.PostAsJsonAsync(AccessRoutes.InvitePreview, new AccessInviteTokenRequest(invite.Token)))
            .Content.ReadFromJsonAsync<AccessInvitePreviewDTO>();
        Assert.Equal((AccessRoles.FacilityDisplayAdmin, AccessInviteStatuses.Open), (preview!.Role, preview.Status));

        var accepted = await bobClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(invite.Token));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.True((await SnapshotAsync(bobClient)).Has(AccessPermissions.DisplaysManage, AccessScope.Facility(Facility)));

        var reused = await factory.ClientFor(rider).PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(invite.Token));
        await AssertProblemAsync(reused, HttpStatusCode.Conflict, AccessProblemCodes.InviteUnavailable);

        var grants = await aliceClient.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Facility}&objectId={Facility}");
        Assert.Contains(grants!, g => g.UserId == bob && g.Role == AccessRoles.FacilityDisplayAdmin);
    }

    [PostgresFact]
    public async Task Facility_admin_cannot_invite_on_another_facility_or_list_it()
    {
        await GrantAsync(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility);
        var aliceClient = factory.ClientFor(alice);

        var invite = await aliceClient.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, OtherFacility));
        await AssertProblemAsync(invite, HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);

        var list = await aliceClient.GetAsync($"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Facility}&objectId={OtherFacility}");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);

        var platform = await aliceClient.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.PlatformAdmin, AccessObjectTypes.Platform, null));
        Assert.Equal(HttpStatusCode.Forbidden, platform.StatusCode);
    }

    [PostgresFact]
    public async Task Expired_and_revoked_invites_cannot_be_accepted()
    {
        var expired = (await (await Admin.PostAsJsonAsync(AccessRoutes.Invites,
                new CreateAccessInviteRequest(AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility)))
            .Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;
        var revoked = (await (await Admin.PostAsJsonAsync(AccessRoutes.Invites,
                new CreateAccessInviteRequest(AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility)))
            .Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;
        Assert.Equal(HttpStatusCode.OK, (await Admin.DeleteAsync($"{AccessRoutes.Invites}/{revoked.Invite.Id}")).StatusCode);

        factory.Clock.Now += AccessService.InviteLifetime + TimeSpan.FromMinutes(1);
        var bobClient = factory.ClientFor(bob);

        await AssertProblemAsync(await bobClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(expired.Token)),
            HttpStatusCode.Conflict, AccessProblemCodes.InviteUnavailable);
        await AssertProblemAsync(await bobClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(revoked.Token)),
            HttpStatusCode.Conflict, AccessProblemCodes.InviteUnavailable);
        var preview = await (await bobClient.PostAsJsonAsync(AccessRoutes.InvitePreview, new AccessInviteTokenRequest(revoked.Token)))
            .Content.ReadFromJsonAsync<AccessInvitePreviewDTO>();
        Assert.Equal(AccessInviteStatuses.Revoked, preview!.Status);
        await AssertProblemAsync(await bobClient.PostAsJsonAsync(AccessRoutes.InvitePreview, new AccessInviteTokenRequest("not-a-token")),
            HttpStatusCode.NotFound, AccessProblemCodes.InviteNotFound);
    }

    [PostgresFact]
    public async Task Last_facility_admin_cannot_be_removed_except_by_a_platform_admin()
    {
        var aliceGrant = await GrantAsync(alice, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility);
        var aliceClient = factory.ClientFor(alice);

        await AssertProblemAsync(await aliceClient.DeleteAsync($"{AccessRoutes.Grants}/{aliceGrant.Id}"),
            HttpStatusCode.Conflict, AccessProblemCodes.LastFacilityAdmin);

        var bobGrant = await GrantAsync(bob, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility);
        Assert.Equal(HttpStatusCode.OK, (await aliceClient.DeleteAsync($"{AccessRoutes.Grants}/{bobGrant.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin.DeleteAsync($"{AccessRoutes.Grants}/{aliceGrant.Id}")).StatusCode);
    }

    [PostgresFact]
    public async Task Only_the_rider_invites_a_coach_and_the_coach_may_leave()
    {
        var riderClient = factory.ClientFor(rider);
        var forbidden = await Admin.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, rider));
        await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        var otherRider = await factory.ClientFor(alice).PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, rider));
        Assert.Equal(HttpStatusCode.Forbidden, otherRider.StatusCode);

        var created = (await (await riderClient.PostAsJsonAsync(AccessRoutes.Invites,
                new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, rider)))
            .Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;

        await AssertProblemAsync(await riderClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(created.Token)),
            HttpStatusCode.BadRequest, AccessProblemCodes.ScopeMismatch);

        var coachClient = factory.ClientFor(bob);
        var grant = (await (await coachClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(created.Token)))
            .Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        Assert.True((await SnapshotAsync(coachClient)).Has(AccessPermissions.RiderView, AccessScope.Rider(rider)));

        var mine = await coachClient.GetFromJsonAsync<List<AccessGrantDTO>>($"{AccessRoutes.Grants}?mine=true");
        Assert.Single(mine!);
        Assert.Equal(HttpStatusCode.OK, (await coachClient.DeleteAsync($"{AccessRoutes.Grants}/{grant.Id}")).StatusCode);
        Assert.Empty((await SnapshotAsync(coachClient)).Permissions);
    }

    [PostgresFact]
    public async Task Coach_flow_records_the_coach_name_and_lists_both_ways()
    {
        var riderClient = factory.ClientFor(rider, new Dictionary<string, string> { ["name"] = "Rita Rider" });
        var created = await riderClient.PostAsJsonAsync(AccessRoutes.Invites,
            new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, rider));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var invite = (await created.Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;

        // The coach's token has a name; it is recorded on the grant.
        var coachClient = factory.ClientFor(bob, new Dictionary<string, string> { ["name"] = "  Coach Bob  ", ["preferred_username"] = "bob" });
        var accepted = await coachClient.PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(invite.Token));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var grant = (await accepted.Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        Assert.Equal((bob, AccessRoles.Coach, AccessObjectTypes.Rider, rider, "Coach Bob"),
            (grant.UserId, grant.Role, grant.ObjectType, grant.ObjectId, grant.SubjectName));

        var snapshot = await SnapshotAsync(coachClient);
        Assert.True(snapshot.HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(rider)));
        Assert.Equal([rider], snapshot.CoachedRiders());

        // The rider lists the grants on themself and sees who coaches them.
        var onRider = await riderClient.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Rider}&objectId={rider}");
        var listed = Assert.Single(onRider!);
        Assert.Equal((grant.Id, bob, "Coach Bob"), (listed.Id, listed.UserId, listed.SubjectName));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await coachClient.GetAsync($"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Rider}&objectId={rider}")).StatusCode);

        // The coach lists their own grants, including the rider id.
        var mine = Assert.Single((await coachClient.GetFromJsonAsync<List<AccessGrantDTO>>($"{AccessRoutes.Grants}?mine=true"))!);
        Assert.Equal((grant.Id, AccessObjectTypes.Rider, (Guid?)rider), (mine.Id, mine.ObjectType, mine.ObjectId));

        // A second coach whose token only has preferred_username.
        var second = (await (await riderClient.PostAsJsonAsync(AccessRoutes.Invites,
                new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, rider)))
            .Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;
        var aliceGrant = (await (await factory.ClientFor(alice, new Dictionary<string, string> { ["preferred_username"] = "alice" })
                .PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(second.Token)))
            .Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        Assert.Equal("alice", aliceGrant.SubjectName);

        // The coach leaves; the rider no longer sees them and the coach loses the view.
        Assert.Equal(HttpStatusCode.OK, (await coachClient.DeleteAsync($"{AccessRoutes.Grants}/{grant.Id}")).StatusCode);
        Assert.False((await SnapshotAsync(coachClient)).HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(rider)));
        Assert.Empty((await coachClient.GetFromJsonAsync<List<AccessGrantDTO>>($"{AccessRoutes.Grants}?mine=true"))!);
        var after = await riderClient.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Rider}&objectId={rider}");
        Assert.Equal([alice], after!.Select(g => g.UserId));
        var history = await riderClient.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Rider}&objectId={rider}&includeRevoked=true");
        Assert.Equal("Coach Bob", Assert.Single(history!, g => g.Id == grant.Id).SubjectName);

        // The rider revokes the other coach.
        Assert.Equal(HttpStatusCode.OK, (await riderClient.DeleteAsync($"{AccessRoutes.Grants}/{aliceGrant.Id}")).StatusCode);
        Assert.Empty((await riderClient.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Rider}&objectId={rider}"))!);
    }

    [PostgresFact]
    public async Task Invite_acceptance_without_a_name_claim_records_no_name_and_long_names_are_cut()
    {
        var created = (await (await Admin.PostAsJsonAsync(AccessRoutes.Invites,
                new CreateAccessInviteRequest(AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility)))
            .Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;
        var unnamed = (await (await factory.ClientFor(bob).PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(created.Token)))
            .Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        Assert.Null(unnamed.SubjectName);

        var another = (await (await Admin.PostAsJsonAsync(AccessRoutes.Invites,
                new CreateAccessInviteRequest(AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility)))
            .Content.ReadFromJsonAsync<AccessInviteCreatedDTO>())!;
        var longName = new string('n', AccessGrantLimits.SubjectNameMaxLength + 50);
        var named = (await (await factory.ClientFor(alice, new Dictionary<string, string> { ["name"] = longName })
                .PostAsJsonAsync(AccessRoutes.InviteAccept, new AccessInviteTokenRequest(another.Token)))
            .Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        Assert.Equal(longName[..AccessGrantLimits.SubjectNameMaxLength], named.SubjectName);
    }

    [PostgresFact]
    public async Task Direct_grant_records_the_requested_subject_name()
    {
        var response = await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(alice,
            AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Facility, SubjectName: " Alice Admin "));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Alice Admin", (await response.Content.ReadFromJsonAsync<AccessGrantDTO>())!.SubjectName);
        var listed = await Admin.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Facility}&objectId={Facility}");
        Assert.Equal("Alice Admin", Assert.Single(listed!).SubjectName);

        Assert.Null((await GrantAsync(bob, AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility)).SubjectName);

        var tooLong = await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(rider,
            AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, Facility,
            SubjectName: new string('x', AccessGrantLimits.SubjectNameMaxLength + 1)));
        await AssertProblemAsync(tooLong, HttpStatusCode.BadRequest, AccessProblemCodes.ScopeMismatch);
    }

    [PostgresFact]
    public async Task Grant_expiry_ends_the_permission()
    {
        var response = await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(alice,
            AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility, factory.Clock.Now.AddDays(1)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var aliceClient = factory.ClientFor(alice);
        Assert.NotEmpty((await SnapshotAsync(aliceClient)).Permissions);

        factory.Clock.Now = factory.Clock.Now.AddDays(2);
        Assert.Empty((await SnapshotAsync(aliceClient)).Permissions);
    }

    [PostgresFact]
    public async Task Grant_response_carries_the_stored_microsecond_instants()
    {
        // PostgreSQL keeps microseconds; the created grant must read back exactly as the API returned it.
        factory.Clock.Now = factory.Clock.Now.AddTicks(7);
        var response = await Admin.PostAsJsonAsync(AccessRoutes.Grants, new CreateAccessGrantRequest(alice,
            AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility, Facility, factory.Clock.Now.AddDays(1).AddTicks(1)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<AccessGrantDTO>())!;
        var listed = await Admin.GetFromJsonAsync<List<AccessGrantDTO>>(
            $"{AccessRoutes.Grants}?objectType={AccessObjectTypes.Facility}&objectId={Facility}");
        Assert.Equal(created, Assert.Single(listed!));
    }
}
