using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Endpoints;
using VeloTime.WebUI.Mud.Services;
using static VeloTime.Platform.Test.FacilityLiveSamples;

namespace VeloTime.Platform.Test;

/// <summary>The WebUI relay of the public facility live stream: one upstream per facility, a snapshot first for everyone.</summary>
public sealed class FacilityLiveRelayTests
{
    private static readonly Guid Facility = Guid.NewGuid();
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

    private FacilityLiveRelay Relay() => new(new Clients(upstream), TimeProvider.System, NullLogger<FacilityLiveRelay>.Instance);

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
        using var first = await relay.OpenAsync(Facility, default);
        Assert.Equal(3, Read(await Next(first)).Samples.Count);

        var latest = Sample(Ada, Now);
        await upstream.Send(Event(FacilityLiveEvents.Sample, latest));
        await upstream.Send(Event(FacilityLiveEvents.Revised, new FacilityLiveRevisedDTO([revised.Id], [])));
        await upstream.Send(Event(FacilityLiveEvents.Left, new FacilityLiveRiderLeftDTO(Bea)));
        await upstream.Send(Event(FacilityLiveEvents.Rider, new FacilityLiveRiderDTO(Ada, "Ada L", Now.AddMinutes(-9))));
        foreach (var type in new[] { FacilityLiveEvents.Sample, FacilityLiveEvents.Revised, FacilityLiveEvents.Left, FacilityLiveEvents.Rider })
            Assert.Equal(type, (await Next(first)).EventType);

        using var second = await relay.OpenAsync(Facility, default);
        var snapshot = Read(await Next(second));
        Assert.Equal((Facility, TimeSpan.FromMinutes(2)), (snapshot.FacilityId, snapshot.Window));
        Assert.True(snapshot.AsOfUtc >= Now);
        Assert.Equal(["Ada L"], snapshot.Riders.Select(rider => rider.ProfileName));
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
        var first = await relay.OpenAsync(Facility, default);
        var second = await relay.OpenAsync(Facility, default);
        first.Dispose();
        first.Dispose();
        Assert.Equal(1, relay.RunningFeeds);
        second.Dispose();
        Assert.Equal(0, relay.RunningFeeds);
        using var again = await relay.OpenAsync(Facility, default);
        Assert.Equal(2, upstream.Requests.Count);
    }

    [Fact]
    public async Task AnEndedUpstreamIsOpenedAgainAndItsSnapshotReachesTheViewersWhoStayed()
    {
        upstream.Opening = Snapshot([new(Ada, "Ada", Now)]);
        using var relay = Relay();
        using var viewer = await relay.OpenAsync(Facility, default);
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
        using var watching = await relay.OpenAsync(Facility, default);
        await Next(watching);
        // Switched off while someone watches: the Statistics API ends the stream and refuses the next one.
        upstream.Status = status;
        await upstream.Streams[0].Writer.CompleteAsync();
        await watching.Events.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, relay.RunningFeeds);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => relay.OpenAsync(Facility, default));
        Assert.Equal(status, refused.StatusCode);
    }

    [Fact]
    public async Task ASlowViewerIsCutOffAndTheOthersCarryOn()
    {
        upstream.Opening = Snapshot([new(Ada, "Ada", Now)]);
        using var relay = Relay();
        using var slow = await relay.OpenAsync(Facility, default);
        using var other = await relay.OpenAsync(Facility, default);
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

    private async Task<WebApplication> App()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IHttpClientFactory>(new Clients(upstream));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<FacilityLiveRelay>();
        builder.Services.AddAuthorization();
        var app = builder.Build();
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
