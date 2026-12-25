using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Displays.Interface;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Displays;
using VeloTime.WebUI.Mud.Endpoints;
using VeloTime.WebUI.Mud.Services;
using static VeloTime.Platform.Test.FacilityLiveSamples;

namespace VeloTime.Platform.Test;

/// <summary>The WebUI relay of the public facility live stream: one upstream per facility, a snapshot first for everyone.</summary>
public sealed class FacilityLiveRelayTests
{
    private static readonly Guid Facility = Guid.NewGuid();
    private static readonly IPAddress Address = IPAddress.Parse("203.0.113.7");
    private static readonly Guid Ada = Guid.NewGuid(), Bea = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private readonly Upstream upstream = new();

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
        {
            BaseAddress = new("http://statistics.test/"), Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>The system clock, whose ten-second timers (the wait for a snapshot) fire at once.</summary>
    private sealed class Impatient : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime == FacilityLiveRelay.SnapshotTimeout ? TimeSpan.FromMilliseconds(50) : dueTime, period);
    }

    private FacilityLiveRelay Relay(TimeProvider? time = null) => new(new Clients(upstream), time ?? TimeProvider.System,
        Options.Create(new FacilityLiveRelayOptions()), NullLogger<FacilityLiveRelay>.Instance);

    private static FacilityLiveSampleDTO Sample(Guid session, DateTimeOffset end, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), session, Finish, Sprint, end.AddSeconds(-15), end, TimeSpan.FromSeconds(15), 200, 13.3, Track.LayoutId, 250);

    private static string Snapshot(FacilityLiveRiderDTO[] riders, params FacilityLiveSampleDTO[] samples) =>
        Event(FacilityLiveEvents.Snapshot, new FacilityLiveSnapshotDTO(Facility, Now, TimeSpan.FromMinutes(2), riders, samples, []));

    private static async Task<RiderLiveMessage> Next(FacilityLiveSubscription viewer) =>
        await viewer.Events.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

    private static FacilityLiveSnapshotDTO Read(RiderLiveMessage message)
    {
        Assert.Equal(FacilityLiveEvents.Snapshot, message.EventType);
        return JsonSerializer.Deserialize<FacilityLiveSnapshotDTO>(message.Data, JsonSerializerOptions.Web)!;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25);
        Assert.True(done());
    }

    [Fact]
    public async Task ViewersShareOneUpstreamAndALateOneStartsWithWhatIsOnTrackNow()
    {
        FacilityLiveSampleDTO revised = Sample(Ada, Now.AddSeconds(-20)), old = Sample(Ada, Now.AddMinutes(-5)), beas = Sample(Bea, Now.AddSeconds(-9));
        upstream.Opening = Snapshot([new(Ada, "Ada", Now.AddMinutes(-9)), new(Bea, "Bea", Now.AddMinutes(-8))], old, revised, beas);
        using var relay = Relay();
        using var first = await relay.OpenAsync(Facility, Address, default);
        // The sample from before the window is left out.
        Assert.Equal(2, Read(await Next(first)).Samples.Count);

        var latest = Sample(Ada, Now);
        await upstream.Send(Event(FacilityLiveEvents.Sample, latest));
        await upstream.Send(Event(FacilityLiveEvents.Revised, new FacilityLiveRevisedDTO([revised.Id], [])));
        await upstream.Send(Event(FacilityLiveEvents.Left, new FacilityLiveRiderLeftDTO(Bea)));
        await upstream.Send(Event(FacilityLiveEvents.Rider, new FacilityLiveRiderDTO(Ada, "Ada L", Now.AddMinutes(-9)) { LapCount = 12 }));
        foreach (var type in new[] { FacilityLiveEvents.Sample, FacilityLiveEvents.Revised, FacilityLiveEvents.Left, FacilityLiveEvents.Rider })
            Assert.Equal(type, (await Next(first)).EventType);

        using var second = await relay.OpenAsync(Facility, Address, default);
        var snapshot = Read(await Next(second));
        Assert.Equal((Facility, TimeSpan.FromMinutes(2)), (snapshot.FacilityId, snapshot.Window));
        Assert.True(snapshot.AsOfUtc >= Now);
        Assert.Equal([("Ada L", (int?)12)], snapshot.Riders.Select(rider => (rider.ProfileName, rider.LapCount)));
        Assert.Equal([latest.Id], snapshot.Samples.Select(sample => sample.Id));
        var request = Assert.Single(upstream.Requests);
        Assert.Equal($"/api/statistics/public/facilities/{Facility}/live", request.RequestUri!.AbsolutePath);
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public async Task TheUpstreamClosesWithTheLastViewer()
    {
        upstream.Opening = Snapshot([]);
        using var relay = Relay();
        var first = await relay.OpenAsync(Facility, Address, default);
        var second = await relay.OpenAsync(Facility, Address, default);
        first.Dispose();
        first.Dispose();
        Assert.Equal(1, relay.RunningFeeds);
        second.Dispose();
        Assert.Equal(0, relay.RunningFeeds);
        using var again = await relay.OpenAsync(Facility, Address, default);
        Assert.Equal(2, upstream.Requests.Count);
    }

    [Fact]
    public async Task AnEndedUpstreamIsOpenedAgainAndItsSnapshotReachesTheViewersWhoStayed()
    {
        upstream.Opening = Snapshot([new(Ada, "Ada", Now)]);
        using var relay = Relay();
        using var viewer = await relay.OpenAsync(Facility, Address, default);
        Assert.Equal("Ada", Read(await Next(viewer)).Riders.Single().ProfileName);
        upstream.Opening = Snapshot([new(Bea, "Bea", Now)]);
        await upstream.Streams[0].Writer.CompleteAsync();
        Assert.Equal("Bea", Read(await Next(viewer)).Riders.Single().ProfileName);
        Assert.Equal(2, upstream.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ARefusalReachesTheViewerAndEndsTheStreamsOfThoseWatching(HttpStatusCode status)
    {
        upstream.Opening = Snapshot([]);
        using var relay = Relay();
        using var watching = await relay.OpenAsync(Facility, Address, default);
        await Next(watching);
        // Switched off while someone watches: the Statistics API ends the stream and refuses the next one.
        upstream.Status = status;
        await upstream.Streams[0].Writer.CompleteAsync();
        await watching.Events.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, relay.RunningFeeds);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => relay.OpenAsync(Facility, Address, default));
        Assert.Equal(status, refused.StatusCode);
    }

    [Fact]
    public async Task ASlowViewerIsCutOffAndTheOthersCarryOn()
    {
        upstream.Opening = Snapshot([new(Ada, "Ada", Now)]);
        using var relay = Relay();
        using var slow = await relay.OpenAsync(Facility, Address, default);
        using var other = await relay.OpenAsync(Facility, Address, default);
        await Next(other);
        for (var i = 0; i < FacilityLiveSubscription.MaxPending + 10; i++)
        {
            await upstream.Send(Event(FacilityLiveEvents.Heartbeat, new { }));
            await Next(other);
        }
        while (slow.Events.TryRead(out _)) { }
        Assert.True(slow.Events.Completion.IsCompleted);
        Assert.False(other.Events.Completion.IsCompleted);
    }

    [Fact]
    public async Task ASnapshotIsDatedWhenItIsSentNotWhenTheUpstreamLastRead()
    {
        // Another replica was watching already, so the Statistics API answered with a read 15 s old.
        var sample = Sample(Ada, Now.AddSeconds(-15));
        upstream.Opening = Event(FacilityLiveEvents.Snapshot, new FacilityLiveSnapshotDTO(Facility, Now.AddSeconds(-15), TimeSpan.FromMinutes(2),
            [new(Ada, "Ada", Now.AddMinutes(-9))], [sample], []));
        using var relay = Relay();
        using var viewer = await relay.OpenAsync(Facility, Address, default);
        var snapshot = Read(await Next(viewer));
        Assert.True(snapshot.AsOfUtc >= Now);
        Assert.Equal([sample.Id], snapshot.Samples.Select(row => row.Id));
    }

    private sealed class Stopped : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = FacilityLiveRelayTests.Now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task BrowsersThatJoinTogetherShareOneSnapshotUntilSomethingChanges()
    {
        upstream.Opening = Snapshot([new(Ada, "Ada", Now)]);
        var time = new Stopped();
        using var relay = Relay(time);
        using var first = await relay.OpenAsync(Facility, Address, default);
        using var second = await relay.OpenAsync(Facility, Address, default);
        var shared = (await Next(first)).Data;
        Assert.Same(shared, (await Next(second)).Data);

        await upstream.Send(Event(FacilityLiveEvents.Rider, new FacilityLiveRiderDTO(Bea, "Bea", Now)));
        await Next(first);
        using var third = await relay.OpenAsync(Facility, Address, default);
        var changed = await Next(third);
        Assert.Equal(2, Read(changed).Riders.Count);

        time.Now += FacilityLiveRelay.SharedSnapshotAge;
        using var fourth = await relay.OpenAsync(Facility, Address, default);
        Assert.Equal(time.Now, Read(await Next(fourth)).AsOfUtc);
    }

    [Fact]
    public async Task WithoutASnapshotInTimeTheRouteAnswers503AndLeavesNoFeed()
    {
        await using var app = await App(new Impatient());
        using var response = await app.GetTestClient().GetAsync($"/bff/facilities/{Facility}/live");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(30)), (response.StatusCode, response.Headers.RetryAfter!.Delta));
        Assert.Equal(0, app.Services.GetRequiredService<FacilityLiveRelay>().RunningFeeds);
    }

    [Fact]
    public async Task AFullReplicaAnswers429UntilSomeoneLeaves()
    {
        upstream.Opening = Snapshot([]);
        await using var app = await App();
        var relay = app.Services.GetRequiredService<FacilityLiveRelay>();
        var viewers = new List<FacilityLiveSubscription>();
        for (var i = 0; i < FacilityLiveRelay.MaxViewers; i++) viewers.Add(await relay.OpenAsync(Facility, Address, default));
        using var response = await app.GetTestClient().GetAsync($"/bff/facilities/{Facility}/live");
        Assert.Equal((HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(30)), (response.StatusCode, response.Headers.RetryAfter!.Delta));
        viewers[0].Dispose();
        using (await relay.OpenAsync(Facility, Address, default)) { }
        viewers.ForEach(viewer => viewer.Dispose());
        Assert.Equal(0, relay.RunningFeeds);
    }

    [Fact]
    public async Task OneAddressIsLimitedOverAllFacilitiesUntilAStreamCloses()
    {
        upstream.Opening = Snapshot([]);
        await using var app = await App(perAddress: 2);
        var relay = app.Services.GetRequiredService<FacilityLiveRelay>();
        var first = await relay.OpenAsync(Facility, Address, default);
        using var second = await relay.OpenAsync(Guid.NewGuid(), Address, default);

        // The same address, written as IPv6.
        using (var refused = await Get("::ffff:203.0.113.7"))
            Assert.Equal((HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(30)), (refused.StatusCode, refused.Headers.RetryAfter!.Delta));
        using (var other = await Get("203.0.113.8")) Assert.Equal(HttpStatusCode.OK, other.StatusCode);

        first.Dispose();
        first.Dispose();
        using (var again = await Get("203.0.113.7")) Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        async Task<HttpResponseMessage> Get(string address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/bff/facilities/{Facility}/live");
            request.Headers.Add("X-Test-Address", address);
            return await app.GetTestClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        }
    }

    [Fact]
    public async Task ARefusedStreamDoesNotCountForItsAddress()
    {
        upstream.Status = HttpStatusCode.Forbidden;
        await using var app = await App(perAddress: 1);
        for (var i = 0; i < 3; i++)
        {
            using var response = await app.GetTestClient().GetAsync($"/bff/facilities/{Facility}/live");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    /// <summary>The system clock, whose timers fire at once; it keeps the waits it was asked for.</summary>
    private sealed class Noting : TimeProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> Delays { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            // The wait for a snapshot keeps its ten seconds; the relay's retry delays pass at once.
            if (dueTime == FacilityLiveRelay.SnapshotTimeout) return base.CreateTimer(callback, state, dueTime, period);
            if (dueTime > TimeSpan.Zero) Delays.Enqueue(dueTime);
            return base.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : dueTime, period);
        }
    }

    [Fact]
    public async Task ASnapshotTheRelayCannotReadIsRetriedLessAndLessOften()
    {
        upstream.Opening = $"event: {FacilityLiveEvents.Snapshot}\ndata: null\n\n";
        var time = new Noting();
        using var relay = Relay(time);
        using var leaving = new CancellationTokenSource();
        var waiting = relay.OpenAsync(Facility, Address, leaving.Token);
        await Until(() => time.Delays.Count >= 5);
        Assert.Equal([2, 4, 8, 16, 30], time.Delays.Take(5).Select(delay => delay.TotalSeconds));
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    /// <summary>Riders with exact times: for signed-in users, and for a screen of that facility that the viewer may open.</summary>
    [Fact]
    public async Task ASignedOutViewerNeedsAScreenOfTheFacilityThatTheyMayOpen()
    {
        upstream.Opening = Snapshot([]);
        var displays = new DisplaySamples.FakeDisplaysApi(_ => null)
        {
            Access = slug => slug switch
            {
                "open" => new([], null, Facility),
                "other" => new([], null, Guid.NewGuid()),
                "unsaid" => new([], null),
                "keyed" => new([], DisplayNetworks.Hash("abcdefghjk"), Facility),
                _ => null
            }
        };
        await using var app = await App(displays: displays);

        foreach (var query in new[] { "?screen=open", "?screen=keyed&k=abcdefghjk" }) Assert.Equal(HttpStatusCode.OK, await Status(query));
        foreach (var query in new[] { "", "?screen=", "?screen=unknown", "?screen=other", "?screen=unsaid", "?screen=keyed", "?screen=keyed&k=abcdefghjm" })
            Assert.Equal(HttpStatusCode.Forbidden, await Status(query));
        displays.Override = _ => throw new HttpRequestException("Displays is down.");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Status("?screen=never-read"));

        async Task<HttpStatusCode> Status(string query)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/bff/facilities/{Facility}/live{query}");
            request.Headers.Add("X-Test-Signed-Out", "1");
            using var response = await app.GetTestClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            return response.StatusCode;
        }
    }

    private sealed class DisplaysClients(HttpMessageHandler statistics, HttpMessageHandler displays) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => name == DisplayContentReader.ClientName
            ? new(displays, disposeHandler: false) { BaseAddress = new("http://displays.test/") }
            : new Clients(statistics).CreateClient(name);
    }

    private async Task<WebApplication> App(TimeProvider? time = null, int? perAddress = null, HttpMessageHandler? displays = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IHttpClientFactory>(displays is null ? new Clients(upstream) : new DisplaysClients(upstream, displays));
        builder.Services.AddSingleton<DisplayAccessRules>();
        builder.Services.AddSingleton(time ?? TimeProvider.System);
        builder.Services.Configure<FacilityLiveRelayOptions>(options => options.MaxStreamsPerAddress = perAddress);
        builder.Services.AddSingleton<FacilityLiveRelay>();
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.Use((http, next) =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(http.Request.Headers["X-Test-Address"].FirstOrDefault() ?? "203.0.113.7");
            if (!http.Request.Headers.ContainsKey("X-Test-Signed-Out"))
                http.User = new(new System.Security.Claims.ClaimsIdentity([], "test"));
            return next(http);
        });
        app.MapFacilityLiveEndpoints();
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task TheRouteStreamsTheEventsAndLeavesTheFeedWhenTheBrowserGoes()
    {
        upstream.Opening = Snapshot([new(Ada, "Ada", Now)]);
        await using var app = await App();
        using (var response = await app.GetTestClient().GetAsync($"/bff/facilities/{Facility}/live", HttpCompletionOption.ResponseHeadersRead))
        {
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.False(response.Headers.Contains("Set-Cookie"));
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            Assert.Equal("event: snapshot", await reader.ReadLineAsync());
            Assert.Contains("\"profileName\":\"Ada\"", await reader.ReadLineAsync());
            await reader.ReadLineAsync();
            await upstream.Send(Event(FacilityLiveEvents.Heartbeat, new { }));
            Assert.Equal("event: heartbeat", await reader.ReadLineAsync());
        }
        await Until(() => app.Services.GetRequiredService<FacilityLiveRelay>().RunningFeeds == 0);
    }

    [Fact]
    public async Task TheRouteAnswersTheRefusal()
    {
        upstream.Status = HttpStatusCode.Forbidden;
        await using var app = await App();
        using var response = await app.GetTestClient().GetAsync($"/bff/facilities/{Facility}/live");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.GetTestClient().GetAsync("/bff/facilities/x/live")).StatusCode);
    }

    [Fact]
    public async Task AStoppingHostEndsItsStreams()
    {
        upstream.Opening = Snapshot([]);
        await using var app = await App();
        using var response = await app.GetTestClient().GetAsync($"/bff/facilities/{Facility}/live", HttpCompletionOption.ResponseHeadersRead);
        app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        Assert.StartsWith("event: snapshot", await response.Content.ReadAsStringAsync().WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
