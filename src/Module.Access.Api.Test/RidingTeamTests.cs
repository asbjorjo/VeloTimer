using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.TestSupport;

namespace VeloTime.Module.Access.Api.Test;

/// <summary>Riding teams (api/access-contract.md "Riding teams"): who gets in, who sees what, and when sharing ends.</summary>
[Collection(nameof(AccessApiCollection))]
public sealed class RidingTeamTests(PostgresFixture database) : IAsyncLifetime
{
    private readonly Guid anna = Guid.NewGuid(), ben = Guid.NewGuid(), cleo = Guid.NewGuid();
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

    private HttpClient As(Guid user, string? name = null) =>
        factory.ClientFor(user, name is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["name"] = name });

    private static string Url(Guid id) => $"{AccessRoutes.Teams}/{id}";
    private static string Url(Guid id, Guid person) => $"{Url(id)}/people/{person}";

    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
    }

    private async Task<RidingTeamDTO> Create(Guid user, bool rides = true, string name = "Sola pursuit") =>
        await Read<RidingTeamDTO>(await As(user, "Anna A").PostAsJsonAsync(AccessRoutes.Teams, new CreateRidingTeamRequest(name, rides)), HttpStatusCode.Created);

    private Task<HttpResponseMessage> Accept(Guid user, string? link, string? name = null) =>
        As(user, name).PostAsJsonAsync(AccessRoutes.TeamInviteAccept, new AccessInviteTokenRequest(link!));

    private async Task<RidingTeamInviteDTO> Preview(Guid user, string? link) =>
        await Read<RidingTeamInviteDTO>(await As(user).PostAsJsonAsync(AccessRoutes.TeamInvitePreview, new AccessInviteTokenRequest(link!)));

    [PostgresFact]
    public async Task A_rider_creates_a_team_and_others_join_with_its_links()
    {
        var team = await Create(anna, name: "  Sola pursuit ");
        Assert.Equal(("Sola pursuit", RidingTeamRoles.Rider, true), (team.Name, team.Role, team.Manages));
        Assert.Equal(new RidingTeamInviteDTO(team.Id, "Sola pursuit", RidingTeamRoles.Rider, 1, null, false), await Preview(ben, team.RiderLink));

        factory.Clock.Now += TimeSpan.FromDays(1);
        var joined = await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink, "Ben B"));
        // Members don't get the links.
        Assert.Equal((RidingTeamRoles.Rider, false, null, null), (joined.Role, joined.Manages, joined.RiderLink, joined.CoachLink));
        Assert.Equal(factory.Clock.Now, joined.People.Single(p => p.UserId == ben).JoinedAt);
        // The same link works for the next person, and the coach link gives the other role.
        var coached = await Read<RidingTeamDTO>(await Accept(cleo, team.CoachLink));
        Assert.Equal(RidingTeamRoles.Coach, coached.Role);
        Assert.Equal(["Anna A", "Ben B", null], coached.People.Select(p => p.Name));
        Assert.Equal(RidingTeamRoles.Rider, (await Preview(ben, team.RiderLink)).CurrentRole);
        Assert.Equal(team.Id, Assert.Single((await As(ben).GetFromJsonAsync<List<RidingTeamDTO>>(AccessRoutes.Teams))!).Id);
        // Joining again changes nothing.
        var again = await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        Assert.Equal(joined.People.Single(p => p.IsMe), again.People.Single(p => p.IsMe));
        Assert.Equal(3, again.People.Count);
    }

    [PostgresFact]
    public async Task Only_people_in_the_team_see_it_and_only_managers_change_it()
    {
        var team = await Create(anna);
        await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));

        // Platform admins don't get in either.
        foreach (var outsider in new[] { As(cleo), factory.ClientFor(cleo, AccessRealmRoles.PlatformAdministrator) })
        {
            Assert.Empty((await outsider.GetFromJsonAsync<List<RidingTeamDTO>>(AccessRoutes.Teams))!);
            await AssertProblem(await outsider.GetAsync(Url(team.Id)), HttpStatusCode.NotFound, AccessProblemCodes.TeamNotFound);
            await AssertProblem(await outsider.DeleteAsync(Url(team.Id)), HttpStatusCode.NotFound, AccessProblemCodes.TeamNotFound);
            await AssertProblem(await outsider.DeleteAsync(Url(team.Id, ben)), HttpStatusCode.NotFound, AccessProblemCodes.TeamNotFound);
        }

        var member = As(ben);
        foreach (var response in new[]
        {
            await member.PutAsJsonAsync(Url(team.Id), new RenameRidingTeamRequest("Mine")), await member.DeleteAsync(Url(team.Id)),
            await member.PostAsync($"{Url(team.Id)}/links/rider", null), await member.DeleteAsync(Url(team.Id, anna)),
            await member.PutAsJsonAsync(Url(team.Id, ben), new SetRidingTeamManagerRequest(true))
        })
            await AssertProblem(response, HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);

        Assert.Equal("Mine", (await Read<RidingTeamDTO>(await As(anna).PutAsJsonAsync(Url(team.Id), new RenameRidingTeamRequest("Mine")))).Name);
        await AssertProblem(await As(anna).PutAsJsonAsync(Url(team.Id), new RenameRidingTeamRequest(" ")), HttpStatusCode.BadRequest, AccessProblemCodes.TeamName);
        await AssertProblem(await As(anna).PostAsync($"{Url(team.Id)}/links/boss", null), HttpStatusCode.BadRequest, AccessProblemCodes.UnknownRole);
    }

    [PostgresFact]
    public async Task A_replaced_link_stops_working_and_taking_someone_out_replaces_both()
    {
        var team = await Create(anna);
        var replaced = await Read<RidingTeamDTO>(await As(anna).PostAsync($"{Url(team.Id)}/links/rider", null));
        Assert.Equal(team.CoachLink, replaced.CoachLink);
        await AssertProblem(await Accept(ben, team.RiderLink), HttpStatusCode.NotFound, AccessProblemCodes.InviteNotFound);
        await Read<RidingTeamDTO>(await Accept(ben, replaced.RiderLink));

        Assert.Equal(HttpStatusCode.NoContent, (await As(anna).DeleteAsync(Url(team.Id, ben))).StatusCode);
        await AssertProblem(await As(ben).GetAsync(Url(team.Id)), HttpStatusCode.NotFound, AccessProblemCodes.TeamNotFound);
        await AssertProblem(await Accept(ben, replaced.RiderLink), HttpStatusCode.NotFound, AccessProblemCodes.InviteNotFound);
        await AssertProblem(await Accept(ben, replaced.CoachLink), HttpStatusCode.NotFound, AccessProblemCodes.InviteNotFound);
    }

    [PostgresFact]
    public async Task Coming_back_or_changing_role_starts_sharing_anew()
    {
        var team = await Create(anna);
        await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        Assert.Equal(HttpStatusCode.NoContent, (await As(ben).DeleteAsync(Url(team.Id, ben))).StatusCode);
        factory.Clock.Now += TimeSpan.FromDays(5);
        var back = await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        Assert.Equal(factory.Clock.Now, back.People.Single(p => p.UserId == ben).JoinedAt);

        // The manager stops riding but still manages.
        factory.Clock.Now += TimeSpan.FromDays(1);
        var coach = await Read<RidingTeamDTO>(await Accept(anna, team.CoachLink));
        Assert.Equal((RidingTeamRoles.Coach, true), (coach.Role, coach.Manages));
        Assert.Equal(2, coach.People.Count);
        factory.Clock.Now += TimeSpan.FromDays(1);
        var rider = await Read<RidingTeamDTO>(await Accept(anna, team.RiderLink));
        Assert.Equal(factory.Clock.Now, rider.People.Single(p => p.UserId == anna).JoinedAt);
    }

    [PostgresFact]
    public async Task Coming_back_the_same_day_does_not_share_what_was_stopped()
    {
        var team = await Create(anna);
        Assert.Null(Assert.Single(team.People).SharesAfter);
        await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        factory.Clock.Now += TimeSpan.FromMinutes(10);
        var stopped = factory.Clock.Now;
        // A rider who becomes a coach, leaves and comes back as a rider last shared as a rider.
        await Read<RidingTeamDTO>(await Accept(ben, team.CoachLink));
        factory.Clock.Now += TimeSpan.FromMinutes(10);
        Assert.Equal(HttpStatusCode.NoContent, (await As(ben).DeleteAsync(Url(team.Id, ben))).StatusCode);
        factory.Clock.Now += TimeSpan.FromMinutes(10);
        var back = await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        Assert.Equal((factory.Clock.Now, stopped), (back.People.Single(p => p.IsMe).JoinedAt, back.People.Single(p => p.IsMe).SharesAfter));
        // Someone who has only coached the team never shared, so nothing was stopped.
        await Read<RidingTeamDTO>(await Accept(cleo, team.CoachLink));
        Assert.Null((await Read<RidingTeamDTO>(await Accept(cleo, team.RiderLink))).People.Single(p => p.IsMe).SharesAfter);
    }

    [PostgresFact]
    public async Task A_team_keeps_a_manager_until_the_last_person_leaves()
    {
        var team = await Create(anna, rides: false);
        Assert.Equal(RidingTeamRoles.Coach, team.Role);
        await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        await AssertProblem(await As(anna).DeleteAsync(Url(team.Id, anna)), HttpStatusCode.Conflict, AccessProblemCodes.LastTeamManager);
        await AssertProblem(await As(anna).PutAsJsonAsync(Url(team.Id, anna), new SetRidingTeamManagerRequest(false)), HttpStatusCode.Conflict, AccessProblemCodes.LastTeamManager);
        await AssertProblem(await As(anna).PutAsJsonAsync(Url(team.Id, cleo), new SetRidingTeamManagerRequest(true)), HttpStatusCode.NotFound, AccessProblemCodes.TeamNotFound);

        await Read<RidingTeamDTO>(await As(anna).PutAsJsonAsync(Url(team.Id, ben), new SetRidingTeamManagerRequest(true)));
        Assert.Equal(HttpStatusCode.NoContent, (await As(anna).DeleteAsync(Url(team.Id, anna))).StatusCode);
        var left = await Read<RidingTeamDTO>(await As(ben).GetAsync(Url(team.Id)));
        Assert.NotNull(left.RiderLink);
        // The last one out ends the team, and its links with it.
        Assert.Equal(HttpStatusCode.NoContent, (await As(ben).DeleteAsync(Url(team.Id, ben))).StatusCode);
        await AssertProblem(await Accept(anna, left.RiderLink), HttpStatusCode.NotFound, AccessProblemCodes.InviteNotFound);
    }

    [PostgresFact]
    public async Task Deleting_a_team_ends_everyones_stay()
    {
        var team = await Create(anna);
        await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        Assert.Equal(HttpStatusCode.NoContent, (await As(anna).DeleteAsync(Url(team.Id))).StatusCode);
        Assert.Empty((await As(ben).GetFromJsonAsync<List<RidingTeamDTO>>(AccessRoutes.Teams))!);
        await using var db = database.CreateContext();
        Assert.All(await db.RidingTeamPeople.ToListAsync(), p => Assert.Equal((factory.Clock.Now.UtcDateTime, anna), (p.LeftAt, p.EndedBy)));
    }

    [PostgresFact]
    public async Task Twelve_riders_at_most_also_when_they_join_at_once()
    {
        var team = await Create(anna);
        var answers = await Task.WhenAll(Enumerable.Range(0, 14).Select(_ => Accept(Guid.NewGuid(), team.RiderLink)));
        Assert.Equal(RidingTeamLimits.Riders - 1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        foreach (var refused in answers.Where(a => a.StatusCode != HttpStatusCode.OK))
            await AssertProblem(refused, HttpStatusCode.Conflict, AccessProblemCodes.TeamFull);
        Assert.True((await Preview(ben, team.RiderLink)).Full);
        // There is still room for a coach.
        Assert.False((await Preview(ben, team.CoachLink)).Full);
    }

    [PostgresFact]
    public async Task One_person_can_be_in_twenty_teams()
    {
        for (var i = 0; i < RidingTeamLimits.TeamsPerPerson; i++) await Create(anna, name: $"Team {i}");
        await AssertProblem(await As(anna).PostAsJsonAsync(AccessRoutes.Teams, new CreateRidingTeamRequest("One more", true)), HttpStatusCode.Conflict, AccessProblemCodes.TeamLimit);
        await AssertProblem(await Accept(anna, (await Create(ben)).RiderLink), HttpStatusCode.Conflict, AccessProblemCodes.TeamLimit);
    }

    [PostgresFact]
    public async Task The_limit_holds_when_one_person_creates_and_joins_teams_at_once()
    {
        for (var i = 1; i < RidingTeamLimits.TeamsPerPerson; i++) await Create(anna, name: $"Team {i}");
        var links = new List<string>();
        for (var i = 0; i < 3; i++) links.Add((await Create(ben, name: $"Other {i}")).RiderLink!);
        var responses = await Task.WhenAll(links.Select(link => Accept(anna, link)).Concat(Enumerable.Range(0, 3)
            .Select(i => As(anna).PostAsJsonAsync(AccessRoutes.Teams, new CreateRidingTeamRequest($"New {i}", true)))));
        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.Equal(RidingTeamLimits.TeamsPerPerson, (await As(anna).GetFromJsonAsync<List<RidingTeamDTO>>(AccessRoutes.Teams))!.Count);
    }

    [PostgresFact]
    public async Task Unknown_links_are_not_found()
    {
        foreach (var link in new[] { "", "nothing", new string('x', 65) })
            await AssertProblem(await Accept(anna, link), HttpStatusCode.NotFound, AccessProblemCodes.InviteNotFound);
    }

    [PostgresFact]
    public async Task A_rider_alone_decides_whether_the_team_sees_their_power()
    {
        var team = await Create(anna);
        var joined = await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink));
        await Read<RidingTeamDTO>(await Accept(cleo, team.CoachLink));
        Assert.All(joined.People, p => Assert.False(p.SharesPower));

        Assert.True((await Share(ben, true)).People.Single(p => p.IsMe).SharesPower);
        // Asking again changes nothing, and it is Ben's only.
        await Share(ben, true);
        var seen = await Read<RidingTeamDTO>(await As(anna).GetAsync(Url(team.Id)));
        Assert.Equal([ben], seen.People.Where(p => p.SharesPower).Select(p => p.UserId));
        Assert.False((await Share(ben, false)).People.Single(p => p.IsMe).SharesPower);

        await AssertProblem(await Put(cleo, true), HttpStatusCode.Forbidden, AccessProblemCodes.Forbidden);
        await AssertProblem(await Put(Guid.NewGuid(), true), HttpStatusCode.NotFound, AccessProblemCodes.TeamNotFound);

        // Coming back starts without it.
        await Share(ben, true);
        Assert.Equal(HttpStatusCode.NoContent, (await As(ben).DeleteAsync(Url(team.Id, ben))).StatusCode);
        Assert.False((await Read<RidingTeamDTO>(await Accept(ben, team.RiderLink))).People.Single(p => p.IsMe).SharesPower);

        async Task<RidingTeamDTO> Share(Guid user, bool shares) => await Read<RidingTeamDTO>(await Put(user, shares));
        Task<HttpResponseMessage> Put(Guid user, bool shares) => As(user).PutAsJsonAsync($"{Url(team.Id)}/power", new ShareRidingTeamPowerRequest(shares));
    }
}
