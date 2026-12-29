using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using ZiggyCreatures.Caching.Fusion;
using FacilitiesClient = VeloTime.Module.Facilities.Client;
using StatisticsClient = VeloTime.Module.Statistics.Client;
using NotificationsClient = VeloTime.Module.Notifications.Client;
using ConditionsClient = VeloTime.Module.Conditions.Client;
using ChallengesClient = VeloTime.Module.Challenges.Client;

namespace VeloTime.Module.Displays.Api.Test;

/// <summary>
/// Programmable Statistics and Facilities APIs behind the generated clients. Responses are written as the APIs
/// serialize them (camelCase, TimeSpan in "c" format). Routes listed in <see cref="Failing"/> answer 503.
/// </summary>
public sealed class FakeDependencies : HttpMessageHandler
{
    public static readonly Guid FacilityId = Guid.Parse("8b7c1d8e-0000-4000-8000-000000000001");
    public static readonly Guid Item200 = Guid.Parse("0f000000-0000-4000-8000-000000000200");
    public static readonly Guid ItemLap = Guid.Parse("0f000000-0000-4000-8000-0000000001a9");

    public ConcurrentQueue<Uri> Requests { get; } = new();
    /// <summary>Route names: latest, leaderboard, lap-totals, activity, discovery, facility, layouts, current (conditions), challenge.</summary>
    public ConcurrentDictionary<string, bool> Failing { get; } = new();
    public string? FacilityName { get; set; } = "Sola Arena";
    public string FacilitySport { get; set; } = "TrackCycling";
    /// <summary>Items with a public configuration at <see cref="FacilityId"/>.</summary>
    public Dictionary<Guid, string> Items { get; } = new() { [Item200] = "200m", [ItemLap] = "Lap" };
    public bool LapItemAvailable { get; set; } = true;
    public List<object> Latest { get; } = [];
    /// <summary>The Notifications active list (route "active"), as the API serializes NotificationDTO.</summary>
    public List<object> Notices { get; } = [];
    /// <summary>The Conditions API's current conditions (route "current"), as it serializes FacilityConditionsDTO; null answers 404.</summary>
    public object? Conditions { get; set; } = new
    {
        facilityId = FacilityId, environment = "Indoor", time = "2026-11-29T08:00:00+00:00", updatedAt = "2026-11-29T08:12:00+00:00",
        pressure = 99790.0, pressureSeaLevel = 100240.0, temperature = 295.15, relativeHumidity = 0.5, temperatureSource = "Typical",
        outsideTemperature = 275.25, outsideRelativeHumidity = 0.77, windSpeed = 4.2, windFromDirection = 225.0,
        airDensity = 1.172, airDensityEstimated = true, airDensityMean = 1.181,
        attribution = new { text = "MET Norway", url = "https://www.met.no/en", licenseUrl = "https://creativecommons.org/licenses/by/4.0/" },
    };
    /// <summary>The Challenges API's challenge for screens (route "challenge"), as it serializes ScreenChallengeDTO; null answers 404.</summary>
    public object? Challenge { get; set; } = new
    {
        id = Guid.Parse("0c4a0000-0000-4000-8000-000000000001"), state = VeloTime.Module.Challenges.Interface.ChallengeState.Running, englishName = "Christmas laps", norwegianName = "Julerunder", metric = VeloTime.Module.Challenges.Interface.ChallengeMetric.Laps,
        itemName = (string?)null, from = "2026-11-23T23:00:00+00:00", to = "2026-11-30T23:00:00+00:00",
        goals = new[] { new { target = 100.0, reachedCount = 2 }, new { target = 300.0, reachedCount = 1 } }, riderCount = 4,
        rows = new[] { new { rank = 1, riderName = "Ada", score = 312.0, goalLevel = 2 }, new { rank = 2, riderName = "Bea", score = 104.0, goalLevel = 1 } }
    };
    /// <summary>The Facilities API's layouts (route "layouts"), as it serializes CourseLayoutDTO.</summary>
    public List<object> Layouts { get; } = [];
    /// <summary>A layout of three segments (Finish, Pursuit, 200 m), closed unless <paramref name="open"/>; Finish and 200 m are timed.</summary>
    public static object Layout(Guid id, bool inUse = true, bool outline = true, bool open = false)
    {
        object Point(string point, string name, bool timed) => new { id = point, name, timingPointId = timed ? Guid.NewGuid() : (Guid?)null };
        object finish = Point(PointFinish, "Finish", true), pursuit = Point(PointPursuit, "Pursuit", false), sprint = Point(PointSprint, "200 m", true);
        var segments = new List<object>
        {
            new { id = Guid.NewGuid(), order = 2, length = 75.0, start = pursuit, end = sprint },
            new { id = Guid.NewGuid(), order = 1, length = 125.0, start = finish, end = pursuit },
        };
        if (!open) segments.Add(new { id = Guid.NewGuid(), order = 3, length = 50.0, start = sprint, end = finish });
        return new
        {
            id, facilityId = FacilityId, inUse, segments,
            outline = outline ? new[] { new[] { 10.76, 59.917 }, [10.761, 59.917], [10.761, 59.9175], [10.76, 59.9175] } : null
        };
    }
    public const string PointFinish = "0a000000-0000-4000-8000-000000000001", PointPursuit = "0a000000-0000-4000-8000-000000000002",
        PointSprint = "0a000000-0000-4000-8000-000000000003";
    /// <summary>The status the Conditions API answers instead of <see cref="Conditions"/> (402 for a facility without Website).</summary>
    public HttpStatusCode? ConditionsStatus { get; set; }

    public static object Notice(Guid id, string severity, string english, string norwegian, DateTimeOffset start, DateTimeOffset? end = null,
        Guid? facilityId = null) => new
    {
        id, version = 1L, severity, startsAtUtc = start, endsAtUtc = end, hide = (object?)null, facilityId = facilityId ?? FacilityId,
        content = new { english = new { title = english, body = english + " body" }, norwegianBokmal = new { title = norwegian, body = norwegian + " tekst" } }
    };

    public void Fail(params string[] routes) { foreach (var route in routes) Failing[route] = true; }

    public int Count(string route) => Requests.Count(uri => Route(uri) == route);

    public IEnumerable<Uri> Calls(string route) => Requests.Where(uri => Route(uri) == route);

    public static string Route(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path.StartsWith("/api/facilities/facility/", StringComparison.Ordinal) && path.EndsWith("/layouts", StringComparison.Ordinal)) return "layouts";
        if (path.StartsWith("/api/facilities/facility/", StringComparison.Ordinal)) return "facility";
        if (path.StartsWith("/api/challenges/screens/", StringComparison.Ordinal)) return "challenge";
        if (path == "/api/statistics/public/discovery") return "discovery";
        if (path == "/api/statistics/activity") return "activity";
        return path[(path.LastIndexOf('/') + 1)..];
    }

    public StatisticsClient.IStatisticsClient StatisticsClient() =>
        new StatisticsClient.StatisticsClient(new HttpClient(this, disposeHandler: false) { BaseAddress = new("http://statistics.test/") });

    public NotificationsClient.INotificationsClient NotificationsClient() =>
        new NotificationsClient.NotificationsClient(new HttpClient(this, disposeHandler: false) { BaseAddress = new("http://notifications.test/") });

    public ConditionsClient.IConditionsClient ConditionsClient() =>
        new ConditionsClient.ConditionsClient(new HttpClient(this, disposeHandler: false) { BaseAddress = new("http://conditions.test/") });

    public ChallengesClient.IChallengesClient ChallengesClient() =>
        new ChallengesClient.ChallengesClient(new HttpClient(this, disposeHandler: false) { BaseAddress = new("http://challenges.test/") });

    public FacilitiesClient.IFacilitiesClient FacilitiesClient() =>
        new FacilitiesClient.FacilitiesClient(new HttpClient(this, disposeHandler: false) { BaseAddress = new("http://facilities.test/") });

    public static object Entry(Guid id, string name, TimeSpan duration, DateTimeOffset end, params TimeSpan[] splits) =>
        Entry(id, name, duration, end, splits, []);

    /// <summary>An entry with intermediate times, each (distance in metres, elapsed).</summary>
    public static object Entry(Guid id, string name, TimeSpan duration, DateTimeOffset end, TimeSpan[] splits,
        (double? Distance, TimeSpan Elapsed)[] intermediates) => new
    {
        id, profileName = name, duration = duration.ToString("c"), speedMetresPerSecond = 200 / duration.TotalSeconds,
        distanceMetres = 200.0, timeEnd = end, splitDurations = splits.Select(s => s.ToString("c")).ToArray(),
        intermediates = intermediates.Select(i => new { coursePointId = Guid.NewGuid(), distanceMetres = i.Distance, elapsed = i.Elapsed.ToString("c") }).ToArray()
    };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Enqueue(uri);
        var route = Route(uri);
        if (Failing.ContainsKey(route)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        if (route == "current" && ConditionsStatus is { } status) return Task.FromResult(new HttpResponseMessage(status));
        object? body = route switch
        {
            "facility" when FacilityName is null => null,
            "facility" => new { id = FacilityId, name = FacilityName, layouts = Array.Empty<Guid>(), currentSport = FacilitySport },
            "discovery" => new
            {
                items = Items.Select(i => new { id = i.Key, name = i.Value, description = "", distance = 200f }).ToArray(),
                configurations = Items.Keys.Select(item => new
                {
                    id = Guid.NewGuid(), statisticsItemId = item, facilityId = FacilityId, type = 0,
                    coursePointStart = Guid.NewGuid(), coursePointStartName = "Start", coursePointEnd = Guid.NewGuid(),
                    coursePointEndName = "Finish", parentConfigId = (Guid?)null, repetitions = (int?)null
                }).ToArray(),
                unavailableConfigurations = Array.Empty<object>()
            },
            "latest" => new { entries = Latest },
            "leaderboard" => new
            {
                rows = new object[]
                {
                    new { rank = 1, entryId = Guid.Parse("0e000000-0000-4000-8000-000000000001"), profileName = "Ada", duration = "00:00:11.5000000", speedMetresPerSecond = 17.39, timeEnd = "2026-11-29T08:00:00+00:00" },
                    new { rank = 1, entryId = Guid.Parse("0e000000-0000-4000-8000-000000000002"), profileName = "Bea", duration = "00:00:11.5000000", speedMetresPerSecond = 17.39, timeEnd = "2026-11-29T09:00:00+00:00" },
                    new { rank = 3, entryId = Guid.Parse("0e000000-0000-4000-8000-000000000003"), profileName = "Cy", duration = "00:00:12", speedMetresPerSecond = 16.67, timeEnd = "2026-11-29T09:30:00+00:00", dernyPaced = true }
                }
            },
            "lap-totals" => LapItemAvailable
                ? new { isAvailable = true, statisticsItemId = ItemLap, rows = new object[] { new { rank = 1, profileName = "Ada", lapCount = 42L, totalDistanceMetres = 10_500.0 } } }
                : new { isAvailable = false, statisticsItemId = (Guid?)null, rows = Array.Empty<object>() },
            "active" => new { serverNowUtc = DateTimeOffset.UtcNow, nextChangeAtUtc = (DateTimeOffset?)null, items = Notices },
            "current" => Conditions,
            "challenge" => Challenge,
            "layouts" => Layouts,
            "activity" => new { sessions = 7, riders = 5, activeNow = 2, distanceMetres = 123_456.5, activeWindow = "00:02:00", asOfUtc = DateTimeOffset.UtcNow },
            _ => null
        };
        var response = body is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), Encoding.UTF8, "application/json")
            };
        return Task.FromResult(response);
    }
}

/// <summary>A clock the tests set.</summary>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Records the options of every HybridCache call over a real in-memory FusionCache with a distributed layer.</summary>
public sealed class RecordingHybridCache : HybridCache
{
    private readonly HybridCache inner;

    public RecordingHybridCache()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        services.AddFusionCache()
            .WithSerializer(Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer())
            .WithRegisteredDistributedCache(ignoreMemoryDistributedCache: false)
            .AsHybridCache();
        inner = services.BuildServiceProvider().GetRequiredService<HybridCache>();
    }

    public ConcurrentQueue<(string Key, HybridCacheEntryOptions? Options)> Reads { get; } = new();
    public ConcurrentQueue<(string Key, HybridCacheEntryOptions? Options)> Writes { get; } = new();

    public override ValueTask<T> GetOrCreateAsync<TState, T>(string key, TState state, Func<TState, CancellationToken, ValueTask<T>> factory,
        HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
    {
        Reads.Enqueue((key, options));
        return inner.GetOrCreateAsync(key, state, factory, options, tags, cancellationToken);
    }

    public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null,
        CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((key, options));
        return inner.SetAsync(key, value, options, tags, cancellationToken);
    }

    public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) => inner.RemoveAsync(key, cancellationToken);

    public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => inner.RemoveByTagAsync(tag, cancellationToken);
}
