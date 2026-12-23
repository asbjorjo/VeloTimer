using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.TestSupport;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// The live rider feed (docs/live-rider-feed-plan.md phases 1 and 3): the live session read and the SSE stream, for the
/// rider themself, a coach on one rider and a coach's squad stream.
/// </summary>
public sealed class RiderLiveEndpointTests : IAsyncLifetime, IDisposable
{
    private const string Root = "/api/statistics/me/live";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
    private static readonly Guid Facility = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private readonly Guid rider = Guid.NewGuid();
    private readonly Guid other = Guid.NewGuid();
    private readonly Guid coach = Guid.NewGuid();
    private readonly RevocableAccessSource access;
    private readonly DateTime now = DateTime.UtcNow;
    private readonly StatisticsItem lap = new() { Id = Guid.NewGuid(), Name = "Lap", Distance = 250 };
    private readonly StatisticsApiFactory factory;
    private RidingSession otherLive = null!;

    public RiderLiveEndpointTests()
    {
        access = new RevocableAccessSource(tokens);
        factory = new()
        {
            ConfigureAdditionalServices = services =>
            {
                services.Configure<RiderLiveOptions>(options =>
                {
                    options.HeartbeatInterval = TimeSpan.FromSeconds(1);
                    options.CoalesceDelay = TimeSpan.Zero;
                    options.MaxStreamsPerUser = 1;
                    options.MaxCoachStreamsPerUser = 1;
                    options.GrantRecheckInterval = TimeSpan.FromSeconds(1);
                });
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IAccessSnapshotSource)).ToList())
                    services.Remove(descriptor);
                services.AddSingleton<IAccessSnapshotSource>(access);
                // Personal tokens: the selector stays the default and forwards everything else to the test scheme;
                // Access answers token lookups through a fake handler.
                services.PostConfigure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(options =>
                {
                    options.DefaultScheme = PersonalTokenAuthentication.SelectorScheme;
                    options.DefaultAuthenticateScheme = PersonalTokenAuthentication.SelectorScheme;
                    options.DefaultChallengeScheme = PersonalTokenAuthentication.SelectorScheme;
                    options.DefaultForbidScheme = PersonalTokenAuthentication.SelectorScheme;
                });
                services.PostConfigure<Microsoft.AspNetCore.Authentication.PolicySchemeOptions>(PersonalTokenAuthentication.SelectorScheme,
                    options => options.ForwardDefaultSelector = context =>
                        PersonalTokenFormat.LooksLikeToken(PersonalTokenAuthentication.BearerValue(context.Request))
                            ? PersonalTokenAuthentication.Scheme : TestAuthenticationHandler.AuthenticationSchemeName);
                services.AddHttpClient(HttpAccessSnapshotSource.ClientName).ConfigurePrimaryHttpMessageHandler(() => tokens);
            }
        };
    }
    private readonly FakeAccessTokens tokens = new();
    private RidingSession live = null!;
    private RidingSession earlier = null!;
    private SimpleStatisticsItemConfig config = null!;
    private StatsProfile profile = null!;

    public async Task InitializeAsync()
    {
        await factory.InitializeDatabaseAsync();
        profile = new StatsProfile { UserId = rider, ProfileName = "Me", IsPublic = false };
        config = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = lap, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid()
        };
        earlier = Session(rider, now.AddHours(-3), now.AddHours(-2));
        live = Session(rider, now.AddMinutes(-10), now.AddMinutes(-1));
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(profile, new StatsProfile { UserId = other, ProfileName = "Other", IsPublic = true });
        otherLive = Session(other, now.AddMinutes(-5), now.AddMinutes(-1));
        storage.AddRange(earlier, live, otherLive, Sample(otherLive, now.AddMinutes(-4), 19.5));
        storage.AddRange(Sample(earlier, now.AddHours(-2).AddSeconds(-20), 20), Sample(live, now.AddMinutes(-2), 22.2),
            Sample(live, now.AddMinutes(-3), 23));
        storage.Add(Entry(live, now.AddMinutes(-2).AddSeconds(22.2), 22.2));
        await storage.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task SessionReadReturnsTheLiveSessionWithItsSamplesAndOwnResults()
    {
        using var client = Client(rider);

        var response = await client.GetAsync($"{Root}/session");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<RiderLiveSessionDTO>(Json))!;
        Assert.Equal(live.Id, body.Session.Id);
        Assert.Equal([TimeSpan.FromSeconds(23), TimeSpan.FromSeconds(22.2)], body.Samples.Select(s => s.Duration)); // by end time
        var entry = Assert.Single(body.Entries);
        Assert.Equal(("Lap", 250d), (entry.ItemName, entry.ItemDistanceMetres));
        Assert.Equal(body.Samples[^1].TimeEnd, body.Latest);

        // since: only what ended after it; If-None-Match: 304 while nothing changed.
        var since = Uri.EscapeDataString(body.Samples[0].TimeEnd.ToString("O"));
        var newer = (await client.GetFromJsonAsync<RiderLiveSessionDTO>($"{Root}/session?since={since}", Json))!;
        Assert.Equal(TimeSpan.FromSeconds(22.2), Assert.Single(newer.Samples).Duration);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, $"{Root}/session");
        conditional.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(conditional)).StatusCode);
    }

    [Fact]
    public async Task ASessionThatChangedHandsShowsTheOwnersSplitsAndClosesAfterThem()
    {
        async Task HandOverAsync(DateTime until)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Set<RidingSession>().Single(s => s.Id == live.Id).OwnedUntil = until;
            await storage.SaveChangesAsync();
        }
        // The split that began three minutes ago is the rider's, the one a minute later is the next owner's.
        await HandOverAsync(now.AddMinutes(-2.5));
        using var client = Client(rider);
        using var coaching = Client(coach, rider);
        foreach (var (reader, route) in new[] { (client, $"{Root}/session"), (coaching, $"/api/statistics/riders/{rider}/live/session") })
        {
            var body = (await reader.GetFromJsonAsync<RiderLiveSessionDTO>(route, Json))!;
            Assert.Equal(TimeSpan.FromSeconds(23), Assert.Single(body.Samples).Duration);
            Assert.Equal(250, body.Session.DistanceMetres);
            Assert.Equal(body.Samples[0].TimeEnd, body.Session.TimeEnd);
        }

        // With no split of their own the session ended at its start for them: still open here, as its gap has not passed.
        await HandOverAsync(now.AddMinutes(-9));
        Assert.Empty((await client.GetFromJsonAsync<RiderLiveSessionDTO>($"{Root}/session", Json))!.Samples);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Set<RidingSession>().Single(s => s.Id == live.Id).SessionGap = TimeSpan.FromMinutes(5);
            await storage.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync($"{Root}/session")).StatusCode); // though the next owner rides on
    }

    [Fact]
    public async Task SessionReadIsEmptyWithoutALiveSessionAndNeedsSignIn()
    {
        using var nobody = Client(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await nobody.GetAsync($"{Root}/session")).StatusCode);

        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Root}/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Root)).StatusCode);
    }

    [Fact]
    public async Task StreamSendsTheSessionThenNewAndRevisedRowsOnHints()
    {
        using var client = Client(rider);
        await factory.LiveHints.Subscribed.WaitAsync(TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(Root, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        await using var events = SseParser.Create(stream).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);

        var session = await NextAsync(events, RiderLiveEvents.Session);
        Assert.Equal(live.Id, Parse<RiderLiveSessionStateDTO>(session).Session!.Id);
        var first = await NextAsync(events, RiderLiveEvents.Sample);
        Assert.Equal(TimeSpan.FromSeconds(23), Parse<RiderLiveSampleDTO>(first).Duration);
        Assert.Equal(TimeSpan.FromSeconds(22.2), Parse<RiderLiveSampleDTO>(await NextAsync(events, RiderLiveEvents.Sample)).Duration);
        Assert.Equal(live.Id, Parse<RiderLiveEntryDTO>(await NextAsync(events, RiderLiveEvents.Entry)).SessionId);
        Assert.Equal(RiderLiveEvents.Heartbeat, (await NextAsync(events, null)).EventType); // nothing new

        // A new lap arrives: only it is sent.
        var added = Sample(live, now.AddSeconds(-30), 21.5);
        Guid removed;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(added);
            await storage.SaveChangesAsync();
        }
        await factory.LiveHints.PublishAsync([new RiderLiveHint(rider, now)], CancellationToken.None);
        var next = await NextAsync(events, RiderLiveEvents.Sample);
        var sent = Parse<RiderLiveSampleDTO>(next);
        Assert.Equal(added.Id, sent.Id);
        Assert.Equal(sent.TimeEnd, DateTimeOffset.Parse(next.EventId!)); // the event id is the row's end time

        // A late passing rebuilt a sample: its removal is announced.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var sample = storage.Set<Sample>().Single(s => s.Id == added.Id);
            removed = sample.Id;
            storage.Remove(sample);
            await storage.SaveChangesAsync();
        }
        await factory.LiveHints.PublishAsync([new RiderLiveHint(rider, now)], CancellationToken.None);
        var revised = Parse<RiderLiveRevisedDTO>(await NextAsync(events, RiderLiveEvents.Revised));
        Assert.Equal([removed], revised.RemovedSampleIds);
        Assert.Empty(revised.RemovedEntryIds);

        // A hint for someone else wakes nothing here.
        await factory.LiveHints.PublishAsync([new RiderLiveHint(other, now)], CancellationToken.None);
        Assert.Equal(RiderLiveEvents.Heartbeat, (await NextAsync(events, null)).EventType);

        // One stream per user is allowed in this test.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync(Root, HttpCompletionOption.ResponseHeadersRead)).StatusCode);
    }

    [Fact]
    public async Task LiveTimingSwitchedOffHidesTheLiveSessionFromAllButPlatformAdminsUntilSwitchedBackOn()
    {
        factory.Visibility.LiveTimingOff[Facility] = true;
        try
        {
            // Reads: 403 with the live timing problem code for the rider; platform admins always see live times.
            using var client = Client(rider);
            await AssertLiveTimingOff(client);
            using var admin = Client(rider);
            admin.DefaultRequestHeaders.Add("X-Test-Role", "velotime.admin");
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Root}/session")).StatusCode);
            // A rider without a live session is not affected.
            using var nobody = Client(Guid.NewGuid());
            Assert.Equal(HttpStatusCode.NoContent, (await nobody.GetAsync($"{Root}/session")).StatusCode);

            // The stream says live timing is off, without rows, then shows the session once it is back on.
            await factory.LiveHints.Subscribed.WaitAsync(TimeSpan.FromSeconds(10));
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var response = await client.GetAsync(Root, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
            await using var events = SseParser.Create(stream).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);
            var off = Parse<RiderLiveSessionStateDTO>(await NextAsync(events, RiderLiveEvents.Session));
            Assert.Null(off.Session);
            Assert.Equal(Facility, off.LiveTimingOffFacilityId);
            Assert.Equal(RiderLiveEvents.Heartbeat, (await NextAsync(events, null)).EventType);

            factory.Visibility.LiveTimingOff.Clear();
            await factory.LiveHints.PublishAsync([new RiderLiveHint(rider, now)], CancellationToken.None);
            var on = Parse<RiderLiveSessionStateDTO>(await NextAsync(events, RiderLiveEvents.Session));
            Assert.Equal(live.Id, on.Session!.Id);
            Assert.Null(on.LiveTimingOffFacilityId);
            Assert.Equal(RiderLiveEvents.Sample, (await NextAsync(events, null)).EventType);
        }
        finally
        {
            factory.Visibility.LiveTimingOff.Clear();
        }
    }

    private static async Task AssertLiveTimingOff(HttpClient client)
    {
        using var response = await client.GetAsync($"{Root}/session");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("facility.live_timing_off", problem.GetProperty("code").GetString());
        Assert.Equal(Facility, problem.GetProperty("facilityId").GetGuid());
    }

    [Fact]
    public async Task StreamResumesAfterTheLastEventId()
    {
        using var client = Client(rider);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, Root);
        var firstSampleEnd = new DateTimeOffset(DateTime.SpecifyKind(now.AddMinutes(-3).AddSeconds(23), DateTimeKind.Utc));
        request.Headers.Add("Last-Event-ID", firstSampleEnd.UtcDateTime.ToString("O"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        await using var events = SseParser.Create(stream).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);

        await NextAsync(events, RiderLiveEvents.Session);
        Assert.Equal(TimeSpan.FromSeconds(22.2), Parse<RiderLiveSampleDTO>(await NextAsync(events, RiderLiveEvents.Sample)).Duration);
    }

    [Fact]
    public async Task CoachReadsAndStreamsNeedARiderViewGrant()
    {
        var routes = $"/api/statistics/riders/{rider:D}/live";
        using var stranger = Client(coach);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"{routes}/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(routes, HttpCompletionOption.ResponseHeadersRead)).StatusCode);

        using var self = Client(rider);
        Assert.Equal(live.Id, (await self.GetFromJsonAsync<RiderLiveSessionDTO>($"{routes}/session", Json))!.Session.Id);

        using var client = Client(coach, rider);
        var read = (await client.GetFromJsonAsync<RiderLiveSessionDTO>($"{routes}/session", Json))!;
        Assert.Equal(live.Id, read.Session.Id);
        Assert.All(read.Samples, s => Assert.Equal(rider, s.RiderId));

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(routes, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        await using var events = SseParser.Create(stream).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);
        var session = Parse<RiderLiveSessionStateDTO>(await NextAsync(events, RiderLiveEvents.Session));
        Assert.Equal((rider, live.Id), (session.RiderId, session.Session!.Id));
        Assert.Equal(rider, Parse<RiderLiveSampleDTO>(await NextAsync(events, RiderLiveEvents.Sample)).RiderId);

        // Coach streams count apart from own streams: one of each is allowed in this test.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync(routes, HttpCompletionOption.ResponseHeadersRead)).StatusCode);
        using var own = Client(coach);
        using var ownStream = await own.GetAsync(Root, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        Assert.Equal(HttpStatusCode.OK, ownStream.StatusCode);
    }

    [Fact]
    public async Task SquadStreamTagsEveryEventWithItsRiderAndChecksEachGrant()
    {
        const string squad = "/api/statistics/coach/live";
        using var partial = Client(coach, rider);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await partial.GetAsync($"{squad}?riders={rider:D},{other:D}", HttpCompletionOption.ResponseHeadersRead)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await partial.GetAsync(squad)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await partial.GetAsync($"{squad}?riders=nope")).StatusCode);
        var tooMany = string.Join(',', Enumerable.Range(0, RiderLiveOptions.MaxSquadRiders + 1).Select(_ => Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, (await partial.GetAsync($"{squad}?riders={tooMany}")).StatusCode);

        using var client = Client(coach, rider, other);
        await factory.LiveHints.Subscribed.WaitAsync(TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync($"{squad}?riders={rider:D},{other:D}", HttpCompletionOption.ResponseHeadersRead,
            cancel.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        await using var events = SseParser.Create(stream).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);

        // Both riders' sessions, then every rider's rows in end-time order.
        var sessions = new[] { await NextAsync(events, RiderLiveEvents.Session), await NextAsync(events, RiderLiveEvents.Session) }
            .Select(Parse<RiderLiveSessionStateDTO>).ToDictionary(s => s.RiderId, s => s.Session!.Id);
        Assert.Equal(new Dictionary<Guid, Guid> { [rider] = live.Id, [other] = otherLive.Id }, sessions);
        var rows = new List<SseItem<string>>();
        for (var i = 0; i < 4; i++) rows.Add(await NextAsync(events, null));
        Assert.Equal([RiderLiveEvents.Entry, RiderLiveEvents.Sample, RiderLiveEvents.Sample, RiderLiveEvents.Sample],
            rows.Select(r => r.EventType).Order());
        Assert.Equal(rows.Select(r => DateTimeOffset.Parse(r.EventId!)).Order(), rows.Select(r => DateTimeOffset.Parse(r.EventId!)));
        Assert.Equal(other, rows.Where(r => r.EventType == RiderLiveEvents.Sample).Select(Parse<RiderLiveSampleDTO>)
            .Single(s => s.SessionId == otherLive.Id).RiderId);

        // A hint for one rider sends only that rider's new row.
        var added = Sample(otherLive, now.AddSeconds(-40), 18.9);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(added);
            await storage.SaveChangesAsync();
        }
        await factory.LiveHints.PublishAsync([new RiderLiveHint(other, now)], CancellationToken.None);
        SseItem<string> next;
        do next = await NextAsync(events, null); while (next.EventType == RiderLiveEvents.Heartbeat);
        var sent = Parse<RiderLiveSampleDTO>(next);
        Assert.Equal((added.Id, other), (sent.Id, sent.RiderId));
    }

    [Fact]
    public async Task CoachedRidersListsGrantedRidersByName()
    {
        var unknown = Guid.NewGuid();
        using var client = Client(coach, rider, other, unknown);
        var riders = (await client.GetFromJsonAsync<List<RiderProfileDTO>>("/api/statistics/me/coached-riders", Json))!;
        Assert.Equal([(rider, "Me"), (other, "Other"), (unknown, "")], riders.Select(r => (r.UserId, r.ProfileName)));

        using var nobody = Client(Guid.NewGuid());
        Assert.Empty((await nobody.GetFromJsonAsync<List<RiderProfileDTO>>("/api/statistics/me/coached-riders", Json))!);
    }

    [Fact]
    public async Task CoachStreamEndsWhenTheGrantIsRevoked()
    {
        using var client = Client(coach, rider);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync($"/api/statistics/riders/{rider:D}/live", HttpCompletionOption.ResponseHeadersRead,
            cancel.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        await using var events = SseParser.Create(stream).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);
        await NextAsync(events, RiderLiveEvents.Session);

        access.Revoked = true;
        while (await events.MoveNextAsync()) Assert.NotEqual(RiderLiveEvents.Session, events.Current.EventType);
        Assert.False(cancel.IsCancellationRequested, "The stream should end on the grant re-check, not the test timeout.");
    }

    [Fact]
    public async Task PersonalTokenReadsTheLiveEndpointsOnly()
    {
        using var client = TokenClient(tokens.Issue(rider));
        Assert.Equal(live.Id, (await client.GetFromJsonAsync<RiderLiveSessionDTO>($"{Root}/session", Json))!.Session.Id);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/statistics/me/coached-riders")).StatusCode);
        // Resolved once through Access, then from the 30-second cache.
        Assert.Equal(1, tokens.Calls);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/statistics/me/session-items")).StatusCode);

        using var unknown = TokenClient($"vt_pat_{Guid.NewGuid():N}_secret");
        Assert.Equal(HttpStatusCode.Unauthorized, (await unknown.GetAsync($"{Root}/session")).StatusCode);
        using var unscoped = TokenClient(tokens.Issue(rider, scopes: []));
        Assert.Equal(HttpStatusCode.Forbidden, (await unscoped.GetAsync($"{Root}/session")).StatusCode);
        using var expired = TokenClient(tokens.Issue(rider, expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync($"{Root}/session")).StatusCode);
    }

    [Fact]
    public async Task PersonalTokenThatCannotBeCheckedIsUnavailableNotInvalid()
    {
        await using var down = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IPersonalTokenResolver, UnavailableTokenResolver>()));
        using var client = down.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Issue(rider));
        foreach (var path in new[] { $"{Root}/session", Root, $"/api/statistics/riders/{rider:D}/riding-sessions" })
        {
            using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(PersonalTokenAuthentication.UnavailableRetryAfter, response.Headers.RetryAfter?.Delta);
            Assert.Empty(response.Headers.WwwAuthenticate);
        }
    }

    [Fact]
    public async Task McpTokenReadsRiderRoutesForItsOwnerAndCoachedRidersOnly()
    {
        // docs/mcp-server-plan.md phase 1: the MCP server reads through /riders/{id}/... with mcp:read tokens.
        tokens.Coached[coach] = [rider];
        using var own = TokenClient(tokens.Issue(rider, scopes: [PersonalTokenScopes.McpRead]));
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync($"/api/statistics/riders/{rider:D}/riding-sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync($"/api/statistics/riders/{rider:D}/personal-bests")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync($"/api/statistics/riders/{rider:D}/live/session")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync("/api/statistics/me/coached-riders")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/riders/{other:D}/riding-sessions")).StatusCode);
        // Not opened for mcp:read: the /me routes, the live streams and anything that writes.
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync("/api/statistics/me/sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync("/api/statistics/me/live/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/riders/{rider:D}/live", HttpCompletionOption.ResponseHeadersRead)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/coach/live?riders={rider:D}", HttpCompletionOption.ResponseHeadersRead)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PutAsJsonAsync("/api/statistics/me/session-items", new { })).StatusCode);
        // Device data stays out of the MCP server (api/device-recording-contract.md).
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/riders/{rider:D}/riding-sessions/{live.Id:D}/device-data")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/me/sessions/{live.Id:D}/device-data")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/riders/{rider:D}/power-bests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync("/api/statistics/me/power-bests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/riders/{rider:D}/riding-sessions/{live.Id:D}/steady-efforts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"/api/statistics/me/sessions/{live.Id:D}/steady-efforts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PutAsJsonAsync($"/api/statistics/me/sessions/{live.Id:D}/total-mass", new { totalMass = 80 })).StatusCode);

        using var coaching = TokenClient(tokens.Issue(coach, scopes: [PersonalTokenScopes.McpRead]));
        Assert.Equal(HttpStatusCode.OK, (await coaching.GetAsync($"/api/statistics/riders/{rider:D}/riding-sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coaching.GetAsync($"/api/statistics/riders/{other:D}/personal-bests")).StatusCode);

        // A live:read token does not open the MCP reads.
        using var liveOnly = TokenClient(tokens.Issue(rider));
        Assert.Equal(HttpStatusCode.Forbidden, (await liveOnly.GetAsync($"/api/statistics/riders/{rider:D}/riding-sessions")).StatusCode);
    }

    [Fact]
    public async Task PersonalTokenFollowsOnlyRidersWhoGrantedItsOwner()
    {
        tokens.Coached[coach] = [rider];
        using var client = TokenClient(tokens.Issue(coach));
        Assert.Equal(live.Id, (await client.GetFromJsonAsync<RiderLiveSessionDTO>($"/api/statistics/riders/{rider:D}/live/session", Json))!.Session.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/statistics/riders/{other:D}/live/session")).StatusCode);
        var riders = (await client.GetFromJsonAsync<List<RiderProfileDTO>>("/api/statistics/me/coached-riders", Json))!;
        Assert.Equal([rider], riders.Select(r => r.UserId));
    }

    [Fact]
    public async Task PersonalTokenStreamEndsWhenTheTokenIsRevoked()
    {
        var token = tokens.Issue(rider);
        using var client = TokenClient(token);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(Root, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        await using var events = SseParser.Create(stream).EnumerateAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);
        await NextAsync(events, RiderLiveEvents.Session);

        // Access marks the token revoked and evicts the services' cached resolution.
        tokens.Revoke(token);
        Assert.True(PersonalTokenFormat.TryParse(token, out var id, out _));
        await factory.Services.GetRequiredService<Microsoft.Extensions.Caching.Hybrid.HybridCache>()
            .RemoveAsync(AccessCacheKeys.PersonalToken(id));
        while (await events.MoveNextAsync()) Assert.NotEqual(RiderLiveEvents.Session, events.Current.EventType);
        Assert.False(cancel.IsCancellationRequested, "The stream should end on the token re-check, not the test timeout.");
    }

    private HttpClient TokenClient(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return client;
    }

    private static async Task<SseItem<string>> NextAsync(IAsyncEnumerator<SseItem<string>> events, string? type)
    {
        Assert.True(await events.MoveNextAsync(), "The stream ended early.");
        if (type is not null) Assert.Equal(type, events.Current.EventType);
        return events.Current;
    }

    private static T Parse<T>(SseItem<string> item) => JsonSerializer.Deserialize<T>(item.Data, Json)!;

    private HttpClient Client(Guid subject, params Guid[] coached)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject.ToString());
        foreach (var rider in coached)
            client.DefaultRequestHeaders.Add("X-Test-Grant", $"{AccessPermissions.RiderView}|{AccessObjectTypes.Rider}|{rider:D}");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return client;
    }

    private static RidingSession Session(Guid owner, DateTime start, DateTime end) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = Facility, StartPassingId = Guid.NewGuid(),
        EndPassingId = Guid.NewGuid(), TimeStart = start, TimeEnd = end, PassingCount = 3, SampleCount = 2,
        DistanceMetres = 500, MovingTime = end - start, MaxSpeed = 12, ValidEntryCount = 1, StatsProfileUserId = owner
    };

    private static Sample Sample(RidingSession session, DateTime start, double seconds) => new()
    {
        Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id,
        TransponderId = session.TransponderId, CoursePointStartId = Guid.NewGuid(),
        CoursePointEndId = Guid.NewGuid(), TimeStart = start, TimeEnd = start.AddSeconds(seconds),
        Duration = TimeSpan.FromSeconds(seconds), Distance = 250, Speed = 250 / seconds, ClosedLoopDistanceMetres = 250
    };

    private StatisticsEntry Entry(RidingSession session, DateTime end, double seconds) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = lap, StatisticsItemConfig = config, StatsProfile = profile,
        TransponderId = session.TransponderId, Facility = new() { Id = session.FacilityId }, SessionId = session.Id,
        TimeStart = end.AddSeconds(-seconds), TimeEnd = end, Duration = TimeSpan.FromSeconds(seconds),
        Speed = 250 / seconds, DistanceMetres = 250, IsValid = true
    };

    /// <summary>The test principal's grants until <see cref="Revoked"/> is set, then none (a coach grant was revoked).</summary>
    private sealed class RevocableAccessSource(FakeAccessTokens tokens) : IAccessSnapshotSource
    {
        public volatile bool Revoked;

        public Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
        {
            var id = AdministrationAuthorization.UserId(user) ?? Guid.Empty;
            if (Revoked) return Task.FromResult(AccessSnapshotDTO.Empty(id));
            if (!PersonalTokenAuthentication.IsPersonalToken(user)) return Task.FromResult(LegacyTestAccess.Snapshot(user));
            // A personal token's grants are its owner's, as Access answers them for the token.
            var snapshot = AccessSnapshotDTO.Empty(id);
            snapshot.Permissions = tokens.Coached.GetValueOrDefault(id, [])
                .Select(rider => new AccessPermissionEntry(AccessPermissions.RiderView, AccessObjectTypes.Rider, rider)).ToList();
            return Task.FromResult(snapshot);
        }

        public bool Cacheable => false;
    }

    /// <summary>Access cannot be asked about any token.</summary>
    private sealed class UnavailableTokenResolver : IPersonalTokenResolver
    {
        public Task<PersonalTokenIdentityDTO?> ResolveAsync(string token, CancellationToken cancellationToken) =>
            throw new PersonalTokenUnavailableException("Access unreachable.");
    }

    /// <summary>Access's <c>GET /api/access/me/token</c> for issued personal tokens; counts the lookups.</summary>
    private sealed class FakeAccessTokens : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PersonalTokenIdentityDTO> issued = new();
        private int calls;
        public int Calls => calls;
        public Dictionary<Guid, List<Guid>> Coached { get; } = [];

        public string Issue(Guid user, IReadOnlyList<string>? scopes = null, DateTimeOffset? expiresAt = null)
        {
            var id = Guid.NewGuid();
            var value = PersonalTokenFormat.Format(id, Convert.ToHexString(Guid.NewGuid().ToByteArray()));
            issued[value] = new PersonalTokenIdentityDTO(id, user, scopes ?? [PersonalTokenScopes.LiveRead], expiresAt);
            return value;
        }

        public void Revoke(string value) => issued.TryRemove(value, out _);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath != AccessRoutes.MyPersonalToken)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            Interlocked.Increment(ref calls);
            var value = request.Headers.Authorization?.Parameter ?? "";
            return Task.FromResult(issued.TryGetValue(value, out var identity) && (identity.ExpiresAt is not { } end || end > DateTimeOffset.UtcNow)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(identity) }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }
}
