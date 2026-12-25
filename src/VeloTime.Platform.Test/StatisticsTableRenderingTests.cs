using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;
using MudBlazor.Services;
using MudBlazor;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Pages;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public sealed class StatisticsTableRenderingTests
{
    [Fact]
    public async Task Table_RendersRequiredColumnsAndRightAlignedThreeDecimalValues()
    {
        var row = new BestStatisticsResultView(Guid.NewGuid(), "Long ride", "Public rider", "Sola",
            new TimeSpan(1, 2, 3, 4, 567), 45.25);
        var html = await Render<StatisticsTable>(CreateService([row]));
        foreach (var text in new[] { "Statistics item", "Profile", "Average speed (km/h)", "Time", "Facility",
            "Long ride", "Public rider", "Sola", "26:03:04.567" })
            Assert.Contains(text, html);
        Assert.DoesNotContain("1.02:03:04.5670000", html);
        Assert.Matches("<th[^>]*class=\"[^\"]*text-right[^\"]*\"[^>]*>Average speed", html);
        Assert.Matches("<th[^>]*class=\"[^\"]*text-right[^\"]*\"[^>]*>Time", html);
        Assert.Matches("<td[^>]*class=\"[^\"]*text-right[^\"]*\"[^>]*>" +
            System.Text.RegularExpressions.Regex.Escape(row.Speed.ToString("N3", System.Globalization.CultureInfo.InvariantCulture) + " km/h") + "</td>", html);
        Assert.Matches("<td[^>]*class=\"[^\"]*text-right[^\"]*\"[^>]*>26:03:04.567</td>", html);
        Assert.DoesNotContain(row.Id.ToString(), html);
    }

    [Theory]
    [InlineData(0, "0.000")]
    [InlineData(20123.4567, "20.123")]
    [InlineData(3600000, "1:00:00.000")]
    public async Task Table_FormatsDurationsWithExactlyThreeDecimals(double milliseconds, string expected)
    {
        var row = new BestStatisticsResultView(Guid.NewGuid(), "Lap", "Rider", "Arena",
            TimeSpan.FromMilliseconds(milliseconds), 45);
        var html = await Render<StatisticsTable>(CreateService([row]));
        Assert.Contains(">" + expected + "</td>", html);
    }

    [Fact]
    public async Task Table_RendersEmptyState()
    {
        var html = await Render<StatisticsTable>(CreateService([]));
        Assert.Contains("No public best times", html);
        Assert.DoesNotContain("Retry", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Table_RendersExplicitErrorInsteadOfEmptyState(bool timeout)
    {
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) => timeout
            ? throw new TaskCanceledException("timeout")
            : throw new HttpRequestException("secret"));
        var html = await Render<StatisticsTable>(service);
        Assert.Contains("Best times could not be loaded", html);
        Assert.Contains("Retry", html);
        Assert.DoesNotContain("No public best times", html);
        Assert.DoesNotContain("secret", html);
    }

    /// <summary>
    /// Signed-out visitors may only read whole days at a facility, so theirs is a facility's day when their own midnight
    /// differs, also when the facility list could not be loaded (Europe/Oslo then).
    /// </summary>
    [Theory]
    [InlineData(false, "Pacific/Auckland", "Pacific/Auckland")]
    [InlineData(false, null, "Europe/Oslo")]
    [InlineData(true, "Pacific/Auckland", "UTC")]
    public async Task Home_CountsASignedOutVisitorsDayAtAFacility(bool signedIn, string? facilityZone, string expected)
    {
        DateTimeOffset? from = null;
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            if (method.Name == nameof(IStatisticsService.GetLapTotalsAsync))
                return new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsDTO(true, Guid.NewGuid(), []);
            if (method.Name == nameof(IStatisticsService.GetActivityAsync))
            {
                from ??= (DateTimeOffset)args[0]!;
                return new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(1, 1, 1, 0, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow);
            }
            return (IReadOnlyList<BestStatisticsResultView>)[];
        });
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilityService>((_, _) => (IEnumerable<FacilityView>)(facilityZone is null
            ? [] : [new FacilityView { Id = Guid.NewGuid(), Name = "Rink", TimeZone = facilityZone }]));
        await using var provider = Services(service).AddSingleton(facilities)
            .AddSingleton<IHomeFacilityService>(new DisplaySettingsBrowserHostTests.FakeHomeFacilityService()).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([], signedIn ? "Test" : null));
        RenderFragment page = b =>
        {
            b.OpenComponent<CascadingValue<Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>>>(0);
            b.AddComponentParameter(1, "Value", Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(user)));
            b.AddComponentParameter(2, "ChildContent", (RenderFragment)(c => { c.OpenComponent<Home>(0); c.CloseComponent(); }));
            b.CloseComponent();
        };
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US"),
                [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = page
            }));
            await root.QuiescenceTask;
        });
        Assert.Equal(IanaTimeZones.StartOfDay(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(expected)), from);
    }

    [Fact]
    public async Task Home_ShowsTodaysFastestAndActivityWithoutThirtyDayTable()
    {
        var bestCalls = new List<(object? Facility, DateTimeOffset From, DateTimeOffset? To)>();
        DateTimeOffset? activityFrom = null;
        VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsRequest? lapRequest = null;
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            if (method.Name == nameof(IStatisticsService.GetLapTotalsAsync))
            {
                lapRequest = Assert.IsType<VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsRequest>(args[0]);
                return new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsDTO(true, Guid.NewGuid(),
                    [new(1, "Lapper", 1234, 308_500), new(1, "Pursuer", 1234, 24_000), new(3, "Sprinter", 96, 24_000)]);
            }
            if (method.Name == nameof(IStatisticsService.GetActivityAsync))
            {
                activityFrom = Assert.IsType<DateTimeOffset>(args[0]);
                Assert.Null(args[1]);
                Assert.Null(args[2]);
                return new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(5, 4, 2, 123_400, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow);
            }
            Assert.Equal(nameof(IStatisticsService.GetBestResultsAsync), method.Name);
            bestCalls.Add((args[0], Assert.IsType<DateTimeOffset>(args[1]), (DateTimeOffset?)args[2]));
            return (IReadOnlyList<BestStatisticsResultView>)
            [
                new(Guid.NewGuid(), "200m", "Sprinter", "Arena", TimeSpan.FromSeconds(11.5), 62.6),
                new(Guid.NewGuid(), "Lap", "Lapper", "Arena", TimeSpan.FromSeconds(18.4), 48.9),
                new(Guid.NewGuid(), "4000m", "Pursuer", "Arena", TimeSpan.FromMinutes(4.5), 53.3)
            ];
        });
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilityService>((_, _) => (IEnumerable<FacilityView>)[new FacilityView { Id = Guid.NewGuid(), Name = "Arena" }]);
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US");
        await using var provider = Services(service).AddSingleton(facilities).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display,
            [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = (RenderFragment)(b => { b.OpenComponent<Home>(0); b.CloseComponent(); })
        });
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(parameters);
            await root.QuiescenceTask;
            return root.ToHtmlString();
        });

        // Today starts at midnight in the display zone (UTC here), and both of today's queries use it across all facilities.
        var expectedStart = DateTimeOffset.UtcNow - display.Local(DateTimeOffset.UtcNow).TimeOfDay;
        Assert.InRange(activityFrom!.Value, expectedStart.AddSeconds(-5), expectedStart.AddSeconds(5));
        // Only today's best results are read; the slow rolling 30-day table is no longer on the front page.
        var today = Assert.Single(bestCalls);
        Assert.Null(today.Facility);
        Assert.Equal(activityFrom, today.From);
        // Today's window runs up to now (no end), so Statistics can reuse one answer across every open front page.
        Assert.Null(today.To);

        // The hero shows today's fastest lap even though the 200 m winner was faster.
        Assert.Contains("<div class=\"vt-hero-time\">18.400</div>", html);
        Assert.Contains("<strong>Lapper</strong>", html);
        Assert.Contains("Sprinter", html);
        Assert.Contains("2 on track now", html);
        Assert.Contains("123<span class=\"vt-stat-unit\">km</span>", html);
        Assert.Contains("Pursuer", html);
        Assert.Contains("53.300 km/h", html);
        Assert.DoesNotContain("Best times - last 30 days", html);

        // The Most laps tile reads the lap-totals query for today only (open end, so Statistics can reuse it), by lap count,
        // and sits among Today's best right after the lap item. All facilities means those of the site's sport.
        Assert.Equal(new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsRequest(null, activityFrom!.Value, null, 10, VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsMeasure.Laps, "TrackCycling"), lapRequest);
        Assert.Contains("data-testid=\"today-most-laps\"", html);
        Assert.Contains("Most laps", html);
        Assert.Contains("1,234<span class=\"vt-stat-unit\">laps</span>", html);
        // Pursuer ties on laps, so the leader is named with how many share the count.
        Assert.Matches("Lapper (\\+|&#x2B;)1 (·|&#xB7;) 309 km", html);
        Assert.True(html.IndexOf("today-most-laps", StringComparison.Ordinal) < html.IndexOf("Sprinter", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Home_DefaultsToTheSignedInRidersKnownHomeFacility(bool signedIn, bool knownFacility)
    {
        var arena = Guid.NewGuid();
        var activityFacilities = new List<Guid?>();
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            if (method.Name == nameof(IStatisticsService.GetLapTotalsAsync))
                return new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsDTO(true, Guid.NewGuid(), []);
            if (method.Name == nameof(IStatisticsService.GetActivityAsync))
            {
                activityFacilities.Add((Guid?)args[2]);
                return new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(0, 0, 0, 0, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow);
            }
            return (IReadOnlyList<BestStatisticsResultView>)[];
        });
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilityService>((_, _) => (IEnumerable<FacilityView>)[new FacilityView { Id = arena, Name = "Arena" }]);
        var home = new DisplaySettingsBrowserHostTests.FakeHomeFacilityService();
        await home.SaveAsync(knownFacility ? arena : Guid.NewGuid());
        var services = Services(service).AddSingleton(facilities);
        services.AddSingleton<IHomeFacilityService>(home);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var user = new System.Security.Claims.ClaimsPrincipal(signedIn
            ? new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "rider")], "Test")
            : new System.Security.Claims.ClaimsIdentity());
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US");
        RenderFragment page = b =>
        {
            b.OpenComponent<CascadingValue<Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>>>(0);
            b.AddComponentParameter(1, "Value", Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(user)));
            b.AddComponentParameter(2, "ChildContent", (RenderFragment)(c => { c.OpenComponent<Home>(0); c.CloseComponent(); }));
            b.CloseComponent();
        };
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display,
                [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = page
            }));
            await root.QuiescenceTask;
            return root.ToHtmlString();
        });

        // Nothing today, so yesterday is read too, for the same facility.
        Assert.Equal(2, activityFacilities.Count);
        Assert.All(activityFacilities, facility => Assert.Equal(signedIn && knownFacility ? arena : null, facility));
        Assert.Contains("today-hero", html);
    }

    [Fact]
    public async Task Home_StopsLoadingWhenTheVisitorLeavesBeforeTheFacilitiesArrive()
    {
        var statisticsCalls = 0;
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) =>
        {
            statisticsCalls++;
            return (IReadOnlyList<BestStatisticsResultView>)[];
        });
        var asked = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = Services(service).AddSingleton<IFacilityService>(new WaitingFacilityService(asked));
        await using var provider = services.BuildServiceProvider();
        var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US");
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "rider")], "Test"));
        Task? loading = null;
        RenderFragment page = b =>
        {
            b.OpenComponent<CascadingValue<Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>>>(0);
            b.AddComponentParameter(1, "Value", Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(user)));
            b.AddComponentParameter(2, "ChildContent", (RenderFragment)(c =>
            {
                c.OpenComponent<ObservedHome>(0);
                c.AddComponentParameter(1, nameof(ObservedHome.Loading), (Action<Task>)(task => loading = task));
                c.CloseComponent();
            }));
            b.CloseComponent();
        };
        await renderer.Dispatcher.InvokeAsync(() =>
        {
            renderer.BeginRenderingComponent<CascadingValue<EffectiveDisplaySettings>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display,
                [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = page
            }));
        });
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await renderer.DisposeAsync();

        Assert.NotNull(loading);
        await loading.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, statisticsCalls);
    }

    /// <summary>The Today page, handing out the load it started so that a test can see how it ended.</summary>
    private sealed class ObservedHome : Home
    {
        [Parameter] public Action<Task>? Loading { get; set; }

        protected override Task OnParametersSetAsync()
        {
            var loading = base.OnParametersSetAsync();
            Loading?.Invoke(loading);
            return loading;
        }
    }

    /// <summary>Answers the facility list only by being cancelled.</summary>
    private sealed class WaitingFacilityService(TaskCompletionSource<CancellationToken> asked) : IFacilityService
    {
        public async Task<IEnumerable<FacilityView>> GetVisibleFacilitiesAsync(CancellationToken cancellationToken = default)
        {
            asked.TrySetResult(cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }

        public Task<IEnumerable<FacilityView>> GetFacilitiesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<CourseLayoutView>> GetFacilityLayoutsAsync(Guid facilityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<InstallationView>> GetInstallationsAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CourseLayoutDetailView> GetCourseLayoutDetailAsync(Guid layoutId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SessionLapPointView>> GetLapPointsAsync(Guid facilityId, DateTimeOffset at, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Home_CountsTodayFromTheSelectedFacilitysLocalMidnight()
    {
        var rink = Guid.NewGuid();
        DateTimeOffset? activityFrom = null;
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            if (method.Name == nameof(IStatisticsService.GetLapTotalsAsync))
                return new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsDTO(true, Guid.NewGuid(), []);
            if (method.Name == nameof(IStatisticsService.GetActivityAsync))
            {
                activityFrom ??= Assert.IsType<DateTimeOffset>(args[0]);
                Assert.Equal(rink, (Guid?)args[2]);
                return new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(0, 0, 0, 0, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow);
            }
            return (IReadOnlyList<BestStatisticsResultView>)[];
        });
        // The visitor shows times in UTC; the facility is in Auckland, never on the same day boundary as UTC.
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilityService>((_, _) =>
            (IEnumerable<FacilityView>)[new FacilityView { Id = rink, Name = "Rink", TimeZone = "Pacific/Auckland" }]);
        var home = new DisplaySettingsBrowserHostTests.FakeHomeFacilityService();
        await home.SaveAsync(rink);
        var services = Services(service).AddSingleton(facilities);
        services.AddSingleton<IHomeFacilityService>(home);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "rider")], "Test"));
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US");
        RenderFragment page = b =>
        {
            b.OpenComponent<CascadingValue<Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>>>(0);
            b.AddComponentParameter(1, "Value", Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(user)));
            b.AddComponentParameter(2, "ChildContent", (RenderFragment)(c => { c.OpenComponent<Home>(0); c.CloseComponent(); }));
            b.CloseComponent();
        };
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display,
                [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = page
            }));
            await root.QuiescenceTask;
            return root.ToHtmlString();
        });

        var auckland = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");
        var expected = IanaTimeZones.StartOfDay(DateTimeOffset.UtcNow, auckland);
        Assert.Equal(expected, activityFrom);
        Assert.Equal(TimeSpan.Zero, TimeZoneInfo.ConvertTime(activityFrom!.Value, auckland).TimeOfDay);
        // The subtitle names the facility's zone because it is not the visitor's.
        var subtitle = System.Net.WebUtility.HtmlDecode(html);
        Assert.Contains(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, auckland).ToString("D", display.DateTimeCulture) + " · Pacific/Auckland", subtitle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Home_ShowsYesterdayWithANoteUntilTodayHasActivity(bool todayHasActivity)
    {
        var rink = Guid.NewGuid();
        // The facility is in Auckland and the visitor in UTC, so yesterday is counted in the facility's zone.
        var auckland = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");
        var todayStart = IanaTimeZones.StartOfDay(DateTimeOffset.UtcNow, auckland);
        var yesterdayStart = IanaTimeZones.StartOfDay(todayStart.AddTicks(-1), auckland);
        var bestCalls = new List<(DateTimeOffset From, DateTimeOffset? To)>();
        var activityCalls = new List<(DateTimeOffset From, DateTimeOffset? To)>();
        var lapCalls = new List<VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsRequest>();
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            if (method.Name == nameof(IStatisticsService.GetLapTotalsAsync))
            {
                var request = Assert.IsType<VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsRequest>(args[0]);
                lapCalls.Add(request);
                return new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsDTO(true, Guid.NewGuid(), request.From == yesterdayStart
                    ? [new(1, "Yesterday lapper", 321, 80_250)]
                    : []);
            }
            if (method.Name == nameof(IStatisticsService.GetActivityAsync))
            {
                var from = Assert.IsType<DateTimeOffset>(args[0]);
                activityCalls.Add((from, (DateTimeOffset?)args[1]));
                return from == yesterdayStart
                    ? new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(7, 6, 0, 210_000, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow)
                    : new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(todayHasActivity ? 1 : 0, todayHasActivity ? 1 : 0, 0,
                        todayHasActivity ? 2_000 : 0, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow);
            }
            var bestFrom = Assert.IsType<DateTimeOffset>(args[1]);
            bestCalls.Add((bestFrom, (DateTimeOffset?)args[2]));
            return bestFrom == yesterdayStart
                ? (IReadOnlyList<BestStatisticsResultView>)[new(Guid.NewGuid(), "Lap", "Yesterday rider", "Rink", TimeSpan.FromSeconds(19.25), 46.8)]
                : [];
        });
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilityService>((_, _) =>
            (IEnumerable<FacilityView>)[new FacilityView { Id = rink, Name = "Rink", TimeZone = "Pacific/Auckland" }]);
        var home = new DisplaySettingsBrowserHostTests.FakeHomeFacilityService();
        await home.SaveAsync(rink);
        var services = Services(service).AddSingleton(facilities);
        services.AddSingleton<IHomeFacilityService>(home);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "rider")], "Test"));
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US");
        RenderFragment page = b =>
        {
            b.OpenComponent<CascadingValue<Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>>>(0);
            b.AddComponentParameter(1, "Value", Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(user)));
            b.AddComponentParameter(2, "ChildContent", (RenderFragment)(c => { c.OpenComponent<Home>(0); c.CloseComponent(); }));
            b.CloseComponent();
        };
        var html = System.Net.WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display,
                [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = page
            }));
            await root.QuiescenceTask;
            return root.ToHtmlString();
        }));

        var todayLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, auckland).Date;
        if (todayHasActivity)
        {
            // Today has a session, so yesterday is never read and the page stays on today.
            Assert.Equal(todayStart, Assert.Single(activityCalls).From);
            Assert.Single(bestCalls);
            Assert.Single(lapCalls);
            Assert.DoesNotContain("today-showing-yesterday", html);
            Assert.Contains("Today’s best", html);
            Assert.Contains("Riders today", html);
            Assert.Contains(todayLocal.ToString("D", display.DateTimeCulture) + " · Pacific/Auckland", html);
            return;
        }

        // Yesterday is the previous calendar day in the facility's zone, closed at today's start.
        Assert.Equal([(todayStart, (DateTimeOffset?)null), (yesterdayStart, todayStart)], activityCalls);
        Assert.Equal((yesterdayStart, (DateTimeOffset?)todayStart), bestCalls[1]);
        Assert.Equal(new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsRequest(rink, yesterdayStart, todayStart, 10,
            VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsMeasure.Laps), lapCalls[1]);
        Assert.Equal(TimeSpan.Zero, TimeZoneInfo.ConvertTime(yesterdayStart, auckland).TimeOfDay);
        Assert.Equal(todayLocal.AddDays(-1), TimeZoneInfo.ConvertTime(yesterdayStart, auckland).Date);

        // The note says why yesterday is shown, and the headings and date follow it.
        Assert.Contains("data-testid=\"today-showing-yesterday\"", html);
        Assert.Contains("No activity yet today, so this shows yesterday.", html);
        Assert.Contains("Fastest yesterday", html);
        Assert.Contains("Yesterday’s best", html);
        Assert.Contains("Riders yesterday", html);
        Assert.Contains("Yesterday rider", html);
        Assert.Contains("<div class=\"vt-hero-time\">19.250</div>", html);
        Assert.Contains("Yesterday lapper", html);
        Assert.Contains("210<span class=\"vt-stat-unit\">km</span>", html);
        Assert.Contains(todayLocal.AddDays(-1).ToString("D", display.DateTimeCulture) + " · Pacific/Auckland", html);
        Assert.DoesNotContain("Today’s best", html);
    }

    [Fact]
    public async Task Home_StaysOnTodayWhenYesterdayWasQuietToo()
    {
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, _) =>
            method.Name == nameof(IStatisticsService.GetLapTotalsAsync)
                ? new VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsDTO(true, Guid.NewGuid(), [])
                : method.Name == nameof(IStatisticsService.GetActivityAsync)
                    ? new VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO(0, 0, 0, 0, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow)
                    : (object)(IReadOnlyList<BestStatisticsResultView>)[]);
        var facilities = PlatformServiceTests.TestProxy.Create<IFacilityService>((_, _) => (IEnumerable<FacilityView>)[]);
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", "en-US");
        await using var provider = Services(service).AddSingleton(facilities).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = System.Net.WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display,
                [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = (RenderFragment)(b => { b.OpenComponent<Home>(0); b.CloseComponent(); })
            }));
            await root.QuiescenceTask;
            return root.ToHtmlString();
        }));

        Assert.DoesNotContain("today-showing-yesterday", html);
        Assert.Contains("No public results yet today", html);
        Assert.Contains("Today’s best", html);
    }

    [Fact]
    public async Task Table_CancelsSupersededRequestsAndIgnoresStaleResults()
    {
        var first = new TaskCompletionSource<IReadOnlyList<BestStatisticsResultView>>();
        var second = new TaskCompletionSource<IReadOnlyList<BestStatisticsResultView>>();
        var tokens = new List<CancellationToken>();
        var facilityId = Guid.NewGuid();
        var from = DateTimeOffset.UtcNow.AddDays(-7);
        var to = from.AddDays(7);
        var service = new DeferredStatisticsService((facility, start, end, token) =>
        {
            tokens.Add(token);
            if (facility.HasValue)
            {
                Assert.Equal(facilityId, facility);
                Assert.Equal(from, start);
                Assert.Equal(to, end);
            }
            return facility.HasValue ? second.Task : first.Task;
        });
        await using var provider = Services(service).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        StatisticsTable? table = null;
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.BeginRenderingComponent<TableHost>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(TableHost.Capture)] = (Action<StatisticsTable>)(value => table = value) })));
        Assert.Contains("Loading best times", await renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
        var update = renderer.Dispatcher.InvokeAsync(() => table!.SetParametersAsync(ParameterView.FromDictionary(
            new Dictionary<string, object?> { [nameof(StatisticsTable.FacilityId)] = facilityId,
                [nameof(StatisticsTable.From)] = from, [nameof(StatisticsTable.To)] = to })));
        Assert.True(tokens[0].IsCancellationRequested);
        second.SetResult([new(Guid.NewGuid(), "Lap", "New winner", "Arena", TimeSpan.FromSeconds(10), 90)]);
        await update;
        first.SetResult([new(Guid.NewGuid(), "Lap", "Stale winner", "Arena", TimeSpan.FromSeconds(20), 45)]);
        await root.QuiescenceTask;
        var html = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        Assert.Contains("New winner", html);
        Assert.DoesNotContain("Stale winner", html);
    }

    [Fact]
    public async Task Table_DisposalCancelsPendingRequest()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<BestStatisticsResultView>>();
        CancellationToken token = default;
        var service = new DeferredStatisticsService((_, _, _, value) => { token = value; return pending.Task; });
        await using var provider = Services(service).BuildServiceProvider();
        var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(() => renderer.BeginRenderingComponent<StatisticsTable>());
        await renderer.DisposeAsync();
        Assert.True(token.IsCancellationRequested);
        pending.SetResult([]);
    }

    [Theory] [InlineData("mph", "22.369 mph")] [InlineData("m/s", "10.000 m/s")]
    public async Task Table_UsesCascadedDisplayUnits_FromCanonicalStatisticsSpeed(string unit, string expected)
    {
        var row = new BestStatisticsResultView(Guid.NewGuid(), "Lap", "Rider", "Arena", TimeSpan.FromSeconds(20), 36);
        await using var provider = Services(CreateService([row])).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var display = EffectiveDisplaySettings.Create(new("ft", unit, "utc", null), "Europe/Oslo", "en-US");
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(CascadingValue<EffectiveDisplaySettings>.Value)] = display, [nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent)] = (RenderFragment)(b => { b.OpenComponent<StatisticsTable>(0); b.CloseComponent(); }) });
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(parameters)).ToHtmlString());
        Assert.Contains("Average speed (" + unit + ")", html); Assert.Contains(expected, html); Assert.DoesNotContain("36.000 km/h", html); Assert.Equal(36, row.Speed);
    }

    private static IStatisticsService CreateService(IReadOnlyList<BestStatisticsResultView> rows) =>
        PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) => rows);

    private static async Task<string> Render<T>(IStatisticsService service) where T : IComponent
    {
        await using var provider = Services(service).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>()).ToHtmlString());
    }

    private static ServiceCollection Services(IStatisticsService service)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(service);
        services.AddSingleton<IHomeFacilityService>(new DisplaySettingsBrowserHostTests.FakeHomeFacilityService());
        services.AddSingleton<VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsService, FakeFacilityConditionsService>();
        return services;
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("The static renderer has no browser connection.");
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("The static renderer has no browser connection.");
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
    }

    private sealed class DeferredStatisticsService(
        Func<Guid?, DateTimeOffset?, DateTimeOffset?, CancellationToken, Task<IReadOnlyList<BestStatisticsResultView>>> get) : IStatisticsService
    {
        public Task<HallOfFameView> GetHallOfFameAsync(VeloTime.Module.Statistics.Interface.Data.HallOfFameRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VeloTime.Module.Statistics.Interface.Data.PublicStatisticsDiscoveryDTO> GetPublicDiscoveryAsync(
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VeloTime.Module.Statistics.Interface.Data.PublicStatisticsResultsPageDTO> GetPublicResultsAsync(
            VeloTime.Module.Statistics.Interface.Data.GetPublicStatisticsResultsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<BestStatisticsResultView>> GetBestResultsAsync(Guid? facilityId = null, DateTimeOffset? from = null,
            DateTimeOffset? to = null, CancellationToken cancellationToken = default, string? sport = null) => get(facilityId, from, to, cancellationToken);
        public Task<VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsDTO> GetLapTotalsAsync(VeloTime.Module.Statistics.Interface.Data.PublicLapTotalsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VeloTime.Module.Statistics.Interface.Data.ActivitySummaryDTO> GetActivityAsync(DateTimeOffset from, DateTimeOffset? to = null,
            Guid? facilityId = null, CancellationToken cancellationToken = default, string? sport = null) => throw new NotSupportedException();
    }

    public sealed class TableHost : ComponentBase
    {
        [Parameter] public Action<StatisticsTable> Capture { get; set; } = null!;
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<StatisticsTable>(0);
            builder.AddComponentReferenceCapture(1, component => Capture((StatisticsTable)component));
            builder.CloseComponent();
        }
    }
}
