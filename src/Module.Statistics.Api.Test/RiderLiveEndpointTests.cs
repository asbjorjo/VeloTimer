using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Live;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>The live rider feed (docs/live-rider-feed-plan.md phase 1): the live session read and the SSE stream.</summary>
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
    private readonly DateTime now = DateTime.UtcNow;
    private readonly StatisticsItem lap = new() { Id = Guid.NewGuid(), Name = "Lap", Distance = 250 };
    private readonly StatisticsApiFactory factory = new()
    {
        ConfigureAdditionalServices = services => services.Configure<RiderLiveOptions>(options =>
        {
            options.HeartbeatInterval = TimeSpan.FromSeconds(1);
            options.CoalesceDelay = TimeSpan.Zero;
            options.MaxStreamsPerUser = 1;
        })
    };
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
        storage.AddRange(earlier, live, Session(other, now.AddMinutes(-5), now.AddMinutes(-1)));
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

    private static async Task<SseItem<string>> NextAsync(IAsyncEnumerator<SseItem<string>> events, string? type)
    {
        Assert.True(await events.MoveNextAsync(), "The stream ended early.");
        if (type is not null) Assert.Equal(type, events.Current.EventType);
        return events.Current;
    }

    private static T Parse<T>(SseItem<string> item) => JsonSerializer.Deserialize<T>(item.Data, Json)!;

    private HttpClient Client(Guid subject)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject.ToString());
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
        TransponderId = session.TransponderId, FacilityId = session.FacilityId, CoursePointStartId = Guid.NewGuid(),
        CoursePointEndId = Guid.NewGuid(), TimeStart = start, TimeEnd = start.AddSeconds(seconds),
        Duration = TimeSpan.FromSeconds(seconds), Distance = 250, Speed = 250 / seconds, ClosedLoopDistanceMetres = 250
    };

    private StatisticsEntry Entry(RidingSession session, DateTime end, double seconds) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = lap, StatisticsItemConfig = config, StatsProfile = profile,
        TransponderId = session.TransponderId, FacilityId = session.FacilityId, SessionId = session.Id,
        TimeStart = end.AddSeconds(-seconds), TimeEnd = end, Duration = TimeSpan.FromSeconds(seconds),
        Speed = 250 / seconds, DistanceMetres = 250, IsValid = true
    };
}
