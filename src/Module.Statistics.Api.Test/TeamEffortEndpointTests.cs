using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>What a riding team sees of its riders (api/team-efforts-contract.md), and what it does not.</summary>
public sealed class TeamEffortEndpointTests : IAsyncLifetime
{
    /// <summary>19:30 in Oslo.</summary>
    private static readonly DateTime Start = new(2026, 12, 20, 18, 30, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset LongAgo = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const double Lap = 16, Gap = 0.15;
    private readonly Guid anna = Guid.NewGuid(), ben = Guid.NewGuid(), cleo = Guid.NewGuid(), dina = Guid.NewGuid(), coach = Guid.NewGuid();
    private readonly Guid team = Guid.NewGuid(), facility = Guid.NewGuid();
    private readonly Guid[] loops = [Guid.NewGuid(), Guid.NewGuid()], points = [Guid.NewGuid(), Guid.NewGuid()];
    private readonly Teams teams = new();
    private readonly StatisticsApiFactory factory;

    public TeamEffortEndpointTests() => factory = new StatisticsApiFactory
    {
        ConfigureAdditionalServices = services => services.AddSingleton<IRidingTeamReader>(teams)
    };

    public Task InitializeAsync()
    {
        teams.People = [Person(anna), Person(ben), Person(cleo), Person(dina), Person(coach) with { Role = RidingTeamRoles.Coach }];
        return factory.InitializeDatabaseAsync();
    }

    public async Task DisposeAsync() => await factory.DisposeAsync();

    /// <summary>Stands in for Access: the team for the people in it.</summary>
    private sealed class Teams : IRidingTeamReader
    {
        public List<RidingTeamPersonDTO> People { get; set; } = [];
        public Guid? Caller { get; set; }
        public Exception? Failure { get; set; }
        public Task<RidingTeamDTO?> GetAsync(Guid teamId, CancellationToken cancellationToken) => Failure is { } failure
            ? throw failure : Task.FromResult<RidingTeamDTO?>(new(teamId, "Team", LongAgo, RidingTeamRoles.Rider, false,
                [.. People.Select(p => p with { IsMe = p.UserId == Caller })], null, null));
    }

    private static RidingTeamPersonDTO Person(Guid id) => new(id, "Name", RidingTeamRoles.Rider, false, LongAgo, null, false);

    [Fact]
    public async Task The_team_sees_the_effort_with_its_turns_and_its_time()
    {
        await RideAsync([anna, ben, cleo, dina]);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(List());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var listed = Assert.Single((await response.Content.ReadFromJsonAsync<TeamEffortsDTO>())!.Efforts);
        Assert.Equal((Start, 4000, 3, facility, 5000), (listed.Start.UtcDateTime, listed.DistanceMetres, listed.TimedRider, listed.FacilityId, listed.StretchMetres));
        Assert.Equal(16 * Lap + 2 * Gap, listed.Seconds, 3);
        Assert.Equal(new[] { anna, ben, cleo, dina }.Order(), listed.Riders.Order());

        var effort = await DetailAsync(client, listed.Start);
        Assert.Equal((listed.Seconds, 250, true, false, false, false), (effort.Seconds, effort.LapMetres, effort.HalfLaps, effort.Standing, effort.OthersInLine, effort.Derny));
        // Anna leads four laps, then swings up and joins at the back.
        Assert.Equal([(anna, 0, 1000), (ben, 1000, 3000)], effort.Turns.Select(t => (t.Rider, t.StartMetres, t.DistanceMetres)));
        Assert.Equal([ben, cleo, dina, anna], effort.Passes[^1].Places.Select(p => p.Rider));
        Assert.Equal([4000, 3000, 2000, 1000, 5000], effort.Choices.Select(c => c.DistanceMetres));
        Assert.Null(effort.Earlier);
        Assert.Equal(Start.AddSeconds(Lap), effort.Later!.Value.UtcDateTime);

        var whole = (await client.GetFromJsonAsync<TeamEffortDTO>(Detail(listed.Start, null)))!;
        Assert.Equal((5000, null, null), (whole.DistanceMetres, whole.Earlier, whole.Later));
        Assert.Equal(Start.AddSeconds(Lap), (await DetailAsync(client, effort.Later.Value)).Start.UtcDateTime);
    }

    [Fact]
    public async Task Only_people_in_the_team_get_in_and_an_outage_of_access_is_not_a_missing_team()
    {
        await RideAsync([anna, ben]);
        using var client = factory.CreateClient();
        teams.Failure = new HttpRequestException("down");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(List())).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(Detail(Start, 4000))).StatusCode);

        await using var outside = new StatisticsApiFactory { ConfigureAdditionalServices = s => s.AddSingleton<IRidingTeamReader>(new NoTeam()) };
        await outside.InitializeDatabaseAsync();
        using var stranger = outside.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(List())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(Detail(Start, 4000))).StatusCode);
        stranger.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(List())).StatusCode);
    }

    [Fact]
    public async Task Anyone_in_the_team_sets_a_target_and_nobody_else_sees_it()
    {
        using var client = factory.CreateClient();
        Assert.Empty((await client.GetFromJsonAsync<List<TeamTargetDTO>>(Targets()))!);

        Assert.Equal(new(4000, 262, null), await SavedAsync(4000, new(262, null)));
        await SavedAsync(2000, new(130, null));
        // The second one replaces the first.
        Assert.Equal(new(4000, 260, 22.5), await SavedAsync(4000, new(260, 22.5)));
        var response = await client.GetAsync(Targets());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal([new(4000, 260, 22.5), new(2000, 130, null)], await response.Content.ReadFromJsonAsync<List<TeamTargetDTO>>());
        // Another team has its own.
        Assert.Empty((await client.GetFromJsonAsync<List<TeamTargetDTO>>(Targets(id: Guid.NewGuid())))!);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Targets(4000))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Targets(4000))).StatusCode);
        Assert.Equal([new(2000, 130, null)], await client.GetFromJsonAsync<List<TeamTargetDTO>>(Targets()));

        async Task<TeamTargetDTO?> SavedAsync(int metres, SaveTeamTargetRequest target) =>
            await (await client.PutAsJsonAsync(Targets(metres), target)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TeamTargetDTO>();
    }

    [Theory]
    [InlineData(3900, 260, null)]
    [InlineData(4000, 100, null)]
    [InlineData(4000, 900, null)]
    [InlineData(4000, -260, null)]
    [InlineData(4000, 260, 4.0)]
    [InlineData(4000, 260, 131.0)]
    public async Task A_target_nobody_could_ride_is_refused(int metres, double seconds, double? opening)
    {
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Targets(metres), new SaveTeamTargetRequest(seconds, opening))).StatusCode);
    }

    [Fact]
    public async Task Targets_are_closed_to_others_and_an_outage_of_access_is_not_a_missing_team()
    {
        using var client = factory.CreateClient();
        teams.Failure = new HttpRequestException("down");
        await All(client, HttpStatusCode.ServiceUnavailable);

        await using var outside = new StatisticsApiFactory { ConfigureAdditionalServices = s => s.AddSingleton<IRidingTeamReader>(new NoTeam()) };
        await outside.InitializeDatabaseAsync();
        using var stranger = outside.CreateClient();
        await All(stranger, HttpStatusCode.NotFound);
        stranger.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        await All(stranger, HttpStatusCode.Unauthorized);

        async Task All(HttpClient http, HttpStatusCode expected)
        {
            Assert.Equal(expected, (await http.GetAsync(Targets())).StatusCode);
            Assert.Equal(expected, (await http.PutAsJsonAsync(Targets(4000), new SaveTeamTargetRequest(260, null))).StatusCode);
            Assert.Equal(expected, (await http.DeleteAsync(Targets(4000))).StatusCode);
        }
    }

    [Fact]
    public async Task A_name_and_a_note_belong_to_the_whole_ride_and_to_those_who_rode_it()
    {
        await RideAsync([anna, ben]);
        // The other half of the team, on the track at the same time.
        await RideAsync([cleo, dina], Start.AddSeconds(4));
        using var client = Client(anna);
        var response = await client.PutAsJsonAsync(Note(Utc(Start), 4000), new TeamEffortNoteDTO(" Before the race ", "Headwind\non the back straight"));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(new("Before the race", "Headwind\non the back straight"), await response.Content.ReadFromJsonAsync<TeamEffortNoteDTO>());

        var efforts = await EffortsAsync(client);
        Assert.Equal([("Before the race", true), (null, false)], efforts.OrderBy(e => e.Start).Select(e => (e.Name, e.Riders.Contains(anna))));
        // Every distance in the stretch has it.
        foreach (var metres in new int?[] { 4000, 1000, null })
            Assert.Equal(("Before the race", "Headwind\non the back straight"), await DetailAsync(client, Utc(Start), metres) is var e ? (e.Name, e.Note) : default);

        await PutAsync(Utc(Start.AddSeconds(Lap)), 2000, new("Second try", null));
        Assert.Equal(("Second try", null), await DetailAsync(client, Utc(Start)) is var changed ? (changed.Name, changed.Note) : default);
        await PutAsync(Utc(Start), null, new("", " "));
        Assert.All(await EffortsAsync(client), e => Assert.Null(e.Name));
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<TeamEffortNote>());

        async Task PutAsync(DateTimeOffset start, int? metres, TeamEffortNoteDTO note) =>
            (await client.PutAsJsonAsync(Note(start, metres), note)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_rider_who_changes_group_does_not_take_the_note_along()
    {
        var erik = Guid.NewGuid();
        teams.People.Add(Person(erik));
        // Cleo rides behind Ben for half of it, and then behind Erik in the group four seconds back.
        await RideAsync([anna, ben, cleo, dina, erik], behind: (rider, pass) =>
            rider == anna ? 0 : rider == ben ? Gap : rider == dina ? 4 : rider == erik ? 4 + Gap : pass <= 20 ? 2 * Gap : 4 + 2 * Gap);
        using var client = Client(anna);
        var (first, second) = (Utc(Start), Utc(Start.AddSeconds(4)));
        Assert.All([await DetailAsync(client, first, null), await DetailAsync(client, second, null)], e => Assert.Contains(e.Riders, r => r.Rider == cleo));

        await SaveAsync(first, "Front group");
        Assert.Equal(("Front group", null), await NamesAsync());
        await SaveAsync(second, null);
        Assert.Equal(("Front group", null), await NamesAsync());
        await SaveAsync(second, "Back group");
        Assert.Equal(("Front group", "Back group"), await NamesAsync());
        await SaveAsync(first, null);
        Assert.Equal((null, "Back group"), await NamesAsync());

        async Task SaveAsync(DateTimeOffset start, string? name) =>
            (await client.PutAsJsonAsync(Note(start, null), new TeamEffortNoteDTO(name, null))).EnsureSuccessStatusCode();
        async Task<(string?, string?)> NamesAsync() => ((await DetailAsync(client, first, null)).Name, (await DetailAsync(client, second, null)).Name);
    }

    [Fact]
    public async Task A_note_is_refused_where_there_is_nothing_to_write_about_and_by_others()
    {
        await RideAsync([anna, ben]);
        using var client = Client(anna);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, Utc(Start.AddDays(-1)), new("Name", null)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, Utc(Start), new(new string('x', TeamEffortLimits.MaxNameLength + 1), null)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, Utc(Start), new(null, new string('x', TeamEffortLimits.MaxNoteLength + 1))));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, Utc(Start), new("Two\nlines", null)));
        factory.Visibility.Hide(facility);
        Assert.Equal(HttpStatusCode.PaymentRequired, await StatusAsync(client, Utc(Start), new("Name", null)));
        teams.Failure = new HttpRequestException("down");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusAsync(client, Utc(Start), new("Name", null)));

        await using var outside = new StatisticsApiFactory { ConfigureAdditionalServices = s => s.AddSingleton<IRidingTeamReader>(new NoTeam()) };
        await outside.InitializeDatabaseAsync();
        using var stranger = outside.CreateClient();
        stranger.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(stranger, Utc(Start), new("Name", null)));
        stranger.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(stranger, Utc(Start), new("Name", null)));

        async Task<HttpStatusCode> StatusAsync(HttpClient http, DateTimeOffset start, TeamEffortNoteDTO note) =>
            (await http.PutAsJsonAsync(Note(start, 4000), note)).StatusCode;
    }

    [Fact]
    public async Task The_list_can_be_asked_for_one_distance()
    {
        await RideAsync([anna, ben]);
        using var client = factory.CreateClient();
        Assert.Equal(3000, Assert.Single((await client.GetFromJsonAsync<TeamEffortsDTO>(List() + "&metres=3000"))!.Efforts).DistanceMetres);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(List() + "&metres=1234")).StatusCode);
    }

    [Fact]
    public async Task Power_is_shown_to_the_team_only_by_those_who_share_it_and_always_to_oneself()
    {
        // An uneven pace, which tells how far the device's clock is off.
        Guid[] first = [anna, ben, cleo], then = [ben, cleo, anna];
        double Offset(Guid rider, int pass) => Gap * Array.IndexOf(pass < 8 ? first : then, rider) + 1.5 * Math.Sin(pass * 1.3);
        await RideAsync(first, behind: Offset);
        // Anna leads for 56 s and is last from 63 s. Her device measures speed, and its clock is 20 s ahead; Ben's measures power only.
        await RecordAsync(anna, t => t <= 57 ? 450 : t <= 63 ? 700 : 300, ahead: 20, pass => pass * Lap / 2 + Offset(anna, pass));
        await RecordAsync(ben, _ => 350, ahead: 0, null);
        // An earlier upload without speed, which hers replaced.
        await RecordAsync(anna, _ => 100, ahead: 0, null, uploaded: 0);
        using var client = Client(anna);
        using var other = Client(cleo);

        teams.Caller = anna;
        var mine = Assert.Single((await DetailAsync(client, Utc(Start))).Power!);
        Assert.Equal((anna, 450, 300, true, false), (mine.Rider, mine.FrontWatts, mine.LineWatts, mine.ClockMatched, mine.Shared));
        Assert.Equal([new(3, 300)], mine.Places);
        Assert.InRange(mine.Watts, 320, 360);

        teams.Caller = cleo;
        var before = await DetailAsync(other, Utc(Start));
        Assert.Empty(before.Power!);
        Assert.All(before.Turns, t => Assert.Null(t.Watts));

        Set(anna, p => p with { SharesPower = true });
        Set(ben, p => p with { SharesPower = true });
        var shared = await DetailAsync(other, Utc(Start));
        Assert.Equal([(anna, true, true), (ben, false, true)], shared.Power!.OrderBy(p => p.Rider != anna).Select(p => (p.Rider, p.ClockMatched, p.Shared)));
        Assert.Equal([450, 350], shared.Turns.Select(t => t.Watts));

        // A coach keeps nothing that was shared as a rider.
        Set(anna, p => p with { Role = RidingTeamRoles.Coach });
        Assert.DoesNotContain((await DetailAsync(other, Utc(Start.AddSeconds(Gap)))).Power!, p => p.Rider == anna);
    }

    private async Task RecordAsync(Guid rider, Func<int, int> watts, int ahead, Func<int, double>? passes, int uploaded = 1)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        var (id, from) = (Guid.NewGuid(), Start.AddSeconds(ahead - 30));
        storage.Add(new DeviceRecording
        {
            Id = id, UserId = rider, TimeStart = from, TimeEnd = from.AddSeconds(420), UploadedAt = Start.AddDays(uploaded), ContentHash = $"{id:N}{id:N}",
            Data = DeviceRecordingData.From(id, Enumerable.Range(0, 421).Select(i => new DeviceRecord(from.AddSeconds(i), Metres(i - 30), null, null, watts(i - 30), null)).ToList())
        });
        await storage.SaveChangesAsync();

        // Even from loop to loop.
        double? Metres(int second)
        {
            if (passes is null) return null;
            var pass = Enumerable.Range(0, 40).LastOrDefault(i => passes(i) <= second);
            return 125 * (pass + Math.Clamp((second - passes(pass)) / (passes(pass + 1) - passes(pass)), 0, 1));
        }
    }

    [Fact]
    public async Task What_a_rider_wrote_goes_with_their_profile_and_their_id_from_what_others_wrote()
    {
        await RideAsync([anna, ben]);
        await RideAsync([anna, ben], Start.AddHours(1));
        await RideAsync([cleo, dina], Start.AddHours(2));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.AddRange(new[] { anna, cleo, dina }.Select(id => new StatsProfile { UserId = id, ProfileName = $"Rider {id}" }));
            await storage.SaveChangesAsync();
        }
        using var one = Client(anna);
        using var other = Client(ben);
        using var admin = Client(Guid.NewGuid());
        admin.DefaultRequestHeaders.Add("X-Test-Grant", "statistics.definitions.manage|platform|");
        (await one.PutAsJsonAsync(Note(Utc(Start), 4000), new TeamEffortNoteDTO("Anna's", null))).EnsureSuccessStatusCode();
        (await other.PutAsJsonAsync(Note(Utc(Start.AddHours(1)), 4000), new TeamEffortNoteDTO("Ben's", null))).EnsureSuccessStatusCode();

        (await other.PutAsJsonAsync(Note(Utc(Start.AddHours(2)), 4000), new TeamEffortNoteDTO("Of two who leave", null))).EnsureSuccessStatusCode();

        // The last one goes when nobody who rode it is left.
        foreach (var id in new[] { anna, cleo, dina })
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/statistics/profiles/{id}")).StatusCode);
        await using var after = factory.Services.CreateAsyncScope();
        var left = await after.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<TeamEffortNote>().SingleAsync();
        Assert.Equal("Ben's", left.Name);
        Assert.Equal([ben], left.Riders);
    }

    private HttpClient Client(Guid user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", user.ToString());
        return client;
    }

    private string Note(DateTimeOffset start, int? metres) => Detail(start, metres).Replace("/detail?", "/note?", StringComparison.Ordinal);
    private string Targets(int? metres = null, Guid? id = null) => $"/api/statistics/teams/{id ?? team}/targets{(metres is { } m ? $"/{m}" : "")}";

    private sealed class NoTeam : IRidingTeamReader
    {
        public Task<RidingTeamDTO?> GetAsync(Guid teamId, CancellationToken cancellationToken) => Task.FromResult<RidingTeamDTO?>(null);
    }

    [Fact]
    public async Task A_rider_counts_from_the_day_they_joined_at_the_track_and_never_from_before_they_stopped()
    {
        await RideAsync([anna, ben, cleo]);
        using var client = factory.CreateClient();

        // Joined later the same evening: the day counts, so the ride is in.
        Set(cleo, p => p with { JoinedAt = Utc(Start.AddHours(3)) });
        Assert.Equal(3, Assert.Single(await EffortsAsync(client)).Riders.Count);

        // 23:30 UTC is the next day in Oslo.
        Set(cleo, p => p with { JoinedAt = Utc(Start.Date.AddHours(23.5)) });
        var effort = Assert.Single(await EffortsAsync(client));
        Assert.Equal(new[] { anna, ben }.Order(), effort.Riders.Order());
        await AssertHiddenAsync(client, cleo);

        // Back in the team the same day after leaving it.
        Set(cleo, p => p with { JoinedAt = Utc(Start.AddHours(3)), SharesAfter = Utc(Start.AddHours(2)) });
        await AssertHiddenAsync(client, cleo);

        // A coach's own riding is never shared.
        Set(cleo, p => p with { SharesAfter = null, Role = RidingTeamRoles.Coach });
        await AssertHiddenAsync(client, cleo);

        // Someone who starts to share in the middle of it is in the line from there.
        Set(cleo, p => p with { Role = RidingTeamRoles.Rider, SharesAfter = Utc(Start.AddSeconds(8 * Lap)) });
        var detail = await DetailAsync(client, Utc(Start), null);
        Assert.All(detail.Passes.Where(p => p.DistanceMetres < 2000), p => Assert.Equal(TeamPlaceStates.Away, p.Places.Single(x => x.Rider == cleo).State));
        Assert.Contains(detail.Passes, p => p.Places.Any(x => x.Rider == cleo && x.State == TeamPlaceStates.InLine));
    }

    [Fact]
    public async Task Somebody_else_in_the_line_is_told_without_saying_who()
    {
        var stranger = Guid.NewGuid();
        var transponder = (await RideAsync([anna, stranger, ben, cleo]))[stranger];
        using var client = factory.CreateClient();
        var json = await client.GetStringAsync(Detail(Utc(Start), 4000));
        Assert.True((await DetailAsync(client, Utc(Start))).OthersInLine);
        Assert.DoesNotContain(stranger.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(transponder.ToString(), json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_rider_whose_session_starts_during_the_effort_counts_in_the_list_and_in_the_detail()
    {
        await RideAsync([anna, ben]);
        await RideAsync([cleo], start: Start.AddSeconds(8 * Lap + 2 * Gap));
        using var client = factory.CreateClient();
        var listed = Assert.Single(await EffortsAsync(client));
        var detail = await DetailAsync(client, listed.Start);
        Assert.Contains(cleo, detail.Riders.Select(r => r.Rider));
        Assert.Equal((listed.Seconds, listed.TimedRider, 3), (detail.Seconds, detail.TimedRider, detail.Riders.Count));
        Assert.False(detail.OthersInLine);
    }

    [Fact]
    public async Task What_a_rider_rode_apart_from_the_team_is_not_shown()
    {
        await RideAsync([anna, ben]);
        // Cleo rides half a lap away all the time, on the same evening.
        await RideAsync([cleo], start: Start.AddSeconds(Lap / 2));
        using var client = factory.CreateClient();
        await AssertHiddenAsync(client, cleo);
    }

    [Fact]
    public async Task A_transponder_that_changed_owner_counts_for_the_owners_part_only()
    {
        // Dina's transponder was somebody else's from the third kilometre on.
        await RideAsync([anna, ben, cleo, dina], ownedUntil: (dina, Start.AddSeconds(12 * Lap + 1)));
        using var client = factory.CreateClient();
        var whole = await DetailAsync(client, Utc(Start), null);
        Assert.All(whole.Passes.Where(p => p.DistanceMetres > 3000), p => Assert.Equal(TeamPlaceStates.Away, p.Places.Single(x => x.Rider == dina).State));
        Assert.Contains(whole.Passes, p => p.Places.Any(x => x.Rider == dina && x.State == TeamPlaceStates.InLine));
    }

    [Fact]
    public async Task A_facility_without_the_website_subscription_is_left_out()
    {
        await RideAsync([anna, ben]);
        factory.Visibility.Hide(facility);
        using var client = factory.CreateClient();
        Assert.Empty(await EffortsAsync(client));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await client.GetAsync(Detail(Utc(Start), 4000))).StatusCode);
    }

    [Fact]
    public async Task The_air_and_a_derny_come_with_the_effort_and_bad_questions_are_refused()
    {
        await RideAsync([anna, ben]);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.AddRange(new[] { 18, 19 }.Select(hour => new FacilityConditionsHour
            {
                FacilityId = facility, HourStart = Start.Date.AddHours(hour), Environment = "Indoor", AirDensity = 1.2, AirDensityEstimated = true, SyncedAtUtc = Start
            }));
            storage.Add(new DernyPresence { TransponderId = Guid.NewGuid(), FacilityId = facility, TimeStart = Start.AddMinutes(1), TimeEnd = Start.AddMinutes(2) });
            await storage.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        var effort = await DetailAsync(client, Utc(Start));
        Assert.Equal((1.2, true, true, 2), (Math.Round(effort.AirDensity!.Value, 6), effort.AirDensityEstimated, effort.Derny, effort.TimedRider));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Detail(Utc(Start), 1234))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(List(days: 40))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Detail(Utc(Start.AddDays(-1)), 4000))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Detail(DateTimeOffset.MinValue, 4000))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Detail(DateTimeOffset.MaxValue, 4000))).StatusCode);
    }

    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
    private string List(int days = 7) => $"/api/statistics/teams/{team}/efforts?from={Start.AddDays(-1):O}&to={Start.AddDays(days - 1):O}";
    private string Detail(DateTimeOffset start, int? metres) =>
        $"/api/statistics/teams/{team}/efforts/detail?start={start.UtcDateTime:O}{(metres is { } m ? $"&metres={m}" : "")}";

    private void Set(Guid rider, Func<RidingTeamPersonDTO, RidingTeamPersonDTO> change) =>
        teams.People = teams.People.Select(p => p.UserId == rider ? change(p) : p).ToList();

    private async Task<IReadOnlyList<TeamEffortSummaryDTO>> EffortsAsync(HttpClient client) => (await client.GetFromJsonAsync<TeamEffortsDTO>(List()))!.Efforts;

    private async Task<TeamEffortDTO> DetailAsync(HttpClient client, DateTimeOffset start, int? metres = 4000) =>
        (await client.GetFromJsonAsync<TeamEffortDTO>(Detail(start, metres)))!;

    private async Task AssertHiddenAsync(HttpClient client, Guid rider)
    {
        Assert.DoesNotContain(rider.ToString(), await client.GetStringAsync(List()), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rider.ToString(), await client.GetStringAsync(Detail(Utc(Start), null)), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Twenty laps in a line over two loops half a lap apart. The first rider leads four laps and then goes last.</summary>
    private async Task<Dictionary<Guid, Guid>> RideAsync(Guid[] riders, DateTime? start = null, (Guid Rider, DateTime Until)? ownedUntil = null, Func<Guid, int, double>? behind = null)
    {
        var begin = start ?? Start;
        const int passes = 41;
        var transponders = riders.ToDictionary(r => r, _ => Guid.NewGuid());
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        foreach (var rider in riders)
        {
            var place = Array.IndexOf(riders, rider);
            var passings = Enumerable.Range(0, passes).Select(i => new PassingFact
            {
                PassingId = Guid.NewGuid(), TransponderId = transponders[rider], TimingPointId = loops[i % 2],
                Time = begin.AddSeconds(i * Lap / 2 + (behind?.Invoke(rider, i) ?? Gap * (i < 8 ? place : (place + riders.Length - 1) % riders.Length)))
            }).ToList();
            var session = new RidingSession
            {
                Id = Guid.NewGuid(), TransponderId = transponders[rider], FacilityId = facility, StartPassingId = passings[0].PassingId,
                EndPassingId = passings[^1].PassingId, TimeStart = passings[0].Time, TimeEnd = passings[^1].Time, PassingCount = passes, SampleCount = passes - 1,
                DistanceMetres = 5000, MovingTime = passings[^1].Time - passings[0].Time, MaxSpeed = 15.6, ValidEntryCount = 1, StatsProfileUserId = rider,
                OwnedUntil = ownedUntil is { } owned && owned.Rider == rider ? owned.Until : null
            };
            storage.Add(session);
            storage.AddRange(passings);
            storage.AddRange(passings.Zip(passings.Skip(1)).Select((p, i) => new Sample
            {
                Id = Guid.NewGuid(), StartPassingId = p.First.PassingId, EndPassingId = p.Second.PassingId, SessionId = session.Id, TransponderId = transponders[rider],
                CoursePointStartId = points[i % 2], CoursePointEndId = points[(i + 1) % 2], TimeStart = p.First.Time, TimeEnd = p.Second.Time,
                Duration = p.Second.Time - p.First.Time, Distance = 125, Speed = 15.6, ClosedLoopDistanceMetres = 250
            }));
        }
        await storage.SaveChangesAsync();
        return transponders;
    }
}
