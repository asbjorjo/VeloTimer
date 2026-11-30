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
                    new() { Id = Guid.NewGuid(), StatisticsItemId = Guid.NewGuid(), TimeStart = CoachStart, TimeEnd = CoachStart.AddSeconds(18), Duration = "00:00:18", Speed = 13.9, IsValid = true }
                },
                nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync) => new Wire.RiderSessionSamplesDTO { Samples = [], Truncated = false },
                nameof(Wire.IStatisticsClient.GetRiderItemSessionTrendAsync) => new Wire.RiderItemTrendDTO { StatisticsItemId = (Guid)args[1]!, Sessions = [] },
                nameof(Wire.IStatisticsClient.GetRiderSessionItemsAsync) => new Wire.RiderSessionItemsDTO { StatisticsItemIds = [CoachSession] },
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
        Assert.Single(await sessions.GetEntriesAsync(CoachRider, CoachSession, null));
        Assert.False((await sessions.GetSamplesAsync(CoachRider, CoachSession)).Truncated);
        Assert.Equal(item, (await sessions.GetTrendAsync(CoachRider, item, 30)).StatisticsItemId);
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
            nameof(Wire.IStatisticsClient.GetRiderItemSessionTrendAsync), nameof(Wire.IStatisticsClient.GetRiderSessionItemsAsync),
            nameof(Wire.IStatisticsClient.GetRiderProfileAsync), nameof(Wire.IStatisticsClient.GetRiderProfileAsync),
            nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync), nameof(Wire.IStatisticsClient.ListRiderRidingSessionEntriesAsync),
            nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync), nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync),
            nameof(Wire.IStatisticsClient.GetRiderRidingSessionAsync), nameof(Wire.IStatisticsClient.ListRiderRidingSessionSamplesAsync)
        ], calls.Select(call => call.Method.Name));
        Assert.All(calls.Take(7).Concat(calls.Skip(8)), call => Assert.Equal(CoachRider, call.Arguments[0]));
        Assert.Equal(CoachSession, calls[1].Arguments[1]);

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
    }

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
    public async Task GrantByEmail_RecordsTheAccountDisplayName(string? first, string? last, string? username, string? expected)
    {
        var userId = Guid.NewGuid();
        var access = PlatformServiceTests.TestProxy.Create<IAccessClient>((method, args) => method.Name switch
        {
            nameof(IAccessClient.CreateAccessGrantAsync) => new AccessGrantDTO(Guid.NewGuid(), userId, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility,
                ((CreateAccessGrantRequest)args[0]!).ObjectId, Guid.NewGuid(), DateTimeOffset.UtcNow, null, null, null, ((CreateAccessGrantRequest)args[0]!).SubjectName),
            _ => throw new NotSupportedException(method.Name)
        });
        var keycloak = PlatformServiceTests.TestProxy.Create<Directory.IKeycloakAdminClient>((method, _) => method.Name switch
        {
            nameof(Directory.IKeycloakAdminClient.UsersAll3Async) => new List<Directory.UserRepresentation>
                { new() { Id = userId.ToString(), Email = "kari@example.test", FirstName = first, LastName = last, Username = username } },
            _ => throw new NotSupportedException(method.Name)
        });
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((_, _) =>
            throw new Wire.ApiException("forbidden", 403, "", new Dictionary<string, IEnumerable<string>>(), null));
        var service = new ServerAccessAdministrationService(access, statistics, keycloak, new HttpContextAccessor(),
            new WebUiCacheTestHost.MutableAuthenticationState(), Microsoft.Extensions.Logging.Abstractions.NullLogger<ServerAccessAdministrationService>.Instance);

        var created = await service.GrantByEmailAsync(new("kari@example.test", AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(expected, ((CreateAccessGrantRequest)((PlatformServiceTests.TestProxy)(object)access).Calls.Single().Arguments[0]!).SubjectName);
        Assert.Equal(expected, created.Grant.SubjectName);
        Assert.Null(created.DisplayName); // no Statistics name: the admin page falls back to SubjectName
        Assert.Equal(new string('x', 200), ServerAccessAdministrationService.SubjectName(new() { FirstName = new string('x', 250) }));
    }

    private static Wire.RiderSessionSummaryDTO WireSession() => new()
    {
        Id = CoachSession, FacilityId = Guid.NewGuid(), TimeStart = CoachStart, TimeEnd = CoachStart.AddMinutes(30), TimeOnTrack = "00:30:00",
        MovingTime = "00:25:00", DistanceMetres = 10000, ValidEntryCount = 1, Items = []
    };

    /// <summary>The BFF with the real session and Access adapters over fake Statistics and Access clients; the user is <see cref="CoachSelf"/>.</summary>
    private static async Task<WebApplication> CreateCoachAppAsync(Wire.IStatisticsClient? statistics = null, IAccessClient? access = null,
        IEnumerable<Claim>? extraClaims = null)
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
