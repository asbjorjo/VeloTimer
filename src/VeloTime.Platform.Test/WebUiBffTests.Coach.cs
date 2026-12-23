using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Access.Client;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.WebUI.Mud.Access;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;
using VeloTime.WebUI.Mud.Services;
using Directory = VeloTime.WebUI.KeycloakAdmin;
using Wire = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

/// <summary>
/// Coach access through the BFF (api/access-contract.md "Coach access (phase 3)"): <c>/api/riders/{riderId}</c> forwards
/// to the rider-scoped Statistics reads, and <c>/api/access/me/coaches</c> and <c>/me/coach-invites</c> manage the
/// signed-in rider's own coach grants and invites with the user's token.
/// </summary>
public sealed partial class WebUiBffTests
{
    private static readonly Guid CoachRider = Guid.Parse("c0ac0000-0000-4000-8000-0000000000a1");
    private static readonly Guid CoachStranger = Guid.Parse("c0ac0000-0000-4000-8000-0000000000a2");
    private static readonly Guid CoachNoProfile = Guid.Parse("c0ac0000-0000-4000-8000-0000000000a3");
    private static readonly Guid CoachSelf = Guid.Parse("c0ac0000-0000-4000-8000-0000000000ff");
    private static readonly Guid CoachSession = Guid.Parse("c0ac0000-0000-4000-8000-0000000000b1");
    private static readonly DateTimeOffset CoachStart = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SessionSets_AndRangedSamplesReachStatisticsForACoachedRider()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) => method.Name switch
        {
            nameof(Wire.IStatisticsClient.ListRiderRidingSessionSetsAsync) => new Wire.RiderSessionSetsDTO
            {
                Sets =
                [
                    new()
                    {
                        Number = 1, Start = CoachStart, End = CoachStart.AddMinutes(5), DistanceMetres = 4000, MaxSpeed = 15, BreakBefore = null, SampleCount = 80,
                        Speed = [new() { Time = CoachStart.AddSeconds(20), Speed = 12.5 }]
                    },
                    new() { Number = 2, Start = CoachStart.AddMinutes(10), End = CoachStart.AddMinutes(12), DistanceMetres = 1500, BreakBefore = "00:05:00", SampleCount = 30, Speed = [] }
                ],
                Flying = [new() { TargetMetres = 500, Time = "00:00:31.2500000", SpeedMetresPerSecond = 16 }],
                Truncated = false
            },
            nameof(Wire.IStatisticsClient.ListRiderRidingSessionEntryPartsAsync) => new List<Wire.RiderSessionEntryDTO>
            {
                new() { Id = Guid.NewGuid(), StatisticsItemId = Guid.NewGuid(), TimeStart = CoachStart, TimeEnd = CoachStart.AddSeconds(18), Duration = "00:00:18", Speed = 13.9, IsValid = true,
                    Intermediates = [new() { CoursePointId = Guid.NewGuid(), DistanceMetres = 125, Elapsed = "00:00:09.2" }] }
            },
            nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync) => new Wire.RiderSessionSamplesDTO
            {
                Samples = [new() { TimeStart = CoachStart, TimeEnd = CoachStart.AddSeconds(20), Duration = "00:00:20", DistanceMetres = 250, Speed = 12.5 }],
                Truncated = false
            },
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateCoachAppAsync(statistics: statistics);
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var sessions = new RiderSessionHttpService(client);

        var sets = await sessions.GetSetsAsync(CoachRider, CoachSession);
        Assert.Equal([1, 2], sets.Sets.Select(set => set.Number));
        Assert.Equal(TimeSpan.FromMinutes(5), sets.Sets[1].BreakBefore);
        Assert.Null(sets.Sets[1].MaxSpeed);
        Assert.Equal(12.5, Assert.Single(sets.Sets[0].Speed).Speed);
        Assert.Equal(TimeSpan.FromSeconds(31.25), Assert.Single(sets.Flying).Time);
        var samples = await sessions.GetSamplesAsync(CoachRider, CoachSession, CoachStart, CoachStart.AddMinutes(5));
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single(samples.Samples).Duration);

        var part = Assert.Single(await sessions.GetPartsAsync(CoachRider, CoachSession, CoachSession));
        Assert.Equal(TimeSpan.FromSeconds(9.2), Assert.Single(part.Intermediates).Elapsed);

        var calls = ((PlatformServiceTests.TestProxy)(object)statistics).Calls;
        Assert.Equal((CoachRider, CoachSession), ((Guid)calls[0].Arguments[0]!, (Guid)calls[0].Arguments[1]!));
        Assert.Equal((CoachStart, CoachStart.AddMinutes(5)), ((DateTimeOffset?)calls[1].Arguments[2], (DateTimeOffset?)calls[1].Arguments[3]));
        using var half = await client.GetAsync($"{RiderSessionRoutes.SessionsUrl(CoachRider)}/{CoachSession:D}/samples?from=2026-11-28T17:00:00Z");
        Assert.Equal(HttpStatusCode.BadRequest, half.StatusCode); // a set read gives both ends
    }

    [Fact]
    public async Task RacePace_AndItsMarksReachStatisticsForACoachedRider()
    {
        var item = Guid.NewGuid();
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) => method.Name switch
        {
            nameof(Wire.IStatisticsClient.GetRiderRacePaceAsync) => new Wire.RacePaceDTO
            {
                StatisticsItemId = item, DistanceMetres = 3000, Start = "Standing", LapMetres = 250, OtherStartEfforts = 1, Expected = "00:03:40.5000000",
                RangeFrom = "00:03:37", RangeTo = "00:03:44", AirEffectSeconds = -1.8, Splits = [new() { DistanceMetres = 3000, Time = "00:03:40.5000000", Lap = "00:03:40.5000000" }],
                Reference = new() { Kind = "Custom", AirDensity = 1.1 },
                Efforts = [new() { EntryId = CoachSession, SessionId = CoachSession, TimeEnd = CoachStart, Duration = "00:03:42", Start = "Standing", Used = true, Race = true }]
            },
            nameof(Wire.IStatisticsClient.GetOwnRacePaceAsync) => throw new Wire.ApiException("bad", 400, "{\"detail\":\"Use start Standing or Flying.\"}", new Dictionary<string, IEnumerable<string>>(), null),
            nameof(Wire.IStatisticsClient.ListRiderRaceEffortsAsync) => new Wire.RaceEffortsDTO
            {
                Efforts = [new() { EntryId = CoachSession, SessionId = CoachSession, TimeEnd = CoachStart, Duration = "00:03:42", Race = true }]
            },
            nameof(Wire.IStatisticsClient.MarkRiderRaceEffortAsync) or nameof(Wire.IStatisticsClient.UnmarkRiderRaceEffortAsync) => null,
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateCoachAppAsync(statistics: statistics, configure: services =>
            services.AddScoped<VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService, VeloTime.WebUI.Mud.Services.RacePaceService>());
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var service = new VeloTime.WebUI.Mud.Client.Conditions.RacePaceHttpService(client);

        var pace = await service.GetAsync(CoachRider, new(item, "Standing", null, 200, 219.5, [CoachSession], [CoachStranger], new(Pressure: 81000, Temperature: 297.15)));
        Assert.Equal((TimeSpan.FromSeconds(220.5), -1.8, 1.1), (pace.Expected, pace.AirEffectSeconds, pace.Reference!.AirDensity));
        Assert.True(Assert.Single(pace.Efforts) is { Used: true, Race: true, MovedDuration: null });
        var call = ((PlatformServiceTests.TestProxy)(object)statistics).Calls.Single().Arguments;
        Assert.Equal([CoachRider, item, "Standing", null, 200d, 219.5], call.Take(6));
        Assert.Equal([CoachSession], (IEnumerable<Guid>)call[6]!);
        Assert.Equal([CoachStranger], (IEnumerable<Guid>)call[7]!);
        Assert.Equal([null, null, null, null, 81000d, null, 297.15, null], call.Skip(8).Take(8));

        var bad = await Assert.ThrowsAsync<HttpRequestException>(() => service.GetAsync(null, new(item, "Rolling")));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var listed = Assert.Single((await service.GetRaceEffortsAsync(CoachRider, item)).Efforts);
        Assert.Equal((CoachSession, TimeSpan.FromSeconds(222), true), (listed.EntryId, listed.Duration, listed.Race));
        await service.SetRaceEffortAsync(CoachRider, item, CoachSession, true);
        await service.SetRaceEffortAsync(CoachRider, item, CoachSession, false);
        Assert.Equal([nameof(Wire.IStatisticsClient.MarkRiderRaceEffortAsync), nameof(Wire.IStatisticsClient.UnmarkRiderRaceEffortAsync)],
            ((PlatformServiceTests.TestProxy)(object)statistics).Calls.TakeLast(2).Select(made => made.Method.Name));
    }

    [Fact]
    public async Task RiderRoutes_ForwardToTheRiderScopedStatisticsReads()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) =>
        {
            if (args.Length > 0 && args[0] is Guid rider && rider == CoachStranger && method.Name.Contains("Rider"))
                throw new Wire.ApiException("forbidden", 403, "", new Dictionary<string, IEnumerable<string>>(), null);
            return method.Name switch
            {
                nameof(Wire.IStatisticsClient.ListRiderRidingSessionsAsync) or nameof(Wire.IStatisticsClient.ListOwnRidingSessionsAsync) =>
                    new Wire.RiderSessionsPageDTO { Sessions = [WireSession()] },
                nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync) => new Wire.RiderSessionDetailDTO { Session = WireSession(), Bests = [] },
                nameof(Wire.IStatisticsClient.ListRiderRidingSessionEntriesAsync) => new List<Wire.RiderSessionEntryDTO>
                {
                    new()
                    {
                        Id = Guid.NewGuid(), StatisticsItemId = Guid.NewGuid(), TimeStart = CoachStart, TimeEnd = CoachStart.AddSeconds(18), Duration = "00:00:18", Speed = 13.9, IsValid = true,
                        // A faster final part: the drop-off and its time are negative.
                        Breakdown = new() { Segments = [], DropOff = -0.012, DropOffTime = "-00:00:00.0890000" }
                    }
                },
                nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync) => new Wire.RiderSessionSamplesDTO { Samples = [], Truncated = false },
                nameof(Wire.IStatisticsClient.GetRiderItemSessionTrendAsync) => new Wire.RiderItemTrendDTO { StatisticsItemId = (Guid)args[1]!, Sessions = [] },
                nameof(Wire.IStatisticsClient.GetRiderItemDropOffTrendAsync) => new Wire.RiderDropOffTrendDTO
                {
                    StatisticsItemId = (Guid)args[1]!,
                    Sessions = [new() { SessionId = CoachSession, TimeStart = CoachStart, Efforts = 2, MedianDropOff = 0.03, FastestDropOff = 0.02, FastestDuration = "00:00:11.5", MedianEntrySpeed = 15 }]
                },
                nameof(Wire.IStatisticsClient.GetRiderSessionItemsAsync) => new Wire.RiderSessionItemsDTO { StatisticsItemIds = [CoachSession] },
                nameof(Wire.IStatisticsClient.GetRiderPersonalBestsAsync) or nameof(Wire.IStatisticsClient.GetOwnPersonalBestsAsync) =>
                    new Wire.RiderPersonalBestsDTO { Bests = [new() { StatisticsItemId = CoachSession, Name = "Lap", ValidCount = 3, Best = WireResult() }], LapCount = 3, LapDistanceMetres = 750 },
                nameof(Wire.IStatisticsClient.GetRiderItemTopResultsAsync) =>
                    new Wire.RiderItemTopResultsDTO { StatisticsItemId = (Guid)args[1]!, RankBySpeed = true, Results = [WireResult()] },
                nameof(Wire.IStatisticsClient.GetRiderProfileAsync) => (Guid)args[0]! == CoachNoProfile
                    ? throw new Wire.ApiException("not found", 404, "", new Dictionary<string, IEnumerable<string>>(), null)
                    : new Wire.RiderProfileDTO { UserId = (Guid)args[0]!, ProfileName = "Kari Rider", IsPublic = false },
                _ => throw new NotSupportedException(method.Name)
            };
        });
        await using var app = await CreateCoachAppAsync(statistics: statistics);
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var sessions = new RiderSessionHttpService(client);
        var item = Guid.NewGuid();

        Assert.Single((await sessions.ListAsync(CoachRider, null, null, null, 0, 20)).Sessions);
        Assert.NotNull(await sessions.GetAsync(CoachRider, CoachSession));
        var coachEntry = Assert.Single(await sessions.GetEntriesAsync(CoachRider, CoachSession, null));
        Assert.Equal(TimeSpan.FromSeconds(-0.089), coachEntry.Breakdown!.DropOffTime);
        Assert.False((await sessions.GetSamplesAsync(CoachRider, CoachSession)).Truncated);
        Assert.Equal(item, (await sessions.GetTrendAsync(CoachRider, item, 30, null, null)).StatisticsItemId);
        var dropOff = Assert.Single((await sessions.GetDropOffTrendAsync(CoachRider, item, 30, 13.5, null, null)).Sessions);
        Assert.Equal((CoachSession, 2, 0.03, 0.02, TimeSpan.FromSeconds(11.5), 15d),
            (dropOff.SessionId, dropOff.Efforts, dropOff.MedianDropOff, dropOff.FastestDropOff, dropOff.FastestDuration, dropOff.MedianEntrySpeed));
        Assert.Equal([CoachSession], await sessions.GetSelectedItemsAsync(CoachRider));
        Assert.Equal("Kari Rider", (await sessions.GetRiderProfileAsync(CoachRider))!.ProfileName);
        Assert.Null(await sessions.GetRiderProfileAsync(CoachNoProfile)); // 404 → no name; the switcher shows "Rider"
        using (var csv = await client.GetAsync(RiderSessionRoutes.CsvUrl(CoachSession, CoachRider)))
        {
            Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
            Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        }
        // Coaches download activity files of a coached rider's session (docs/session-export-plan.md).
        using (var fit = await client.GetAsync(RiderSessionRoutes.ActivityUrl(CoachSession, "fit", CoachRider)))
        {
            Assert.Equal(HttpStatusCode.OK, fit.StatusCode);
            Assert.Equal("application/vnd.ant.fit", fit.Content.Headers.ContentType!.MediaType);
            Assert.Equal((byte)'.', (await fit.Content.ReadAsByteArrayAsync())[8]); // ".FIT" signature
        }
        using (var tcx = await client.GetAsync(RiderSessionRoutes.ActivityUrl(CoachSession, "tcx", CoachRider)))
        {
            Assert.Equal(HttpStatusCode.OK, tcx.StatusCode);
            Assert.Contains("TrainingCenterDatabase", await tcx.Content.ReadAsStringAsync());
        }
        using (var gpx = await client.GetAsync(RiderSessionRoutes.ActivityUrl(CoachSession, "gpx", CoachRider)))
            Assert.Equal(HttpStatusCode.NotFound, gpx.StatusCode);

        var calls = ((PlatformServiceTests.TestProxy)(object)statistics).Calls;
        Assert.Equal(
        [
            nameof(Wire.IStatisticsClient.ListRiderRidingSessionsAsync), nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync),
            nameof(Wire.IStatisticsClient.ListRiderRidingSessionEntriesAsync), nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync),
            nameof(Wire.IStatisticsClient.GetRiderItemSessionTrendAsync), nameof(Wire.IStatisticsClient.GetRiderItemDropOffTrendAsync),
            nameof(Wire.IStatisticsClient.GetRiderSessionItemsAsync), nameof(Wire.IStatisticsClient.GetRiderProfileAsync), nameof(Wire.IStatisticsClient.GetRiderProfileAsync),
            nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync), nameof(Wire.IStatisticsClient.ListRiderRidingSessionEntriesAsync),
            nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync), nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync),
            nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync), nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync)
        ], calls.Select(call => call.Method.Name));
        Assert.All(calls.Take(8).Concat(calls.Skip(9)), call => Assert.Equal(CoachRider, call.Arguments[0]));
        Assert.Equal(CoachSession, calls[1].Arguments[1]);
        Assert.Equal(13.5, calls[5].Arguments[3]); // the sprint threshold reaches Statistics

        // Statistics refuses a rider the caller does not coach: the BFF forwards 403.
        using (var forbidden = await client.GetAsync(RiderSessionRoutes.ListUrl(null, null, null, 0, 20, CoachStranger)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.True(forbidden.Headers.CacheControl!.NoStore);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() => sessions.GetAsync(CoachStranger, CoachSession))).StatusCode);
        // The selection is read only for coaches (decision 5): no PUT route.
        using (var put = await client.PutAsJsonAsync(RiderSessionRoutes.SelectedItemsUrl(CoachRider), new VeloTime.Module.Statistics.Interface.Data.RiderSessionItemsDTO([])))
            Assert.Equal(HttpStatusCode.MethodNotAllowed, put.StatusCode);
        // The rider's own list still goes to the /me operation.
        await sessions.ListAsync(null, null, null, null, 0, 20);
        Assert.Equal(nameof(Wire.IStatisticsClient.ListOwnRidingSessionsAsync), calls[^1].Method.Name);
        Assert.DoesNotContain(calls, call => call.Method.Name == nameof(Wire.IStatisticsClient.SaveOwnSessionItemsAsync));

        // Personal bests: the coach reads the rider's, the rider their own.
        var bests = await sessions.GetPersonalBestsAsync(CoachRider);
        Assert.Equal((3L, 750d), (bests.LapCount!.Value, bests.LapDistanceMetres!.Value));
        Assert.Equal(TimeSpan.FromSeconds(18), Assert.Single(bests.Bests).Best.Duration);
        Assert.Equal((nameof(Wire.IStatisticsClient.GetRiderPersonalBestsAsync), (object?)CoachRider), (calls[^1].Method.Name, calls[^1].Arguments[0]));
        var top = await sessions.GetTopResultsAsync(CoachRider, item, 10);
        Assert.True(top.RankBySpeed);
        Assert.Equal(CoachSession, Assert.Single(top.Results).SessionId);
        Assert.Equal(10, calls[^1].Arguments[2]);
        await sessions.GetPersonalBestsAsync(null);
        Assert.Equal(nameof(Wire.IStatisticsClient.GetOwnPersonalBestsAsync), calls[^1].Method.Name);
        using (var badLimit = await client.GetAsync(RiderSessionRoutes.TopResultsUrl(item, 51, CoachRider)))
            Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Assert.ThrowsAsync<HttpRequestException>(() => sessions.GetPersonalBestsAsync(CoachStranger))).StatusCode);
    }

    private static Wire.RiderPersonalResultDTO WireResult() => new()
    {
        EntryId = Guid.NewGuid(), SessionId = CoachSession, FacilityId = Guid.NewGuid(), TimeEnd = CoachStart.AddSeconds(18),
        Duration = "00:00:18", Speed = 13.9, DistanceMetres = 250
    };

    [Fact]
    public async Task RiderRoutes_RequireSignIn()
    {
        await using var app = await CreateCoachAppAsync();
        using var client = CreateClient(app);
        using var response = await client.GetAsync($"api/riders/{CoachRider:D}/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CoachRoutes_ListInviteAndRevokeOnTheSignedInRider()
    {
        var now = DateTimeOffset.UtcNow;
        Guid live = Guid.NewGuid(), revoked = Guid.NewGuid(), expired = Guid.NewGuid(), open = Guid.NewGuid(), used = Guid.NewGuid(), coaching = Guid.NewGuid();
        AccessGrantDTO Grant(Guid id, Guid rider, DateTimeOffset? ends = null, DateTimeOffset? revokedAt = null, string? name = null) =>
            new(id, Guid.NewGuid(), AccessRoles.Coach, AccessObjectTypes.Rider, rider, rider, now.AddDays(-3), ends, revokedAt, null, name);
        AccessInviteDTO Invite(Guid id, DateTimeOffset expires, DateTimeOffset? accepted = null) =>
            new(id, AccessRoles.Coach, AccessObjectTypes.Rider, CoachSelf, CoachSelf, now.AddDays(-1), expires, null, accepted is null ? null : Guid.NewGuid(), accepted, null);
        var access = PlatformServiceTests.TestProxy.Create<IAccessClient>((method, args) => method.Name switch
        {
            nameof(IAccessClient.ListAccessGrantsAsync) when (bool?)args[2] == true => new List<AccessGrantDTO> { Grant(coaching, CoachRider) },
            nameof(IAccessClient.ListAccessGrantsAsync) => new List<AccessGrantDTO>
                { Grant(live, CoachSelf, name: "Coach Carter"), Grant(revoked, CoachSelf, revokedAt: now.AddDays(-1)), Grant(expired, CoachSelf, ends: now.AddDays(-1)) },
            nameof(IAccessClient.ListAccessInvitesAsync) => new List<AccessInviteDTO> { Invite(open, now.AddDays(6)), Invite(used, now.AddDays(6), now), Invite(Guid.NewGuid(), now.AddDays(-1)) },
            nameof(IAccessClient.CreateAccessInviteAsync) => new AccessInviteCreatedDTO(Invite(Guid.NewGuid(), now.AddDays(7)), "one-time-token"),
            nameof(IAccessClient.RevokeAccessGrantAsync) => Grant((Guid)args[0]!, CoachSelf, revokedAt: now),
            nameof(IAccessClient.RevokeAccessInviteAsync) => Invite((Guid)args[0]!, now.AddDays(6)),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateCoachAppAsync(access: access);
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var service = new AccessAdministrationHttpService(client);
        var calls = ((PlatformServiceTests.TestProxy)(object)access).Calls;

        var coaches = await service.MyCoachesAsync(CancellationToken.None);
        Assert.Equal([live], coaches.Select(c => c.Id)); // live only
        Assert.Equal("Coach Carter", coaches[0].SubjectName);
        Assert.Equal([AccessObjectTypes.Rider, CoachSelf, false, false], calls[^1].Arguments.Take(4));
        Assert.Equal([open], (await service.MyCoachInvitesAsync(CancellationToken.None)).Select(i => i.Id)); // open only
        Assert.Equal([AccessObjectTypes.Rider, CoachSelf], calls[^1].Arguments.Take(2));

        var ends = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var created = await service.CreateCoachInviteAsync(new CreateCoachInviteRequest(ends), CancellationToken.None);
        Assert.Equal("one-time-token", created.Token);
        Assert.Equal(new CreateAccessInviteRequest(AccessRoles.Coach, AccessObjectTypes.Rider, CoachSelf, ends), calls[^1].Arguments[0]);

        await service.RevokeCoachAsync(live, CancellationToken.None);
        Assert.Equal((nameof(IAccessClient.RevokeAccessGrantAsync), (object?)live), (calls[^1].Method.Name, calls[^1].Arguments[0]));
        await service.RevokeCoachInviteAsync(open, CancellationToken.None);
        Assert.Equal((nameof(IAccessClient.RevokeAccessInviteAsync), (object?)open), (calls[^1].Method.Name, calls[^1].Arguments[0]));

        // These routes only touch the rider's own coach grants and open invites.
        var before = calls.Count(call => call.Method.Name.StartsWith("Revoke"));
        Assert.Equal(404, (await Assert.ThrowsAsync<AccessUiException>(() => service.RevokeCoachAsync(revoked, CancellationToken.None))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<AccessUiException>(() => service.RevokeCoachAsync(coaching, CancellationToken.None))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<AccessUiException>(() => service.RevokeCoachInviteAsync(used, CancellationToken.None))).Status);
        Assert.Equal(before, calls.Count(call => call.Method.Name.StartsWith("Revoke")));

        // "Riders I coach": the coach's own grants, and leaving through the holder's revoke.
        Assert.Equal([coaching], (await service.MyGrantsAsync(CancellationToken.None)).Select(g => g.Id));
        await service.RevokeGrantAsync(coaching, CancellationToken.None);
        Assert.Equal((nameof(IAccessClient.RevokeAccessGrantAsync), (object?)coaching), (calls[^1].Method.Name, calls[^1].Arguments[0]));

        // Writes need the antiforgery token like every other BFF write.
        using var bare = CreateClient(app, antiforgery: false);
        await bare.GetAsync("signin");
        using var forged = await bare.PostAsJsonAsync("api/access/me/coach-invites", new CreateCoachInviteRequest());
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var forgedDelete = await bare.DeleteAsync($"api/access/me/coaches/{live}");
        Assert.Equal(HttpStatusCode.BadRequest, forgedDelete.StatusCode);
    }

    [Theory]
    [InlineData("Kari", "Nordmann", "kari", "Kari Nordmann")]
    [InlineData(" Kari ", null, "kari", "Kari")]
    [InlineData(null, "", "kari.n", "kari.n")]
    [InlineData(null, null, null, null)]
    public async Task DirectGrant_RecordsTheAccountDisplayName(string? first, string? last, string? username, string? expected)
    {
        var userId = Guid.NewGuid();
        var access = GrantingAccess(userId);
        var keycloak = PlatformServiceTests.TestProxy.Create<Directory.IKeycloakAdminClient>((method, args) => method.Name switch
        {
            nameof(Directory.IKeycloakAdminClient.UsersGET2Async) => new Directory.UserRepresentation
                { Id = (string)args[2]!, Email = "kari@example.test", FirstName = first, LastName = last, Username = username, Enabled = true },
            _ => throw new NotSupportedException(method.Name)
        });
        var service = DirectoryService(access, keycloak);

        var created = await service.GrantAsync(new(userId, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Guid.NewGuid()), CancellationToken.None);

        var request = (CreateAccessGrantRequest)((PlatformServiceTests.TestProxy)(object)access).Calls.Single().Arguments[0]!;
        Assert.Equal((userId, expected), (request.UserId, request.SubjectName));
        Assert.Equal(expected, created.Grant.SubjectName);
        Assert.Null(created.DisplayName); // no Statistics name: the admin page falls back to SubjectName
        Assert.Equal(new string('x', 200), ServerAccessAdministrationService.SubjectName(new() { FirstName = new string('x', 250) }));
    }

    [Fact]
    public async Task DirectGrant_RejectsUnknownAndDisabledAccountsWithoutCallingAccess()
    {
        var disabled = Guid.NewGuid();
        var access = GrantingAccess(Guid.NewGuid());
        var keycloak = PlatformServiceTests.TestProxy.Create<Directory.IKeycloakAdminClient>((method, args) => method.Name switch
        {
            nameof(Directory.IKeycloakAdminClient.UsersGET2Async) when (string)args[2]! == disabled.ToString() =>
                new Directory.UserRepresentation { Id = disabled.ToString(), Enabled = false },
            nameof(Directory.IKeycloakAdminClient.UsersGET2Async) =>
                throw new Directory.ApiException("not found", 404, "", new Dictionary<string, IEnumerable<string>>(), null),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = DirectoryService(access, keycloak);

        foreach (var id in new[] { Guid.NewGuid(), disabled, Guid.Empty })
        {
            var error = await Assert.ThrowsAsync<AccessUiException>(() =>
                service.GrantAsync(new(id, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Guid.NewGuid()), CancellationToken.None));
            Assert.Equal((404, AccessUiCodes.UserNotFound), (error.Status, error.Code));
        }
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)access).Calls);
    }

    [Fact]
    public async Task AddCoachByEmail_GrantsCoachOnTheCallersOwnRiderObject()
    {
        var coach = Guid.NewGuid();
        var access = GrantingAccess(coach);
        var emails = new List<string?>();
        var keycloak = PlatformServiceTests.TestProxy.Create<Directory.IKeycloakAdminClient>((method, args) =>
        {
            if (method.Name != nameof(Directory.IKeycloakAdminClient.UsersAll3Async)) throw new NotSupportedException(method.Name);
            var email = (string?)args[3];
            emails.Add(email);
            return email switch
            {
                "coach@example.test" => new List<Directory.UserRepresentation> { new() { Id = coach.ToString(), Email = email, FirstName = "Carl", LastName = "Coach", Enabled = true } },
                "me@example.test" => new List<Directory.UserRepresentation> { new() { Id = CoachSelf.ToString(), Email = email, Enabled = true } },
                _ => new List<Directory.UserRepresentation>()
            };
        });
        var service = DirectoryService(access, keycloak, SignedIn(CoachSelf));
        var ends = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);

        var grant = await service.AddCoachByEmailAsync(new(" coach@example.test ", ends), CancellationToken.None);

        Assert.Equal("Carl Coach", grant.SubjectName);
        Assert.Equal("coach@example.test", emails.Single());
        Assert.Equal(new CreateAccessGrantRequest(coach, AccessRoles.Coach, AccessObjectTypes.Rider, CoachSelf, ends, "Carl Coach"),
            ((PlatformServiceTests.TestProxy)(object)access).Calls.Single().Arguments[0]);

        Assert.Equal(AccessUiCodes.UserNotFound,
            (await Assert.ThrowsAsync<AccessUiException>(() => service.AddCoachByEmailAsync(new("nobody@example.test"), CancellationToken.None))).Code);
        Assert.Equal(AccessUiCodes.UserNotFound,
            (await Assert.ThrowsAsync<AccessUiException>(() => service.AddCoachByEmailAsync(new("not-an-email"), CancellationToken.None))).Code);
        Assert.Equal(AccessUiCodes.CoachIsSelf,
            (await Assert.ThrowsAsync<AccessUiException>(() => service.AddCoachByEmailAsync(new("me@example.test"), CancellationToken.None))).Code);
        Assert.Single(((PlatformServiceTests.TestProxy)(object)access).Calls);
    }

    [Fact]
    public async Task UserSearch_NeedsAccessManagementAndReturnsNamesOnly()
    {
        var found = Enumerable.Range(0, 11).Select(i => new Directory.UserRepresentation
            { Id = Guid.NewGuid().ToString(), Email = $"u{i}@example.test", FirstName = $"User {i:00}", LastName = "Test" }).ToList();
        var keycloak = PlatformServiceTests.TestProxy.Create<Directory.IKeycloakAdminClient>((method, _) => method.Name switch
        {
            nameof(Directory.IKeycloakAdminClient.UsersAll3Async) => found,
            _ => throw new NotSupportedException(method.Name)
        });
        var facilityAdmin = SignedIn(Guid.NewGuid(), [.. AccessClaims.ToClaims(new AccessSnapshotDTO
            { Permissions = [new AccessPermissionEntry(AccessPermissions.AccessManage, AccessObjectTypes.Facility, Guid.NewGuid())] })]);
        var service = DirectoryService(GrantingAccess(Guid.NewGuid()), keycloak, facilityAdmin);

        var page = await service.SearchUsersAsync("user", 0, CancellationToken.None);

        Assert.Equal(10, page.Owners.Count);
        Assert.Equal(10, page.NextKeycloakOffset);
        Assert.Null(page.NextProfileOffset);
        Assert.Equal(("User 00", "Test", true), (page.Owners[0].FirstName, page.Owners[0].LastName, page.Owners[0].AccountAvailable));
        var call = ((PlatformServiceTests.TestProxy)(object)keycloak).Calls.Single();
        Assert.Equal(("user", (object?)true), ((string?)call.Arguments[14], call.Arguments[5]));

        Assert.Equal(400, (await Assert.ThrowsAsync<AccessUiException>(() => service.SearchUsersAsync("u", 0, CancellationToken.None))).Status);
        var rider = DirectoryService(GrantingAccess(Guid.NewGuid()), keycloak, SignedIn(Guid.NewGuid()));
        Assert.Equal(403, (await Assert.ThrowsAsync<AccessUiException>(() => rider.SearchUsersAsync("user", 0, CancellationToken.None))).Status);
        Assert.Single(((PlatformServiceTests.TestProxy)(object)keycloak).Calls);
    }

    private static IAccessClient GrantingAccess(Guid userId) => PlatformServiceTests.TestProxy.Create<IAccessClient>((method, args) => method.Name switch
    {
        nameof(IAccessClient.CreateAccessGrantAsync) => new AccessGrantDTO(Guid.NewGuid(), userId, ((CreateAccessGrantRequest)args[0]!).Role,
            ((CreateAccessGrantRequest)args[0]!).ObjectType, ((CreateAccessGrantRequest)args[0]!).ObjectId, Guid.NewGuid(), DateTimeOffset.UtcNow,
            ((CreateAccessGrantRequest)args[0]!).ExpiresAt, null, null, ((CreateAccessGrantRequest)args[0]!).SubjectName),
        _ => throw new NotSupportedException(method.Name)
    });

    private static ClaimsPrincipal SignedIn(Guid user, params Claim[] claims) =>
        new(new ClaimsIdentity([new Claim("sub", user.ToString()), .. claims], "test"));

    /// <summary>The server Access adapter over fakes; Statistics names are unavailable (403), as for facility admins.</summary>
    private static ServerAccessAdministrationService DirectoryService(IAccessClient access, Directory.IKeycloakAdminClient keycloak, ClaimsPrincipal? user = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdministrationAuthorization();
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(VeloTime.Module.Common.IAccessSnapshotSource)).ToList()) services.Remove(descriptor);
        services.AddSingleton<VeloTime.Module.Common.IAccessSnapshotSource, ClaimsSnapshotSource>();
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((_, _) =>
            throw new Wire.ApiException("forbidden", 403, "", new Dictionary<string, IEnumerable<string>>(), null));
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user ?? new ClaimsPrincipal() } };
        return new ServerAccessAdministrationService(access, statistics, keycloak, http, new WebUiCacheTestHost.MutableAuthenticationState(),
            services.BuildServiceProvider().GetRequiredService<Microsoft.AspNetCore.Authorization.IAuthorizationService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ServerAccessAdministrationService>.Instance);
    }

    /// <summary>The snapshot the test principal carries as Access claims.</summary>
    private sealed class ClaimsSnapshotSource : VeloTime.Module.Common.IAccessSnapshotSource
    {
        public bool Cacheable => false;

        public Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
        {
            var snapshot = AccessClaims.FromClaims(user);
            snapshot.UserId = VeloTime.Module.Common.AdministrationAuthorization.UserId(user) ?? Guid.Empty;
            return Task.FromResult(snapshot);
        }
    }

    private static Wire.RiderSessionSummaryDTO WireSession() => new()
    {
        Id = CoachSession, FacilityId = Guid.NewGuid(), TimeStart = CoachStart, TimeEnd = CoachStart.AddMinutes(30), TimeOnTrack = "00:30:00",
        MovingTime = "00:25:00", DistanceMetres = 10000, ValidEntryCount = 1, Items = []
    };

    /// <summary>The BFF with the real session and Access adapters over fake Statistics and Access clients; the user is <see cref="CoachSelf"/>.</summary>
    private static async Task<WebApplication> CreateCoachAppAsync(Wire.IStatisticsClient? statistics = null, IAccessClient? access = null,
        IEnumerable<Claim>? extraClaims = null, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options => options.EventsType = typeof(TestCookieEvents));
        builder.Services.AddTransient<TestCookieEvents>();
        AddBffServices(builder.Services);
        builder.Services.AddSingleton(statistics ?? PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, _) => throw new NotSupportedException(method.Name)));
        builder.Services.AddSingleton(access ?? PlatformServiceTests.TestProxy.Create<IAccessClient>((method, _) => throw new NotSupportedException(method.Name)));
        builder.Services.AddSingleton(PlatformServiceTests.TestProxy.Create<Directory.IKeycloakAdminClient>((method, _) => throw new NotSupportedException(method.Name)));
        builder.Services.AddScoped<IRiderSessionService, RiderSessionService>();
        builder.Services.AddScoped<IAccessAdministrationService, ServerAccessAdministrationService>();
        configure?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapGet("/signin", async (HttpContext context) =>
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, CoachSelf.ToString()), new Claim(ClaimTypes.Name, "rider"),
                new Claim("iss", "https://issuer.test"), new Claim("sub", CoachSelf.ToString()), new Claim("sid", "session"),
                new Claim(AccessClaims.ClaimType, $"{AccessPermissions.RiderView}|{AccessObjectTypes.Rider}|{CoachRider:D}"),
                .. extraClaims ?? []], "Cookies");
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.NoContent();
        });
        app.MapBffEndpoints();
        app.MapAccessBffEndpoints();
        await app.StartAsync();
        return app;
    }
}
