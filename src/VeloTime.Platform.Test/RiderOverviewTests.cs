using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Access.Interface.Data;
using Wire = VeloTime.Module.Statistics.Client;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using VeloTime.WebUI.Mud.Services;
using MePage = VeloTime.WebUI.Mud.Client.Pages.Me.Index;

namespace VeloTime.Platform.Test;

/// <summary>The My riding overview (docs/rider-overview-plan.md phase 1): the BFF composition and the page.</summary>
public sealed class RiderOverviewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid FacilityId = Guid.Parse("9c000000-0000-4000-8000-000000000001");
    private static readonly Guid SessionId = Guid.Parse("9c000000-0000-4000-8000-000000000002");
    private static readonly Guid Lap = Guid.Parse("9c000000-0000-4000-8000-000000000003");
    private static readonly Guid TransponderId = Guid.Parse("9c000000-0000-4000-8000-000000000004");

    private static readonly RiderSessionSummaryDTO Latest = new(SessionId, FacilityId, Now.AddDays(-1), Now.AddDays(-1).AddMinutes(77),
        TimeSpan.FromMinutes(77), TimeSpan.FromMinutes(62), 31_400, 11.8, 17, 3, [new(Lap, "Flying 200 m")]);

    [Fact]
    public async Task Overview_ComposesEveryCardAndUsesTheHomeFacilitysTimeZone()
    {
        var buckets = new List<(string Bucket, string Zone)>();
        var service = Service(sessions: Sessions(buckets));

        var view = await service.GetAsync(null, "UTC");

        Assert.Empty(view.Failed);
        Assert.Equal(["month", "week"], buckets.Select(b => b.Bucket).Order());
        Assert.All(buckets, b => Assert.Equal("Europe/Oslo", b.Zone)); // the home facility's zone beats the display zone
        Assert.Equal(86_000, view.Totals!.ThisWeek.DistanceMetres);
        Assert.Equal(74_000, view.Totals.LastWeek.DistanceMetres);
        Assert.Equal(SessionId, view.Latest!.Session.Id);
        Assert.Single(view.Recent!);
        Assert.Equal(TimeSpan.FromSeconds(18.71), view.Live!.LastLap);
        Assert.True(Assert.Single(view.Transponders!).LowBattery);
        Assert.Equal(1, view.Coaches!.PendingInvites);
        Assert.Equal("Ola Coach", Assert.Single(view.Coaches.Active).Name);
        Assert.Equal(new RiderOverviewSetup(true, true, false), view.Setup);
    }

    [Fact]
    public async Task Overview_LeavesAFailingCardOutAndKeepsTheRest()
    {
        var transponders = PlatformServiceTests.TestProxy.Create<ITransponderManagementService>((method, _) =>
            throw new HttpRequestException("Timing is down", null, HttpStatusCode.ServiceUnavailable));
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, _) =>
            throw new Wire.ApiException("No Content", 204, "", new Dictionary<string, IEnumerable<string>>(), null));
        var service = Service(statistics: statistics, transponders: transponders);

        var view = await service.GetAsync(null, "UTC");

        Assert.Equal([RiderOverviewSections.Transponders], view.Failed);
        Assert.Null(view.Transponders);
        Assert.Null(view.Setup); // unknown without the transponders
        Assert.Null(view.Live); // 204: not riding
        Assert.NotNull(view.Latest);
        Assert.NotNull(view.Totals);
    }

    [Fact]
    public async Task Overview_ForACoachedRiderLeavesTheRidersOwnCardsOut()
    {
        var calls = new List<Guid?>();
        var service = Service(sessions: Sessions([], calls));
        var rider = Guid.NewGuid();

        var view = await service.GetAsync(rider, "UTC");

        Assert.Null(view.Transponders);
        Assert.Null(view.Coaches);
        Assert.Null(view.Setup);
        Assert.NotNull(view.Latest);
        Assert.All(calls, call => Assert.Equal(rider, call));
    }

    [Fact]
    public async Task Page_ShowsLiveTilesLatestSessionBestsAndASetupTip()
    {
        var html = WebUtility.HtmlDecode(await Render(await Service(sessions: Sessions([])).GetAsync(null, "UTC")));

        Assert.Contains("data-testid=\"me-live\"", html);
        Assert.Contains("On track now at Sola Arena", html);
        Assert.Contains("last lap 0:18.710", html);
        Assert.Contains("Add your date of birth and gender", html);
        Assert.Contains("86.0", html); // this week, km
        Assert.Contains("12.0 km vs last week", html);
        Assert.Contains("Latest session", html);
        Assert.Contains("31.4 km", html);
        Assert.Contains("vt-badge-pb", html);
        Assert.Contains("vt-badge-new", html); // a personal best from yesterday
        Assert.Contains("Low battery", html);
        Assert.Contains("Ola Coach", html);
        Assert.Contains("data-testid=\"activity-bars\"", html);
        Assert.DoesNotContain("data-testid=\"card-failed\"", html);
        Assert.Contains("Christmas laps", html);
        Assert.Contains("188 laps to goal 3", html);
        Assert.Contains("data-artwork=\"distance-gold\"", html);
    }

    [Fact]
    public async Task Page_ShowsAFailedCardWithoutBlankingThePage()
    {
        var view = (await Service(sessions: Sessions([])).GetAsync(null, "UTC")) with
        {
            PersonalBests = null, Failed = [RiderOverviewSections.PersonalBests]
        };
        var html = WebUtility.HtmlDecode(await Render(view));

        Assert.Contains("data-testid=\"card-failed\"", html);
        Assert.Contains("Latest session", html);
    }

    [Fact]
    public async Task Coaching_ListsEveryCoachedRiderWithThisWeeksDistance()
    {
        var buckets = new List<(string Bucket, string Zone)>();
        var coached = Guid.Parse("9c000000-0000-4000-8000-0000000000c1");
        var user = TestAccessRendering.User(new VeloTime.Module.Access.Interface.AccessSnapshotDTO
        {
            Permissions = [new(VeloTime.Module.Access.Interface.AccessPermissions.RiderView, VeloTime.Module.Access.Interface.AccessObjectTypes.Rider, coached)]
        });
        var service = Service(sessions: Sessions(buckets), user: user);

        var riders = await service.GetCoachedRidersAsync("UTC");

        var rider = Assert.Single(riders);
        Assert.Equal(coached, rider.Id);
        Assert.Equal("Kari Rider", rider.Name);
        Assert.Equal(86_000, rider.WeekDistanceMetres);
        Assert.Contains(("week", "Europe/Oslo"), buckets); // the coach's home facility's week
    }

    [Fact]
    public async Task Page_ForACoachedRiderShowsTheirNameAndLeavesTheOwnCardsOut()
    {
        var rider = Guid.Parse("9c000000-0000-4000-8000-0000000000c1");
        var view = new RiderOverviewView(null, null, null, [], null, null, null, null, null, null, []);

        var html = await Render(view, rider);

        Assert.Contains("Kari Rider", html);
        Assert.Contains($"href=\"coach/riders/{rider:D}/sessions\"", html);
        Assert.Contains("href=\"coach\"", html); // back to Coaching
        Assert.DoesNotContain("data-testid=\"me-transponders\"", html);
        Assert.DoesNotContain("data-testid=\"me-account\"", html);
        Assert.DoesNotContain("data-testid=\"me-coaches\"", html);
        Assert.Contains($"href=\"coach/riders/{rider:D}/trophies\"", html);
    }

    private static RiderOverviewService Service(IRiderSessionService? sessions = null, Wire.IStatisticsClient? statistics = null,
        ITransponderManagementService? transponders = null, ClaimsPrincipal? user = null)
    {
        statistics ??= PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, _) => method.Name switch
        {
            nameof(Wire.IStatisticsClient.GetOwnLiveSessionAsync) => new Wire.RiderLiveSessionDTO
            {
                Session = new() { Id = SessionId, FacilityId = FacilityId, TimeStart = Now.AddMinutes(-34), TimeEnd = Now, DistanceMetres = 18_200,
                    MovingTime = "00:30:00", TimeOnTrack = "00:34:00", Items = [], Sport = "TrackCycling" },
                Samples =
                [
                    new() { CoursePointStartId = Lap, CoursePointEndId = Lap, TimeEnd = Now.AddSeconds(-40), Duration = "00:00:19.1" },
                    new() { CoursePointStartId = Lap, CoursePointEndId = Lap, TimeEnd = Now.AddSeconds(-20), Duration = "00:00:18.71" },
                    new() { CoursePointStartId = Lap, CoursePointEndId = Guid.NewGuid(), TimeEnd = Now, Duration = "00:00:05" },
                ],
                Entries = [],
            },
            _ => throw new NotSupportedException(method.Name)
        });
        transponders ??= PlatformServiceTests.TestProxy.Create<ITransponderManagementService>((method, _) => method.Name switch
        {
            nameof(ITransponderManagementService.GetTranspondersAsync) => new TransponderPage(
                [new(new TransponderDTO(TransponderId, "ProChip", "4012378", "ProChip 4 012 378", [], Now.AddDays(-1), CanViewStatus: true), null)], 1),
            _ => throw new NotSupportedException(method.Name)
        });
        var status = PlatformServiceTests.TestProxy.Create<ITransponderStatusService>((method, _) => new TransponderStatusView(
            new TransponderStatus(TransponderId, "ProChip 4 012 378", "4012378", "4012378", "ProChip", false, null, Now.AddDays(-30), Now,
                true, false, false, [], 0, [], 0), new Dictionary<Guid, string>(), null));
        var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, _) => method.Name switch
        {
            nameof(IAccessAdministrationService.MyCoachesAsync) => (IReadOnlyList<AccessGrantDTO>)
                [new(Guid.NewGuid(), Guid.NewGuid(), "coach", "rider", Guid.NewGuid(), Guid.NewGuid(), Now.AddDays(-10), Now.AddDays(90), null, null, "Ola Coach")],
            nameof(IAccessAdministrationService.MyCoachInvitesAsync) => (IReadOnlyList<AccessInviteDTO>)
            [
                new(Guid.NewGuid(), "coach", "rider", null, Guid.NewGuid(), Now.AddDays(-1), Now.AddDays(6), null, null, null, null),
                new(Guid.NewGuid(), "coach", "rider", null, Guid.NewGuid(), Now.AddDays(-9), Now.AddDays(-2), null, null, null, null), // expired
            ],
            _ => throw new NotSupportedException(method.Name)
        });
        var home = PlatformServiceTests.TestProxy.Create<IHomeFacilityService>((method, _) => (Guid?)FacilityId);
        var ranking = PlatformServiceTests.TestProxy.Create<IRankingProfileService>((method, _) => new RankingProfileDTO(null, null));
        return new RiderOverviewService(statistics, sessions ?? Sessions([]), transponders, status, access, home, ranking, Facilities(), new FakeChallenges(),
            new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user ?? new ClaimsPrincipal(new ClaimsIdentity()) } },
            NullLogger<RiderOverviewService>.Instance, new FixedTime(Now));
    }

    private static IFacilityService Facilities() => PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
    {
        nameof(IFacilityService.GetVisibleFacilitiesAsync) =>
            (IEnumerable<FacilityView>)[new FacilityView { Id = FacilityId, Name = "Sola Arena", TimeZone = "Europe/Oslo" }],
        _ => throw new NotSupportedException(method.Name)
    });

    private static IRiderSessionService Sessions(List<(string Bucket, string Zone)> buckets, List<Guid?>? calls = null) =>
        PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, args) =>
        {
            calls?.Add(args.FirstOrDefault() as Guid?);
            switch (method.Name)
            {
                case nameof(IRiderSessionService.ListAsync):
                    return new RiderSessionsPageDTO([Latest, Latest with { Id = Guid.NewGuid(), TimeStart = Now.AddDays(-3) }], null);
                case nameof(IRiderSessionService.GetAsync):
                    return new RiderSessionDetailDTO(Latest,
                        [new(Lap, "Flying 200 m", 200, Guid.NewGuid(), TimeSpan.FromSeconds(11.84), 16.9, Now.AddDays(-1), 3, 4, true, null, null, null)]);
                case nameof(IRiderSessionService.GetPersonalBestsAsync):
                    return new RiderPersonalBestsDTO([new(Lap, "Flying 200 m", 200, false, 40,
                        new(Guid.NewGuid(), SessionId, FacilityId, Now.AddDays(-1), TimeSpan.FromSeconds(11.84), 16.9, 200))], 48_120, 12_030_000);
                case nameof(IRiderSessionService.GetRiderProfileAsync):
                    return new RiderProfileDTO((Guid)args[0]!, "Kari Rider", false);
                case nameof(IRiderSessionService.GetSamplesAsync):
                    return new RiderSessionSamplesDTO([new(Now, Now.AddSeconds(18), TimeSpan.FromSeconds(18), 250, 13.9, 250),
                        new(Now.AddSeconds(18), Now.AddSeconds(36), TimeSpan.FromSeconds(18), 250, 14.2, 250)], false);
                case nameof(IRiderSessionService.GetActivityAsync):
                    var bucket = (string)args[3]!;
                    var zone = (string)args[4]!;
                    buckets.Add((bucket, zone));
                    return bucket == "month"
                        ? new RiderActivitySeriesDTO(bucket, zone, [new(Now.AddDays(-8), Now.AddDays(22), 11, 312_000, TimeSpan.FromHours(15.6), TimeSpan.FromHours(17))])
                        : new RiderActivitySeriesDTO(bucket, zone,
                        [
                            new(Now.AddDays(-9), Now.AddDays(-2), 2, 74_000, TimeSpan.FromHours(3), TimeSpan.FromHours(3.5)),
                            new(Now.AddDays(-2), Now.AddDays(5), 3, 86_000, TimeSpan.FromHours(4.2), TimeSpan.FromHours(5)),
                        ]);
                default:
                    throw new NotSupportedException(method.Name);
            }
        });

    private static async Task<string> Render(RiderOverviewView view, Guid? riderId = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IRiderOverviewService>((_, _) => view));
        services.AddSingleton(Sessions([]));
        services.AddSingleton(Facilities());
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(DisplayTestRendering.Parameters<MePage>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(MePage.RiderId)] = riderId })))).ToHtmlString());
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/me");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}
