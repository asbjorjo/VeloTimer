using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using Http = Microsoft.AspNetCore.Http.Results;
using Stats = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

/// <summary>
/// TEST-ONLY, opt-in interactive host for driving the real server-interactive Profile display settings,
/// statistics and transponder ownership editor in an external browser. All backend services are
/// in-memory fakes; display preferences persist per fake user across reloads and fresh browser sessions
/// for the host lifetime. WebAssembly is NOT hosted: every page runs InteractiveServer.
/// Bounded by POST /__test/shutdown or VELOTIMER_DISPLAY_SETTINGS_BROWSER_MINUTES (default and max 10).
/// </summary>
public sealed class DisplaySettingsBrowserHostTests
{
    private static readonly DateTimeOffset HarnessSkatingFrom = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
    private static readonly Guid HarnessLayoutId = Guid.Parse("1a700000-0000-4000-8000-000000000001");
    /// <summary>A 250 m velodrome placed with the oval generator (docs/track-map-plan.md).</summary>
    // Lazy: FacilityId is declared further down, so a field initializer here would read it before it is set.
    private static readonly Lazy<VeloTime.Module.Facilities.Interface.Data.CourseLayoutDTO> HarnessLayoutValue = new(CreateHarnessLayout);
    private static VeloTime.Module.Facilities.Interface.Data.CourseLayoutDTO HarnessLayout => HarnessLayoutValue.Value;

    private static VeloTime.Module.Facilities.Interface.Data.CourseLayoutDTO CreateHarnessLayout()
    {
        VeloTime.Module.Facilities.Interface.Data.CoursePointDTO finish = new() { Id = Guid.Parse("1a700000-0000-4000-8000-0000000000a1"), Name = "Finish", TimingPointId = Guid.NewGuid() },
            pursuit = new() { Id = Guid.Parse("1a700000-0000-4000-8000-0000000000a2"), Name = "Pursuit B" },
            sprint = new() { Id = Guid.Parse("1a700000-0000-4000-8000-0000000000a3"), Name = "200 m", TimingPointId = Guid.NewGuid() };
        var oval = VeloTime.Module.Facilities.Interface.Course.LayoutOutlineBuilder.Oval(10.7600, 59.9178, 35, 25, 250, 18);
        return new()
        {
            Id = HarnessLayoutId, FacilityId = FacilityId,
            Segments =
            [
                new() { Id = Guid.NewGuid(), Order = 1, Length = 125, Start = finish, End = pursuit },
                new() { Id = Guid.NewGuid(), Order = 2, Length = 75, Start = pursuit, End = sprint },
                new() { Id = Guid.NewGuid(), Order = 3, Length = 50, Start = sprint, End = finish }
            ],
            Outline = oval,
            OutlineSource = new(VeloTime.Module.Facilities.Interface.Data.CourseLayoutOutlineSourceDTO.OvalKind, new(10.7600, 59.9178, 35, 25, 18))
        };
    }

    private static readonly VeloTime.Module.Facilities.Interface.Data.FacilitySportAssignmentDTO[] HarnessSports =
    [
        new() { Sport = VeloTime.Module.Facilities.Interface.Sports.SportType.TrackCycling, ValidFromUtc = null, ValidToUtc = HarnessSkatingFrom },
        new() { Sport = VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating, ValidFromUtc = HarnessSkatingFrom, ValidToUtc = null, SessionGap = TimeSpan.FromMinutes(30) }
    ];

    public const string AuthenticationScheme = "BrowserHarness";
    public static readonly Guid UserId = Guid.Parse("0000000a-0000-0000-0000-00000000000a");
    public static readonly Guid OtherOwnerId = Guid.Parse("0000000b-0000-0000-0000-00000000000b");
    public static readonly Guid PendingInstallationId = Guid.Parse("0000000c-0000-0000-0000-00000000000c");
    public static readonly Guid MovedInstallationId = Guid.Parse("0000000d-0000-0000-0000-00000000000d");
    public const string HarnessIssuer = "https://harness.invalid/realms/velotime";

    private static readonly IReadOnlyList<VeloTime.Module.Displays.Interface.Data.DisplayNoticeDTO> HarnessDisplayNotices =
    [
        new(Guid.Parse("30000000-0000-0000-0000-000000000006"), VeloTime.Module.Displays.Interface.DisplayNoticeSeverity.Warning,
            "Pursuit start moved", "The pursuit start line is on the back straight this week."),
        new(Guid.Parse("30000000-0000-0000-0000-000000000007"), VeloTime.Module.Displays.Interface.DisplayNoticeSeverity.Info,
            "Open track", "Open track runs until 21:00 tonight."),
        new(Guid.Parse("30000000-0000-0000-0000-000000000008"), VeloTime.Module.Displays.Interface.DisplayNoticeSeverity.Error,
            "Timing outage", "Lap times on this screen are delayed."),
    ];

    /// <summary>One page: newest flying 200 m results with the 100 m intermediate time, beside today's 200 m leaderboard.</summary>
    private static VeloTime.Module.Displays.Interface.Data.DisplayContentDTO IntermediatesSample(DateTimeOffset now)
    {
        string[] names = ["Kari Nordmann", "Ola Nordmann", "Ingrid Haugen", "Magnus Berg", "Sofie Johansen", "Henrik Larsen",
            "Emma Solberg", "Jonas Andersen", "Nora Kristiansen", "Elias Pedersen", "Sara Nilsen", "Oskar Hansen"];
        var content = DisplaySamples.Content(now, slug: "sample-intermediates");
        var rows = names.Select((name, i) =>
        {
            var seconds = 11.2 + (i * 7 % 11) * 0.137;
            return new VeloTime.Module.Displays.Interface.Data.DisplayLatestResultRowDTO(Guid.NewGuid(), name, TimeSpan.FromSeconds(Math.Round(seconds, 3)),
                200 / seconds, 200, now.AddSeconds(-6 - i * 41), [], i < 2)
            {
                Intermediates = [new(100, TimeSpan.FromSeconds(Math.Round(seconds * 0.515, 3)))]
            };
        }).ToArray();
        var first = content.Pages[0];
        var latest = first.Panels[0];
        var columns = new[] { VeloTime.Module.Displays.Interface.DisplayResultColumn.Split, VeloTime.Module.Displays.Interface.DisplayResultColumn.Time,
            VeloTime.Module.Displays.Interface.DisplayResultColumn.Speed, VeloTime.Module.Displays.Interface.DisplayResultColumn.ClockTime };
        return content with
        {
            Pages =
            [
                first with
                {
                    Panels =
                    [
                        latest with { Title = "200 m flying", ItemName = "200m", Settings = latest.Settings with { Rows = 12, Columns = columns },
                            LatestResults = new(rows) },
                        first.Panels[1]
                    ]
                }
            ]
        };
    }

    private static VeloTime.Module.Displays.Interface.Data.DisplayContentDTO DarkLogoSample(string slug)
    {
        var content = DisplaySamples.Content(DateTimeOffset.UtcNow, VeloTime.Module.Displays.Interface.DisplayTheme.Dark, slug: slug);
        var style = slug == "sample-light-header"
            ? VeloTime.Module.Displays.Interface.DisplayBarStyle.Light : VeloTime.Module.Displays.Interface.DisplayBarStyle.Standard;
        return content with
        {
            Header = content.Header with { LeftAssetId = DisplaySamples.DarkLogo, Style = style },
            Footer = content.Footer with { Style = style }
        };
    }

    [DisplaySettingsBrowserHostFact]
    public async Task HostRealProfileDisplaySettings_ForExternalBrowserControl()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("VELOTIMER_DISPLAY_SETTINGS_BROWSER_PORT"), out var p) ? p : 5187;
        var minutes = double.TryParse(Environment.GetEnvironmentVariable("VELOTIMER_DISPLAY_SETTINGS_BROWSER_MINUTES"), out var m)
            ? Math.Clamp(m, 0.05, 10) : 10;
        var repository = FindRepository();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ContentRootPath = repository });
        builder.WebHost.UseKestrel().UseUrls($"http://127.0.0.1:{port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddRazorComponents().AddInteractiveServerComponents(options => options.DetailedErrors = true);
        builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
        builder.Services.Configure<RequestLocalizationOptions>(options =>
            options.SetDefaultCulture("en").AddSupportedCultures("en", "nb-NO").AddSupportedUICultures("en", "nb-NO"));
        builder.Services.AddMudServices();
        builder.Services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        builder.Services.AddAuthentication(AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, HarnessAuthenticationHandler>(AuthenticationScheme, null);
        builder.Services.AddAuthorization(AdministrationPolicies.Configure);
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddScoped<AuthenticationStateProvider, HarnessAuthenticationStateProvider>();
        builder.Services.AddScoped<UnsavedChangesTracker>();

        var store = new HarnessStore();
        builder.Services.AddSingleton(store);
        builder.Services.AddScoped<IDisplayPreferenceService, FakeDisplayPreferenceService>();
        builder.Services.AddSingleton<IHomeFacilityService, DisplaySettingsBrowserHostTests.FakeHomeFacilityService>();
        builder.Services.AddScoped<DisplayPreferenceState>();
        builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Theme.ThemeState>();
        builder.Services.AddScoped<IProfileService, FakeProfileService>();
        builder.Services.AddScoped<IStatisticsService, FakeStatisticsService>();
        builder.Services.AddScoped<IFacilityService, FakeFacilityService>();
        builder.Services.AddSingleton<VeloTime.WebUI.Mud.Client.Maps.IFacilityMapService, FakeFacilityMapService>();
        builder.Services.AddSingleton<VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsService>(HarnessConditions());
        builder.Services.AddSingleton<VeloTime.WebUI.Mud.Client.Conditions.IFacilityConditionsAdminService>(
            FakeFacilityConditionsAdminService.HallWithSensor(FacilityId, DateTimeOffset.UtcNow));
        builder.Services.AddSingleton<IRiderSessionService, FakeRiderSessionService>();
        builder.Services.AddSingleton<VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService, HarnessRiderConditionsService>();
        builder.Services.AddSingleton<VeloTime.WebUI.Mud.Client.Conditions.IRacePaceService>(new FakeRacePaceService(FacilityId));
        builder.Services.AddSingleton<IDeviceRecordingService, HarnessDeviceRecordingService>();
        builder.Services.AddSingleton<IExportService, FakeExportService>();
        builder.Services.AddSingleton<IRankingProfileService, FakeRankingProfileService>();
        builder.Services.AddSingleton<IRiderLiveService, FakeRiderLiveService>();
        builder.Services.AddScoped<ITransponderManagementService, FakeTransponderManagementService>();
        builder.Services.AddScoped<ITransponderStatusService, FakeTransponderStatusService>();
        // The My riding overview composes the fakes above; VELOTIMER_HARNESS_LIVE=1 puts the rider on track now.
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(HarnessLiveStatistics(Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_LIVE") == "1"));
        builder.Services.AddScoped<IRiderOverviewService, VeloTime.WebUI.Mud.Services.RiderOverviewService>();
        builder.Services.AddScoped<IAdminLookupService, FakeAdminLookupService>();
        builder.Services.AddScoped<ITransponderOwnerService, FakeTransponderOwnerService>();
        // MainLayout hosts the notification banner: no active notices in the harness.
        var notices = EmptyNotifications.Add(builder.Services);
        // VELOTIMER_HARNESS_CONSENT=1 turns on the cookie consent banner and its /consent endpoint.
        var consent = Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_CONSENT") == "1";
        builder.Services.AddScoped<VeloTime.WebUI.Mud.Client.Privacy.CookieConsentState>();
        if (consent)
        {
            builder.Configuration["CookieConsent:Enabled"] = "true";
            builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
            VeloTime.WebUI.Mud.Privacy.CookieConsentHosting.AddVeloTimeCookiePolicy(builder);
        }
        // VELOTIMER_HARNESS_NOTICES=1 shows sample notices in the bell and banner.
        if (Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_NOTICES") == "1")
            notices.Default = () => new(new(DateTimeOffset.UtcNow, null,
            [
                new(Guid.Parse("30000000-0000-0000-0000-000000000001"), 1, new(
                    new("Track closed Saturday", "The velodrome is closed for maintenance on Saturday 6 December. Timing resumes on Sunday."),
                    new("Banen er stengt lørdag", "Velodromen er stengt for vedlikehold lørdag 6. desember. Tidtakingen starter igjen søndag.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Warning, DateTimeOffset.UtcNow.AddHours(-2), null, null),
                new(Guid.Parse("30000000-0000-0000-0000-000000000002"), 1, new(
                    new("New statistics pages", "Your riding sessions now show sets and moving time."),
                    new("Nye statistikksider", "Øktene dine viser nå drag og tid i bevegelse.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Info, DateTimeOffset.UtcNow.AddDays(-1), null, null),
                new(Guid.Parse("30000000-0000-0000-0000-000000000006"), 1, new(
                    new("Pursuit start moved", "The pursuit start line is on the back straight this week while the finish loop is repaired."),
                    new("Forfølgelsesstart flyttet", "Startstreken for forfølgelse er på bakrettstrekket denne uka mens målsløyfa repareres.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Warning, DateTimeOffset.UtcNow.AddHours(-1), null, null,
                    FacilityId, "Harness Arena"),
            ]), null);
        if (Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_NOTICES") == "1")
        {
            var now = DateTimeOffset.UtcNow;
            notices.Admin.AddRange(
            [
                new(Guid.Parse("30000000-0000-0000-0000-000000000001"), 1, new(
                    new("Track closed Saturday", "The velodrome is closed for maintenance on Saturday 6 December. Timing resumes on Sunday."),
                    new("Banen er stengt lørdag", "Velodromen er stengt for vedlikehold lørdag 6. desember. Tidtakingen starter igjen søndag.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Warning, new(VeloTime.Module.Notifications.Interface.NotificationAudienceKind.Everyone),
                    now.AddHours(-2), now.AddDays(5), now.AddHours(-3), now.AddHours(-3)),
                new(Guid.Parse("30000000-0000-0000-0000-000000000003"), 2, new(
                    new("Coaches meeting", "Coaches meet in the infield at 18:00 on Thursday."),
                    new("Trenermøte", "Trenerne møtes på innerbanen klokka 18 torsdag.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Info, new(VeloTime.Module.Notifications.Interface.NotificationAudienceKind.Role, Role: "coach"),
                    now.AddDays(2), now.AddDays(4), now.AddDays(-1), now.AddDays(-1)),
                new(Guid.Parse("30000000-0000-0000-0000-000000000004"), 3, new(
                    new("Timing outage", "Lap times from this morning are delayed."),
                    new("Feil i tidtakingen", "Rundetider fra i morges er forsinket.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Error, new(VeloTime.Module.Notifications.Interface.NotificationAudienceKind.Authenticated),
                    now.AddDays(-3), now.AddDays(-2), now.AddDays(-3), now.AddDays(-2)),
                new(Guid.Parse("30000000-0000-0000-0000-000000000005"), 1, new(
                    new("Your transponder", "Your transponder subscription ends next week."),
                    new("Transponderen din", "Abonnementet på transponderen din går ut neste uke.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Info, new(VeloTime.Module.Notifications.Interface.NotificationAudienceKind.User,
                        RecipientIssuer: HarnessIssuer, RecipientSubject: OtherOwnerId.ToString("D")),
                    now.AddHours(-1), now.AddDays(3), now.AddHours(-1), now.AddHours(-1)),
                new(Guid.Parse("30000000-0000-0000-0000-000000000006"), 1, new(
                    new("Pursuit start moved", "The pursuit start line is on the back straight this week while the finish loop is repaired."),
                    new("Forfølgelsesstart flyttet", "Startstreken for forfølgelse er på bakrettstrekket denne uka mens målsløyfa repareres.")),
                    VeloTime.Module.Notifications.Interface.NotificationSeverity.Warning, new(VeloTime.Module.Notifications.Interface.NotificationAudienceKind.Everyone),
                    now.AddHours(-1), now.AddDays(6), now.AddHours(-1), now.AddHours(-1), FacilityId),
            ]);
        }

        // Admin reference pages: installations in each reachability state and a recompute backlog with one running job.
        builder.Services.AddSingleton(PlatformServiceTests.TestProxy.Create<IInfrastructureAdministrationService>((method, args) => method.Name switch
        {
            nameof(IInfrastructureAdministrationService.GetFacilitiesAsync) => (IReadOnlyList<VeloTime.Module.Facilities.Interface.Data.FacilityDTO>)
            [
                new VeloTime.Module.Facilities.Interface.Data.FacilityDTO { Id = FacilityId, Name = "Harness Arena", LiveTiming = !LiveTimingOff,
                    OpeningDate = new DateOnly(2025, 9, 1), Layouts = [HarnessLayoutId], Latitude = 59.9178, Longitude = 10.7600 },
                new VeloTime.Module.Facilities.Interface.Data.FacilityDTO { Id = SecondFacilityId, Name = "Harness Ice Hall",
                    OpeningDate = new DateOnly(2027, 1, 15), CurrentSport = VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating }
            ],
            nameof(IInfrastructureAdministrationService.GetFacilityVisibilityAsync) => new VeloTime.Module.Facilities.Interface.Data.FacilityVisibilitySnapshot
            {
                Facilities = [new() { FacilityId = FacilityId, Website = true }]
            },
            nameof(IInfrastructureAdministrationService.GetFacilitySubscriptionAsync) or nameof(IInfrastructureAdministrationService.SetFacilitySubscriptionAsync) =>
                new VeloTime.Module.Facilities.Interface.Data.FacilitySubscriptionDTO
                {
                    FacilityId = FacilityId,
                    Features =
                    [
                        new() { Feature = "website", Active = true, InEffect = true, ValidUntilUtc = DateTimeOffset.UtcNow.Date.AddDays(31), ChangedBy = "Harness Admin", ChangedAtUtc = DateTimeOffset.UtcNow.AddDays(-2), Version = 2 },
                        new() { Feature = "displays", Version = 0 },
                    ],
                    History =
                    [
                        new() { Feature = "website", Active = true, ValidUntilUtc = DateTimeOffset.UtcNow.Date.AddDays(31), Note = "One month trial", ChangedBy = "Harness Admin", ChangedAtUtc = DateTimeOffset.UtcNow.AddDays(-2) },
                        new() { Feature = "website", Active = false, ChangedBy = "Harness Admin", ChangedAtUtc = DateTimeOffset.UtcNow.AddDays(-9) },
                    ]
                },
            nameof(IInfrastructureAdministrationService.GetInstallationsAsync) or nameof(IInfrastructureAdministrationService.GetManagedInstallationsAsync) => (IReadOnlyList<InstallationDTO>)
            [
                new InstallationDTO { Id = MovedInstallationId, AgentId = "x2-finish", FacilityId = FacilityId, LastSeen = DateTime.UtcNow.AddSeconds(-20), TimingSystem = new() { Name = "MyLaps_X2" },
                    // One agent in front of several decoders (#159): one remembers less, one is away.
                    Capabilities = new() { ReportedAtUtc = DateTime.UtcNow.AddMinutes(-5), AgentType = "P3", AgentVersion = "2.1.0", ControlProtocolVersion = 2, Capabilities =
                    [
                        new() { Name = "passing-replay", PassingReplay = new() { Mode = "Source", SupportsLoopFilter = true, OldestAvailableUtc = DateTime.UtcNow.AddDays(-10), Loops =
                        [
                            new() { LoopId = "finish", Available = true, OldestAvailableUtc = DateTime.UtcNow.AddDays(-10) },
                            new() { LoopId = "200m", Available = true, OldestAvailableUtc = DateTime.UtcNow.AddDays(-2) },
                            new() { LoopId = "backstretch", Available = false }
                        ] } }
                    ] } },
                new InstallationDTO { AgentId = "p3-backstretch", FacilityId = FacilityId, LastSeen = DateTime.UtcNow.AddMinutes(-25), TimingSystem = new() { Name = "MyLaps_P3" } },
                new InstallationDTO { AgentId = "x2-old-venue", LastSeen = DateTime.UtcNow.AddDays(-3), TimingSystem = new() { Name = "Unknown" } },
                new InstallationDTO { AgentId = "dummy", TimingSystem = new() { Name = "Unknown" } },
                // Agent onboarding (docs/agent-onboarding-plan.md): one waiting for enrollment, one revoked.
                new InstallationDTO { Id = PendingInstallationId, AgentId = "p3-new-venue", AgentStatus = "Pending", Description = "New venue",
                    EnrollmentCodeExpiresAtUtc = DateTime.UtcNow.AddHours(47), TimingSystem = new() { Name = "MyLaps_P3" } },
                new InstallationDTO { AgentId = "x2-old-hall", AgentStatus = "Revoked", LastSeen = DateTime.UtcNow.AddDays(-40), TimingSystem = new() { Name = "MyLaps_X2" } }
            ],
            nameof(IInfrastructureAdministrationService.IssueAgentEnrollmentCodeAsync) or nameof(IInfrastructureAdministrationService.ReactivateAgentAsync) =>
                new EnrollmentCodeDTO { AgentId = "p3-new-venue", Code = "VT-K7Q2M-XB4TD-9RZ3W-HN6PA", ExpiresAtUtc = DateTime.UtcNow.AddHours(48) },
            // Dated facility changes (#151): one installation that moved here from another facility; saving echoes the request.
            nameof(IInfrastructureAdministrationService.GetInstallationFacilityAssignmentsAsync) => (IReadOnlyList<InstallationFacilityAssignmentDTO>)((Guid)args![0]! == MovedInstallationId
                ? [
                    new(Guid.Parse("0000000d-0000-0000-0000-000000000001"), MovedInstallationId, SecondFacilityId, null, new DateTime(2026, 9, 14, 8, 0, 0, DateTimeKind.Utc)),
                    new(Guid.Parse("0000000d-0000-0000-0000-000000000002"), MovedInstallationId, FacilityId, new DateTime(2026, 10, 1, 6, 0, 0, DateTimeKind.Utc), null)
                ] : []),
            nameof(IInfrastructureAdministrationService.SaveInstallationAsync) => new InstallationDTO
            {
                Id = (Guid?)args![0] ?? PendingInstallationId, AgentId = ((SaveInstallationRequest)args[1]!).AgentId,
                FacilityId = ((SaveInstallationRequest)args[1]!).FacilityId ?? Guid.Empty, TimingSystem = new() { Name = ((SaveInstallationRequest)args[1]!).TimingSystem }
            },
            nameof(IInfrastructureAdministrationService.RevokeAgentAsync) => new InstallationDTO { Id = PendingInstallationId, AgentId = "p3-new-venue", AgentStatus = "Revoked", TimingSystem = new() { Name = "MyLaps_P3" } },
            nameof(IInfrastructureAdministrationService.GetPassingReplaysAsync) => (IReadOnlyList<PassingReplayRequestDTO>)[],
            nameof(IInfrastructureAdministrationService.GetLayoutsAsync) => (Guid)args![0]! == FacilityId
                ? (IReadOnlyList<VeloTime.Module.Facilities.Interface.Data.CourseLayoutDTO>)[HarnessLayout]
                : (IReadOnlyList<VeloTime.Module.Facilities.Interface.Data.CourseLayoutDTO>)[],
            // Track map (docs/track-map-plan.md): saving echoes the request.
            nameof(IInfrastructureAdministrationService.GetLayoutHistoryAsync) => new VeloTime.Module.Facilities.Interface.Data.CourseLayoutHistoryDTO
            {
                LayoutId = HarnessLayoutId, Assignments = [new() { ValidFromUtc = null, ValidToUtc = null }],
                Revisions = [new() { RevisionId = Guid.NewGuid(), ValidFromUtc = null, ValidToUtc = null, Segments = HarnessLayout.Segments.Select(segment =>
                    new VeloTime.Module.Facilities.Interface.Data.CourseSegmentHistoryDTO { Order = segment.Order, StartPointId = segment.Start.Id, EndPointId = segment.End.Id, Length = segment.Length }).ToArray() }]
            },
            nameof(IInfrastructureAdministrationService.SetLayoutOutlineAsync) => new VeloTime.Module.Facilities.Interface.Data.CourseLayoutDTO
            {
                Id = HarnessLayoutId, FacilityId = FacilityId, Segments = HarnessLayout.Segments,
                Outline = ((VeloTime.Module.Facilities.Interface.Data.SetCourseLayoutOutlineRequest)args![2]!).Outline,
                OutlineSource = ((VeloTime.Module.Facilities.Interface.Data.SetCourseLayoutOutlineRequest)args[2]!).Source
            },
            nameof(IInfrastructureAdministrationService.SetFacilityLocationAsync) => new VeloTime.Module.Facilities.Interface.Data.FacilityDTO
            {
                Id = FacilityId, Name = "Harness Arena", Layouts = [HarnessLayoutId],
                Latitude = ((VeloTime.Module.Facilities.Interface.Data.SetFacilityLocationRequest)args![1]!).Latitude,
                Longitude = ((VeloTime.Module.Facilities.Interface.Data.SetFacilityLocationRequest)args[1]!).Longitude
            },
            // Facility sport (docs/multi-sport-plan.md): track cycling until a skating season set from the first of next month.
            nameof(IInfrastructureAdministrationService.GetFacilitySportsAsync) => (IReadOnlyList<VeloTime.Module.Facilities.Interface.Data.FacilitySportAssignmentDTO>)HarnessSports,
            nameof(IInfrastructureAdministrationService.SetFacilitySportAsync) => new VeloTime.Module.Facilities.Interface.Data.SetFacilitySportResponse(Guid.NewGuid(), HarnessSports),
            _ => throw new NotSupportedException(method.Name)
        }));
        builder.Services.AddSingleton(PlatformServiceTests.TestProxy.Create<IStatisticsAdministrationService>((method, args) => method.Name switch
        {
            nameof(IStatisticsAdministrationService.GetRecomputeOverviewAsync) => new Stats.RecomputeOverviewDTO(
                new Stats.RecomputeBacklogDTO(42, 1, 1, DateTimeOffset.UtcNow.AddMinutes(-12), "HttpRequestException: timing unavailable", [], 3, 0, null),
                [
                    new(Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(-3), null, null, null, FacilityId, Stats.RecomputeJobTrigger.CourseConfiguration,
                        Guid.NewGuid(), null, null, DateTimeOffset.UtcNow.AddMinutes(-3), Stats.RecomputeJobStatus.Running, 541, 520, 0, null, null),
                    new(Guid.NewGuid(), null, null, Guid.NewGuid(), null, null, Stats.RecomputeJobTrigger.DernyTransponder, null, null, null,
                        DateTimeOffset.UtcNow.AddMinutes(-5), Stats.RecomputeJobStatus.Completed, 1, 0, 0, null, DateTimeOffset.UtcNow.AddMinutes(-4)),
                    new(Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(-1), null, null, null, null, Stats.RecomputeJobTrigger.Admin, null, "After layout fix", null,
                        DateTimeOffset.UtcNow.AddMinutes(-12), Stats.RecomputeJobStatus.Running, 120, 42, 1, "HttpRequestException: timing unavailable", null),
                    new(Guid.NewGuid(), null, null, null, null, null, Stats.RecomputeJobTrigger.Migration, null, "MultiSetBestWindows", null,
                        DateTimeOffset.UtcNow.AddDays(-2), Stats.RecomputeJobStatus.Completed, 800, 0, 0, null, DateTimeOffset.UtcNow.AddDays(-2).AddMinutes(30))
                ]),
            // Statistics definitions (/admin/statistics/configurations) with a version history.
            nameof(IStatisticsAdministrationService.GetItemsAsync) => StatisticsDefinitionSamples.Items,
            nameof(IStatisticsAdministrationService.GetConfigurationsAsync) => StatisticsDefinitionSamples.Configurations,
            nameof(IStatisticsAdministrationService.GetConfigurationViewsAsync) => StatisticsDefinitionSamples.ConfigurationViews,
            nameof(IStatisticsAdministrationService.GetConfigurationVersionsAsync) => StatisticsDefinitionSamples.Versions((Guid)args[0]!),
            // Entries (/admin/statistics/entries) with two manual decisions to review.
            nameof(IStatisticsAdministrationService.ListEntriesAsync) => new Stats.AdminStatisticsEntriesPageDTO([], null, null),
            nameof(IStatisticsAdministrationService.GetCoursePointNamesAsync) => StatisticsDefinitionSamples.PointNames,
            nameof(IStatisticsAdministrationService.ListManualDecisionReviewsAsync) => new Stats.ManualDecisionReviewsPageDTO(StatisticsDefinitionSamples.Reviews, null),
            nameof(IStatisticsAdministrationService.ResolveManualDecisionReviewAsync) => null,
            nameof(IStatisticsAdministrationService.SaveItemAsync) or nameof(IStatisticsAdministrationService.SaveConfigurationAsync) => null,
            _ => throw new NotSupportedException(method.Name)
        }));

        // "Transponders seen here" (/admin/timing/transponders-seen): one public owner, one private rider, one unowned chip.
        builder.Services.AddSingleton(PlatformServiceTests.TestProxy.Create<ITranspondersSeenService>((_, args) => (IReadOnlyList<TransponderSeenView>)
        [
            new(Guid.NewGuid(), "MylapsProChip", "106187718", "HT-24422", "Red bike", DateTimeOffset.UtcNow.AddMinutes(-4), 38, 2, 5, 118, 104.6, 41, 36.2, "Harness Rider", false),
            new(Guid.NewGuid(), "MylapsProChip", "106187719", "HT-24423", "", DateTimeOffset.UtcNow.AddHours(-3), 12, 7, 9, 61, 70.4, 12, 15.8, null, true),
            new(Guid.NewGuid(), "MylapsProChip", "106187720", "", "Club spare", DateTimeOffset.UtcNow.AddDays(-2), 4, 0, 0, null, null, null, null, null, false),
            new(HarnessDerny, "MylapsProChip", "106187721", "HT-24425", "Derny", DateTimeOffset.UtcNow.AddMinutes(-12), 64, 0, 1, 131, 127.2, 44, 43.1, null, false),
        ]));
        // Derny transponders at the harness facility: the derny above is marked.
        builder.Services.AddSingleton<IDernyTransponderService>(new FakeDernyTransponderService([HarnessDerny]));
        // Periods left off leaderboards (/admin/leaderboard-exclusions): one ahead, a derny night and a past race.
        builder.Services.AddSingleton<ILeaderboardExclusionService>(new FakeLeaderboardExclusionService(FacilityId, DateTimeOffset.UtcNow));

        // Coach access (phase 3): My sessions for the user and one coached rider, and Account → Privacy coaches.
        builder.Services.AddSingleton(HarnessCoachAccess());

        // Info screens over a fake Displays API: /d/sample (light, English), /d/sample-dark (dark, Norwegian).
        var displayStart = DateTimeOffset.UtcNow;
        var displays = new DisplaySamples.FakeDisplaysApi(slug => slug switch
        {
            "sample" => DisplaySamples.Content(displayStart),
            "sample-dark" => DisplaySamples.Content(displayStart, VeloTime.Module.Displays.Interface.DisplayTheme.Dark,
                VeloTime.Module.Displays.Interface.DisplayLanguage.NorwegianBokmal, slug: "sample-dark"),
            // A dark club logo on the standard (dark) header and on a light header and footer.
            "sample-dark-logo" or "sample-light-header" => DarkLogoSample(slug),
            // Facility notices in the footer (in place of the footer text), and with the footer switched off.
            "sample-notices" => DisplaySamples.Content(displayStart, slug: "sample-notices") with { Notices = HarnessDisplayNotices },
            "sample-notices-no-footer" => DisplaySamples.Content(displayStart, slug: "sample-notices-no-footer") is var bare
                ? bare with { Footer = bare.Footer with { Enabled = false }, Notices = HarnessDisplayNotices } : null,
            // Latest 200 m results with the 100 m intermediate time in the split column.
            "sample-intermediates" => IntermediatesSample(displayStart),
            // Riders live on the track map: alone, and beside the latest results (dark, Norwegian).
            "sample-challenge" => DisplaySamples.Challenges(displayStart, VeloTime.Module.Displays.Interface.DisplayTheme.Light),
            "sample-challenge-dark" => DisplaySamples.Challenges(displayStart, VeloTime.Module.Displays.Interface.DisplayTheme.Dark),
            "sample-track" => FacilityLiveSamples.Screen(DisplaySamples.Content(displayStart, slug: slug), alone: true),
            // The same with speed, 200 m time and laps under the names.
            "sample-track-values" => FacilityLiveSamples.Screen(DisplaySamples.Content(displayStart, slug: slug), alone: true, values: true),
            "sample-track-values-dark" => FacilityLiveSamples.Screen(DisplaySamples.Content(displayStart, VeloTime.Module.Displays.Interface.DisplayTheme.Dark,
                VeloTime.Module.Displays.Interface.DisplayLanguage.NorwegianBokmal, slug: slug), alone: false, values: true),
            "sample-track-dark" => FacilityLiveSamples.Screen(DisplaySamples.Content(displayStart, VeloTime.Module.Displays.Interface.DisplayTheme.Dark,
                VeloTime.Module.Displays.Interface.DisplayLanguage.NorwegianBokmal, slug: slug), alone: false),
            _ => null
        });
        builder.Services.AddHttpClient(VeloTime.WebUI.Mud.Displays.DisplayContentReader.ClientName,
                client => client.BaseAddress = new("http://displays.invalid"))
            .ConfigurePrimaryHttpMessageHandler(() => displays);
        builder.Services.AddScoped<VeloTime.WebUI.Mud.Displays.DisplayContentReader>();
        // The facility live stream behind the track map screens: seven riders at steady speeds.
        builder.Services.AddHttpClient(VeloTime.WebUI.Mud.Services.FacilityLiveRelay.HttpClientName,
                client => { client.BaseAddress = new("http://statistics.invalid"); client.Timeout = Timeout.InfiniteTimeSpan; })
            .ConfigurePrimaryHttpMessageHandler(() => new FacilityLiveSamples.Riding());
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<VeloTime.WebUI.Mud.Services.FacilityLiveRelay>();
        // Info-screen admin (/admin/displays) over an in-memory Displays admin API; uploads show through the asset proxy.
        var displayAdmin = new FakeDisplaysAdministration();
        displays.ExtraAssets = displayAdmin.AssetBytes;
        // "Who can open" on the admin page applies to the sample screens.
        displays.Access = _ => new(displayAdmin.ScreenAccess.Networks, displayAdmin.ScreenAccess.Key is { } screenKey
            ? VeloTime.Module.Displays.Interface.DisplayNetworks.Hash(screenKey) : null);
        builder.Services.AddSingleton<VeloTime.WebUI.Mud.Displays.DisplayAccessRules>();
        builder.Services.AddSingleton<IDisplaysAdministrationService>(displayAdmin);
        // Challenge admin (/admin/challenges): one challenge in each state.
        builder.Services.AddSingleton<IChallengesAdministrationService>(new FakeChallengesAdministration());
        // Challenges for riders (/challenges, /me/trophies and the overview cards).
        builder.Services.AddSingleton<IChallengesService>(new FakeChallenges());
        // Riding teams (/me/teams).
        builder.Services.AddSingleton<IRidingTeamsService>(new FakeRidingTeams());
        builder.Services.AddSingleton<ITeamEffortsService>(new FakeTeamEfforts { Power = true });
        // Admin Overview (/admin): agents and loops at the harness facility, and the facility saved on the account.
        builder.Services.AddSingleton(HarnessLoopHealth());
        builder.Services.AddSingleton<IDeadLetterService, FakeDeadLetterService>();
        builder.Services.AddSingleton<IBugReportService, FakeBugReportService>();
        builder.Services.AddSingleton<IAdminFacilityService, FakeAdminFacilityService>();
        builder.Services.AddScoped<AdminFacilityChoice>();
        builder.Services.AddSingleton<IFacilityActivityService, FakeFacilityActivityService>();
        builder.Services.AddScoped<IFacilityOverviewService, HarnessFacilityOverviewService>();

        await using var app = builder.Build();
        var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(minutes);
        if (consent) app.UseCookiePolicy();
        app.UseRequestLocalization();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();
        // The visitor's address, which the gateway passes on in production; as an allowed documentation address here.
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(context.Request.Headers["X-Test-Address"].FirstOrDefault() ?? "203.0.113.7");
            return next(context);
        });
        VeloTime.WebUI.Mud.Displays.DisplayAccessMiddleware.UseDisplayAccess(app);
        app.MapGet("/api/admin/displays/client-address", (HttpContext context) =>
            Http.Ok(new { address = VeloTime.WebUI.Mud.Endpoints.DisplayScreenEndpoints.PublicClientAddress(context) }));
        if (consent)
        {
            VeloTime.WebUI.Mud.Privacy.CookieConsentHosting.MapCookieConsentEndpoints(app);
            app.MapGet("/api/antiforgery", (HttpContext context, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery) =>
                Http.Ok(antiforgery.GetAndStoreTokens(context).RequestToken));
        }

        VeloTime.WebUI.Mud.Endpoints.LegacyRiderRouteEndpoints.MapLegacyRiderRouteEndpoints(app);
        app.MapGet("/__test/ready", () => Http.Json(new { ready = true, deadlineUtc = deadline, webAssemblyHosted = false, renderMode = "InteractiveServer(prerender:false)" }));
        app.MapGet("/__test/evidence", () => Http.Json(store.Evidence()));
        app.MapGet("/__test/time-zones", () => Http.Json(new
        {
            source = "TimeZoneInfo.GetSystemTimeZones() mapped to IANA ids (Profiles API catalogue algorithm)",
            count = HarnessStore.Zones.Count,
            containsEuropeOslo = HarnessStore.Zones.Any(zone => zone.Id == "Europe/Oslo"),
            zones = HarnessStore.Zones
        }));
        app.MapPost("/__test/reset", () => { store.Reset(); return Http.Ok(store.Evidence()); });
        app.MapPost("/__test/fail-next/{operation}", (string operation) =>
        {
            if (operation is not ("get" or "save" or "zones")) return Http.BadRequest();
            store.FailNext[operation] = true;
            return Http.Ok();
        });
        // Simulates a Displays outage for the screens (on) or recovery (off).
        app.MapPost("/__test/displays/outage/{state}", (string state) =>
        {
            displays.Override = state == "on" ? _ => throw new HttpRequestException("Injected displays outage") : null;
            return Http.Ok(new { outage = displays.Override is not null });
        });
        // Simulates another admin saving the lobby display, so the next save meets a version conflict.
        app.MapPost("/__test/displays/save-elsewhere", () =>
        {
            displayAdmin.SaveElsewhere(FakeDisplaysAdministration.LobbyId, draft => draft with { Name = draft.Name + " (edited elsewhere)" });
            return Http.Ok();
        });
        app.MapPost("/__test/shutdown", () => { shutdown.TrySetResult(); return Http.Ok(new { stopping = true }); });
        app.MapGet("/registrationDates.js", () => Http.File(
            Path.Combine(repository, "src", "WebUI.Mud.Client", "wwwroot", "registrationDates.js"), "text/javascript"));
        MapPackageAsset(app, "MudBlazor", "MudBlazor.min.js");
        MapPackageAsset(app, "MudBlazor", "MudBlazor.min.css");
        MapPackageAsset(app, "Microsoft.AspNetCore.App.Internal.Assets", "blazor.web.js", "/_framework/blazor.web.js");
        // Design tokens, self-hosted fonts, theme.js and the info-screen assets from the tokens library.
        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = "/_content/VeloTime.Ui.Tokens",
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.Combine(repository, "src", "Ui.Tokens", "wwwroot"))
        });
        // The WebUI stylesheet.
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.Combine(repository, "src", "WebUI.Mud", "wwwroot"))
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.Combine(repository, "src", "WebUI.Mud.Client", "wwwroot"))
        });
        app.MapGet("/VeloTime.WebUI.Mud.Client.styles.css", () => Http.File(Path.Combine(repository, "src", "WebUI.Mud.Client", "obj", "Debug",
            "net10.0", "scopedcss", "bundle", "VeloTime.WebUI.Mud.Client.styles.css"), "text/css"));
        VeloTime.WebUI.Mud.Endpoints.DisplayScreenEndpoints.MapDisplayScreenEndpoints(app);
        VeloTime.WebUI.Mud.Endpoints.FacilityLiveEndpoints.MapFacilityLiveEndpoints(app);
        app.MapRazorComponents<HostDocument>().AddInteractiveServerRenderMode().AddAdditionalAssemblies(typeof(Routes).Assembly);

        await app.StartAsync();
        try
        {
            var address = $"http://127.0.0.1:{port}";
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                // A coach (VELOTIMER_DISPLAY_SETTINGS_BROWSER_ROLE=coach) holds no admin permission: probe My sessions instead.
                var adminProbe = AccessRoles.Find(Environment.GetEnvironmentVariable("VELOTIMER_DISPLAY_SETTINGS_BROWSER_ROLE")) is { ObjectType: AccessObjectTypes.Rider }
                    ? "/me/sessions" : "/admin/displays";
                foreach (var route in new[] { "/__test/ready", "/me/account", "/registrationDates.js", "/_framework/blazor.web.js", "/d/sample", "/_content/VeloTime.Ui.Tokens/display.js", adminProbe })
                {
                    using var response = await client.GetAsync(address + route);
                    Assert.True(response.IsSuccessStatusCode, $"{route} returned {(int)response.StatusCode}.");
                }
            }
            var ready = $"VELOTIMER_DISPLAY_SETTINGS_BROWSER_READY {address}/me/account (deadline {deadline:O})";
            Console.WriteLine(ready);
            Console.Error.WriteLine(ready);
            await Task.WhenAny(shutdown.Task, Task.Delay(deadline - DateTimeOffset.UtcNow));
        }
        finally
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await app.StopAsync(stop.Token);
        }
    }

    [Fact]
    public async Task Evidence_ResetAndOwnershipMutation_CompleteConcurrently()
    {
        var store = new HarnessStore();
        var service = new FakeTransponderManagementService(store);
        using var start = new Barrier(3);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var tasks = new[]
        {
            Task.Run(() => { start.SignalAndWait(timeout.Token); for (var i = 0; i < 200; i++) { timeout.Token.ThrowIfCancellationRequested(); store.Evidence(); } }),
            Task.Run(async () => { start.SignalAndWait(timeout.Token); for (var i = 0; i < 200; i++) { timeout.Token.ThrowIfCancellationRequested(); await service.RegisterOwnershipAsync(new("TEST", DateTimeOffset.UtcNow, null, null), false); } }),
            Task.Run(() => { start.SignalAndWait(timeout.Token); for (var i = 0; i < 200; i++) { timeout.Token.ThrowIfCancellationRequested(); store.Reset(); } })
        };
        await Task.WhenAll(tasks).WaitAsync(timeout.Token);
        store.Reset();
        lock (store.Transponders) Assert.Equal(2, store.Transponders.Count);
    }

    public sealed class HostDocument : ComponentBase
    {
        [CascadingParameter] public HttpContext? Context { get; set; }
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            var culture = Context?.Features.Get<Microsoft.AspNetCore.Localization.IRequestCultureFeature>()?.RequestCulture.UICulture.Name == "nb-NO" ? "nb-NO" : "en";
            var site = VeloTime.WebUI.Mud.Client.Services.SiteSport.Resolve(
                Context?.Request.Cookies[VeloTime.WebUI.Mud.Client.Services.SiteSport.Cookie],
                Context?.Request.Headers[VeloTime.WebUI.Mud.Client.Services.SiteSport.Header].ToString(), null);
            builder.OpenElement(0, "html");
            builder.AddAttribute(1, "lang", culture);
            builder.AddAttribute(1, "data-vt-sport", site.Skating ? "skating" : "cycling");
            builder.OpenElement(2, "head");
            builder.AddMarkupContent(3, """
                <meta charset="utf-8"><base href="/"><title>VeloTime display settings harness (TEST ONLY)</title>
                <link rel="stylesheet" href="/_content/MudBlazor/MudBlazor.min.css">
                <link rel="stylesheet" href="/_content/VeloTime.Ui.Tokens/velotime-tokens.css">
                <link rel="stylesheet" href="/_content/VeloTime.Ui.Tokens/velotime-display.css">
                <link rel="stylesheet" href="/css/velotime.css">
                <link rel="stylesheet" href="/VeloTime.WebUI.Mud.Client.styles.css">
                <script src="/_content/VeloTime.Ui.Tokens/theme.js"></script>
                """);
            builder.CloseElement();
            builder.OpenElement(4, "body");
            builder.OpenComponent<Routes>(5);
            builder.AddComponentParameter(5, nameof(Routes.Sport), site.Sport);
            builder.AddComponentParameter(5, nameof(Routes.HostSport), site.HostSport);
            builder.AddComponentRenderMode(new InteractiveServerRenderMode(prerender: false));
            builder.CloseComponent();
            // Test-only language bridge: cookie-backed, same contract as language.js state/select.
            builder.AddMarkupContent(6, """
                <script>
                window.velotimeLanguage = {
                  state: () => ({ language: document.documentElement.lang === "nb-NO" ? "nb-NO" : "en", preferenceUnavailable: false }),
                  select: (language, returnUrl) => {
                    const value = encodeURIComponent("c=" + language + "|uic=" + language);
                    document.cookie = ".AspNetCore.Culture=" + value + "; path=/; SameSite=Lax";
                    window.location.assign(returnUrl || "/");
                  }
                };
                </script>
                <script src="/sport.js"></script>
                <script src="/_content/MudBlazor/MudBlazor.min.js"></script>
                <script src="/_framework/blazor.web.js"></script>
                """);
            builder.CloseElement();
            builder.CloseElement();
        }
    }

    /// <summary>The rider the harness user coaches with VELOTIMER_DISPLAY_SETTINGS_BROWSER_ROLE=coach.</summary>
    public static readonly Guid CoachedRiderId = Guid.Parse("0000000c-0000-0000-0000-00000000000c");

    /// <summary>Everyone the coach follows on Squad live: <see cref="CoachedRiderId"/> first, the last one off the track.</summary>
    public static readonly IReadOnlyList<(Guid Id, string Name)> SquadRiders =
    [
        (CoachedRiderId, "Kari Rider"),
        (Guid.Parse("0000000c-0000-0000-0000-0000000000a1"), "Ola Sprint"),
        (Guid.Parse("0000000c-0000-0000-0000-0000000000a2"), "Nora Bane"),
        (Guid.Parse("0000000c-0000-0000-0000-0000000000a3"), "Per Pause"),
    ];

    /// <summary>Account → Privacy: two coaches (one unnamed, one ending), an open invite, and the coached rider.</summary>
    /// <summary>The Statistics client the overview reads the live session from: on track for 34 minutes, or not riding (204).</summary>
    private static VeloTime.Module.Statistics.Client.IStatisticsClient HarnessLiveStatistics(bool riding) =>
        PlatformServiceTests.TestProxy.Create<VeloTime.Module.Statistics.Client.IStatisticsClient>((method, _) =>
        {
            if (!riding || method.Name != nameof(VeloTime.Module.Statistics.Client.IStatisticsClient.GetOwnLiveSessionAsync))
                throw new VeloTime.Module.Statistics.Client.ApiException("No Content", 204, "", new Dictionary<string, IEnumerable<string>>(), null);
            var now = DateTimeOffset.UtcNow;
            var lap = Guid.Parse("0000000c-0000-0000-0000-0000000000a1");
            return new VeloTime.Module.Statistics.Client.RiderLiveSessionDTO
            {
                Session = new() { Id = Guid.NewGuid(), FacilityId = FacilityId, TimeStart = now.AddMinutes(-34), TimeEnd = now.AddSeconds(-12),
                    DistanceMetres = 18_200, MovingTime = "00:31:00", TimeOnTrack = "00:34:00", Items = [], Sport = "TrackCycling" },
                Samples = [new() { CoursePointStartId = lap, CoursePointEndId = lap, TimeEnd = now.AddSeconds(-12), Duration = "00:00:18.94" }],
                Entries = [],
            };
        });

    private static readonly Guid SecondFacilityId = Guid.Parse("0000000f-0000-0000-0000-000000000002");

    /// <summary>The Overview's agents and loops: an online X2 with a loop flagging weak reads and an idle P3.</summary>
    private static ILoopHealthAdministrationService HarnessLoopHealth() =>
        PlatformServiceTests.TestProxy.Create<ILoopHealthAdministrationService>((method, args) =>
        {
            var now = DateTimeOffset.UtcNow;
            IReadOnlyList<double?> trend = [12, 13, 12, 14, 13, 12, 13, 12, 14, 13, 12, 13];
            LoopHealthCurrent Loop(string id, string name, int passings, int weak = 0, bool synced = true) =>
                new(Guid.NewGuid(), id, name, now.AddSeconds(-20), 12.5, synced, passings, weak, 0, 0, trend);
            var installations = new List<LoopHealthInstallation>
            {
                new(Guid.NewGuid(), "sola-x2", "X2 decoder", now.AddSeconds(-4),
                    [Loop("1", "Finish", 412), Loop("2", "200m", 398), Loop("3", "Pursuit A", 205), Loop("4", "Green", 187, weak: 52)],
                    FacilityId, "Active", "2.4.1", now.AddMinutes(-20), null, AgentHealth.Online),
                new(Guid.NewGuid(), "sola-p3", "P3 back straight", now.AddMinutes(-42),
                    [Loop("1", "Pursuit B", 0), Loop("2", "Sprint 100m", 0)],
                    FacilityId, "Active", "2.4.1", now.AddMinutes(-12), null, AgentHealth.Idle),
            };
            return new LoopHealthOverview(now, 3600, args.Length > 1 && args[1] is Guid facility && facility != FacilityId ? [] : installations);
        });

    /// <summary>
    /// The Overview's activity: a busy track with evening peaks, busier Saturdays and quiet Fridays, a little quieter in
    /// the period before. Deterministic, so screenshots are stable for a given day.
    /// </summary>
    public sealed class FakeFacilityActivityService : IFacilityActivityService
    {
        private static readonly double[] Weekday = [18, 24, 20, 26, 12, 30, 22]; // Monday first
        private static double HourShare(int hour) => hour is < 6 or > 22 ? 0 : hour switch { >= 17 and <= 20 => 0.14, >= 7 and <= 9 => 0.08, _ => 0.03 };

        public Task<VeloTime.Module.Statistics.Interface.Data.FacilityActivitySeriesDTO> GetSeriesAsync(Guid facilityId,
            FacilityActivityPeriod period, string timeZone, CancellationToken cancellationToken = default)
        {
            var (bucket, count) = (period.Bucket, period.Count);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
            var now = DateTimeOffset.UtcNow;
            // A custom period ends with the bucket before `To`; its count is the buckets from `From`.
            var local = period.To is { } end ? TimeZoneInfo.ConvertTime(end, zone).DateTime.AddTicks(-1) : TimeZoneInfo.ConvertTime(now, zone).DateTime;
            DateTime Floor(DateTime t) => bucket switch
            {
                "hour" => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0),
                "week" => t.Date.AddDays(-(((int)t.DayOfWeek + 6) % 7)),
                _ => t.Date
            };
            DateTime Step(DateTime t, int n) => bucket switch { "hour" => t.AddHours(n), "week" => t.AddDays(7 * n), _ => t.AddDays(n) };
            var current = Floor(local);
            if (period.From is { } start)
            {
                count = 0;
                for (var at = Floor(TimeZoneInfo.ConvertTime(start, zone).DateTime); at <= current; at = Step(at, 1)) count++;
            }
            VeloTime.Module.Statistics.Interface.Data.FacilityActivityBucketDTO Bucket(DateTime start, double factor)
            {
                var day = Weekday[((int)start.DayOfWeek + 6) % 7] * (1 + 0.15 * Math.Sin(start.DayOfYear));
                var riders = bucket switch
                {
                    "hour" => day * HourShare(start.Hour) * 2.2,
                    "week" => Weekday.Sum() * (1 + 0.12 * Math.Sin(start.DayOfYear / 7.0)),
                    _ => day
                } * factor;
                // The current bucket is only partly over.
                if (start == current) riders *= bucket == "hour" ? 0.6 : bucket == "day" ? Math.Clamp(local.TimeOfDay.TotalHours / 22, 0.1, 1) : 0.7;
                var whole = (int)Math.Round(riders);
                var instant = new DateTimeOffset(start, zone.GetUtcOffset(start));
                return new(instant.ToUniversalTime(), whole, (int)Math.Round(whole * 1.3), whole * 27_500, TimeSpan.FromMinutes(whole * 62));
            }
            var buckets = Enumerable.Range(0, count).Select(i => Bucket(Step(current, i - count + 1), 1)).ToList();
            var previous = Enumerable.Range(0, count).Select(i => Bucket(Step(current, i - 2 * count + 1), 0.88)).ToList();
            return Task.FromResult(new VeloTime.Module.Statistics.Interface.Data.FacilityActivitySeriesDTO(facilityId, bucket, timeZone,
                buckets, previous, 7, now.AddSeconds(-25), TimeSpan.FromMinutes(2), now));
        }

        /// <summary>Two transponders with a low battery, riders on track a minute ago, nothing queued.</summary>
        public Task<VeloTime.Module.Statistics.Interface.Data.FacilityAttentionDTO> GetAttentionAsync(Guid facilityId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new VeloTime.Module.Statistics.Interface.Data.FacilityAttentionDTO(facilityId, 14,
                [Guid.Parse("0000000b-0000-0000-0000-000000000001"), Guid.Parse("0000000b-0000-0000-0000-000000000002")], 0,
                DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow));

        public Task<VeloTime.Module.Statistics.Interface.Data.FacilityActivityHeatmapDTO> GetHeatmapAsync(Guid facilityId,
            FacilityActivityPeriod period, string timeZone, CancellationToken cancellationToken = default)
        {
            var now = DateTimeOffset.UtcNow;
            // The series' period: the dates, or the preset's span up to now.
            var to = period.To is { } end && end < now ? end : now;
            var from = period.From ?? now - period.Bucket switch
            {
                "hour" => TimeSpan.FromHours(period.Count),
                "week" => TimeSpan.FromDays(7 * period.Count),
                _ => TimeSpan.FromDays(period.Count)
            };
            var weeks = (int)((to - from).TotalDays / 7);
            var cells = (from day in Enumerable.Range(1, 7)
                         from hour in Enumerable.Range(6, 17)
                         let average = Weekday[day - 1] * HourShare(hour) * 1.6
                         where average > 0
                         select new VeloTime.Module.Statistics.Interface.Data.FacilityActivityHeatmapCellDTO(day, hour, Math.Round(average, 1))).ToList();
            return Task.FromResult(new VeloTime.Module.Statistics.Interface.Data.FacilityActivityHeatmapDTO(facilityId, timeZone, weeks,
                from, to, cells));
        }
    }

    /// <summary>
    /// The Overview's composite read over the harness fakes, without the BFF's permission checks (the harness user holds
    /// everything): the same sections and the same Needs attention rules as FacilityOverviewService.
    /// </summary>
    public sealed class HarnessFacilityOverviewService(IServiceProvider services) : IFacilityOverviewService
    {
        public async Task<FacilityOverviewView> GetAsync(Guid facilityId, CancellationToken cancellationToken = default)
        {
            var now = DateTimeOffset.UtcNow;
            async Task<T?> Try<T>(Func<Task<T>> read) where T : class { try { return await read(); } catch (Exception) { return null; } }
            var infrastructure = services.GetRequiredService<IInfrastructureAdministrationService>();
            var visibility = await Try(() => infrastructure.GetFacilityVisibilityAsync(cancellationToken));
            var displays = await Try(() => services.GetRequiredService<IDisplaysAdministrationService>().ListAsync(facilityId, cancellationToken));
            var seen = await Try(() => services.GetRequiredService<ITranspondersSeenService>().ListAsync(facilityId, 7, cancellationToken));
            var dernies = await Try(() => services.GetRequiredService<IDernyTransponderService>().ListAsync(facilityId, cancellationToken));
            var timing = await Try(() => services.GetRequiredService<ILoopHealthAdministrationService>().GetOverviewAsync(cancellationToken, facilityId));
            var attention = await services.GetRequiredService<IFacilityActivityService>().GetAttentionAsync(facilityId, cancellationToken);
            var displaysOn = visibility?.IsVisible(facilityId, VeloTime.Module.Facilities.Interface.FacilityFeatures.Displays, now);
            return new FacilityOverviewView(facilityId, now, now.AddDays(-40).Date, visibility?.IsVisible(facilityId, VeloTime.Module.Facilities.Interface.FacilityFeatures.Website, now),
                displaysOn, dernies?.Count, seen?.Count, displays?.OrderBy(display => display.Name).ToList(), [], 2, 1,
                FacilityAttention.Evaluate(timing, attention, displays?.Count, displaysOn, now), []);
        }
    }

    public sealed class FakeAdminFacilityService : IAdminFacilityService
    {
        public Guid? Current { get; private set; }
        public Task<Guid?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);
        public Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default) => Task.FromResult(Current = facilityId);
    }

    private static IAccessAdministrationService HarnessCoachAccess()
    {
        var now = DateTimeOffset.UtcNow;
        VeloTime.Module.Access.Interface.Data.AccessGrantDTO Grant(Guid user, Guid rider, string? name, DateTimeOffset since, DateTimeOffset? ends = null) =>
            new(Guid.NewGuid(), user, AccessRoles.Coach, AccessObjectTypes.Rider, rider, rider, since, ends, null, null, name);
        VeloTime.Module.Access.Interface.Data.AccessInviteDTO Invite(DateTimeOffset? ends) =>
            new(Guid.NewGuid(), AccessRoles.Coach, AccessObjectTypes.Rider, UserId, UserId, now.AddHours(-2), now.AddDays(7).AddHours(-2), ends, null, null, null);
        return PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, _) => method.Name switch
        {
            nameof(IAccessAdministrationService.MyCoachesAsync) => (IReadOnlyList<VeloTime.Module.Access.Interface.Data.AccessGrantDTO>)
                [Grant(Guid.NewGuid(), UserId, "Ingrid Trener", now.AddDays(-40)), Grant(Guid.NewGuid(), UserId, null, now.AddDays(-12), now.AddDays(80))],
            nameof(IAccessAdministrationService.MyCoachInvitesAsync) => (IReadOnlyList<VeloTime.Module.Access.Interface.Data.AccessInviteDTO>)[Invite(now.AddDays(120))],
            nameof(IAccessAdministrationService.MyGrantsAsync) => (IReadOnlyList<VeloTime.Module.Access.Interface.Data.AccessGrantDTO>)
                [Grant(UserId, CoachedRiderId, "Harness Rider", now.AddDays(-20))],
            nameof(IAccessAdministrationService.CreateCoachInviteAsync) => new VeloTime.Module.Access.Interface.Data.AccessInviteCreatedDTO(Invite(null),
                "q9Xh2vR7LmP4tK8wZc3NbF6yJd1SgA5eUo0iTr"),
            nameof(IAccessAdministrationService.RevokeCoachAsync) or nameof(IAccessAdministrationService.RevokeCoachInviteAsync)
                or nameof(IAccessAdministrationService.RevokeGrantAsync) => null,
            nameof(IAccessAdministrationService.CoachRiderAsync) => Grant(Guid.NewGuid(), UserId, "Admin", now),
            nameof(IAccessAdministrationService.AddCoachByEmailAsync) => Grant(Guid.NewGuid(), UserId, "Ola Coach", now),
            nameof(IAccessAdministrationService.SearchUsersAsync) => new VeloTime.WebUI.Mud.Client.ViewModel.TransponderOwnerPage(
            [
                new(Guid.Parse("0000000c-0000-0000-0000-0000000000f1"), "Kari Rask", "Kari", "Nordmann", true),
                new(Guid.Parse("0000000c-0000-0000-0000-0000000000f2"), null, "Karl", "Hansen", true),
            ], null, null),
            nameof(IAccessAdministrationService.GrantAsync) => new AccessGrantView(Grant(Guid.Parse("0000000c-0000-0000-0000-0000000000f1"), UserId, "Kari Nordmann", now) with
                { Role = AccessRoles.FacilityDisplayAdmin, ObjectType = AccessObjectTypes.Facility, ObjectId = FacilityId }, "Kari Rask"),
            // Admin → Access: a few grants and invites and the access history of the selected scope.
            nameof(IAccessAdministrationService.ListGrantsAsync) => (IReadOnlyList<AccessGrantView>)
            [
                new(Grant(Guid.Parse("0000000c-0000-0000-0000-0000000000d1"), UserId, "Ada Admin", now.AddDays(-30)) with
                    { Role = AccessRoles.FacilityAdmin, ObjectType = AccessObjectTypes.Facility, ObjectId = FacilityId }, "Ada Admin"),
                new(Grant(Guid.Parse("0000000c-0000-0000-0000-0000000000d2"), UserId, "Hanne Holder", now.AddDays(-3)) with
                    { Role = AccessRoles.FacilityDisplayAdmin, ObjectType = AccessObjectTypes.Facility, ObjectId = FacilityId }, null),
            ],
            nameof(IAccessAdministrationService.ListInvitesAsync) => (IReadOnlyList<VeloTime.Module.Access.Interface.Data.AccessInviteDTO>)
                [Invite(null) with { Role = AccessRoles.FacilityTimingViewer, ObjectType = AccessObjectTypes.Facility, ObjectId = FacilityId }],
            nameof(IAccessAdministrationService.ListAuditAsync) => HarnessAudit(now, AccessObjectTypes.Facility, FacilityId),
            nameof(IAccessAdministrationService.MyCoachHistoryAsync) => HarnessAudit(now, AccessObjectTypes.Rider, UserId, coach: true),
            // Account → Security: a used token, an unused one with an end date, and a revoked one.
            nameof(IAccessAdministrationService.MyTokensAsync) => (IReadOnlyList<VeloTime.Module.Access.Interface.Data.PersonalTokenDTO>)
            [
                new(Guid.Parse("0000000c-0000-0000-0000-0000000000c1"), "Pacing watch", [VeloTime.Module.Access.Interface.Data.PersonalTokenScopes.LiveRead],
                    now.AddDays(-9), null, now.AddMinutes(-20), null),
                new(Guid.Parse("0000000c-0000-0000-0000-0000000000c2"), "Coach dashboard", [VeloTime.Module.Access.Interface.Data.PersonalTokenScopes.LiveRead],
                    now.AddDays(-1), now.AddDays(89), null, null),
                new(Guid.Parse("0000000c-0000-0000-0000-0000000000c3"), "Old laptop script", [VeloTime.Module.Access.Interface.Data.PersonalTokenScopes.LiveRead],
                    now.AddDays(-60), null, now.AddDays(-31), now.AddDays(-30)),
            ],
            nameof(IAccessAdministrationService.CreateTokenAsync) => new VeloTime.Module.Access.Interface.Data.PersonalTokenCreatedDTO(
                new(Guid.NewGuid(), "Pacing app", [VeloTime.Module.Access.Interface.Data.PersonalTokenScopes.LiveRead], now, null, null, null),
                "vt_pat_0000000c00000000000000000000c4a1_q9Xh2vR7LmP4tK8wZc3NbF6yJd1SgA5eUo0iTr2kLx"),
            nameof(IAccessAdministrationService.RevokeTokenAsync) => null,
            _ => throw new NotSupportedException(method.Name)
        });
    }

    /// <summary>An access history with every kind, a direct and an invited grant, and an unnamed person.</summary>
    private static IReadOnlyList<AccessAuditView> HarnessAudit(DateTimeOffset now, string objectType, Guid objectId, bool coach = false)
    {
        Guid admin = Guid.Parse("0000000c-0000-0000-0000-0000000000e1"), holder = Guid.Parse("0000000c-0000-0000-0000-0000000000e2"),
            unnamed = Guid.Parse("0000000c-0000-0000-0000-0000000000e3"), invite = Guid.Parse("0000000c-0000-0000-0000-0000000000e4");
        AccessAuditView Row(int hours, string kind, string role, Guid actor, string? actorName, Guid? subject, string? subjectName, Guid? inviteId = null) =>
            new(new(now.AddHours(-hours), kind, role, objectType, objectId, actor, subject, subjectName, Guid.NewGuid(), inviteId), actorName, subjectName);
        if (coach)
            return
            [
                Row(2, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.Left, AccessRoles.Coach, holder, "Ingrid Trener", holder, "Ingrid Trener", invite),
                Row(30, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.Granted, AccessRoles.Coach, UserId, null, holder, "Ingrid Trener", invite),
                Row(30, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.InviteAccepted, AccessRoles.Coach, holder, "Ingrid Trener", holder, "Ingrid Trener", invite),
                Row(52, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.InviteCreated, AccessRoles.Coach, UserId, null, null, null, invite),
            ];
        return
        [
            Row(1, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.Revoked, AccessRoles.FacilityTimingViewer, admin, "Ada Admin", unnamed, null),
            Row(5, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.InviteRevoked, AccessRoles.FacilityTimingViewer, admin, "Ada Admin", null, null, Guid.NewGuid()),
            Row(26, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.Left, AccessRoles.FacilityAdmin, holder, "Hanne Holder", holder, "Hanne Holder"),
            Row(72, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.Granted, AccessRoles.FacilityDisplayAdmin, admin, "Ada Admin", holder, "Hanne Holder"),
            Row(96, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.Granted, AccessRoles.FacilityTimingViewer, unnamed, null, unnamed, null, invite),
            Row(96, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.InviteAccepted, AccessRoles.FacilityTimingViewer, unnamed, null, unnamed, null, invite),
            Row(120, VeloTime.Module.Access.Interface.Data.AccessAuditKinds.InviteCreated, AccessRoles.FacilityTimingViewer, admin, "Ada Admin", null, null, invite),
        ];
    }

    /// <summary>
    /// The harness user: a platform admin, or with VELOTIMER_DISPLAY_SETTINGS_BROWSER_ROLE set to a facility role
    /// (for example <c>facility-admin</c>), that role on the harness facility only; <c>coach</c> coaches the
    /// <see cref="SquadRiders"/> (<see cref="CoachedRiderId"/> first) and nothing else.
    /// </summary>
    public static ClaimsPrincipal User()
    {
        var role = AccessRoles.Find(Environment.GetEnvironmentVariable("VELOTIMER_DISPLAY_SETTINGS_BROWSER_ROLE"));
        var snapshot = role is { ObjectType: AccessObjectTypes.Rider }
            ? new AccessSnapshotDTO { UserId = UserId, Permissions = SquadRiders.SelectMany(rider => role.Permissions.Select(permission =>
                new AccessPermissionEntry(permission, AccessObjectTypes.Rider, rider.Id))).ToList() }
            : role is { ObjectType: AccessObjectTypes.Facility }
            ? new AccessSnapshotDTO { UserId = UserId, Permissions = role.Permissions.Select(permission =>
                new AccessPermissionEntry(permission, AccessObjectTypes.Facility, FacilityId)).ToList() }
            : new AccessSnapshotDTO { UserId = UserId, PlatformAdministrator = true };
        return new(new ClaimsIdentity(
        [
            new Claim("sub", UserId.ToString()), new Claim(ClaimTypes.NameIdentifier, UserId.ToString()), new Claim("iss", HarnessIssuer),
            new Claim(ClaimTypes.Name, "Harness Rider"), new Claim("name", "Harness Rider"),
            .. AccessClaims.ToClaims(snapshot)
        ], AuthenticationScheme, ClaimTypes.Name, ClaimTypes.Role));
    }

    public sealed class HarnessAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(User(), Scheme.Name)));
    }

    public sealed class HarnessAuthenticationStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(User()));
    }

    /// <summary>The rider's ranking details, kept in memory for the browser host.</summary>
    public sealed class FakeRankingProfileService : IRankingProfileService
    {
        private Stats.RankingProfileDTO _profile = new(null, null);

        public Task<Stats.RankingProfileDTO> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(_profile);

        public Task<Stats.RankingProfileDTO> SaveAsync(Stats.RankingProfileDTO profile, CancellationToken cancellationToken = default) =>
            Task.FromResult(_profile = profile);

        private Stats.ProfileVisibilityDTO _visibility = new(true);

        public Task<Stats.ProfileVisibilityDTO> GetVisibilityAsync(CancellationToken cancellationToken = default) => Task.FromResult(_visibility);

        public Task<Stats.ProfileVisibilityDTO> SaveVisibilityAsync(Stats.ProfileVisibilityDTO visibility, CancellationToken cancellationToken = default) =>
            Task.FromResult(_visibility = visibility);

        private Stats.ProfileNameDTO _name = new("Rider 00000000-0000-0000-0000-000000000001", IsDefault: true);

        public Task<Stats.ProfileNameDTO> GetNameAsync(CancellationToken cancellationToken = default) => Task.FromResult(_name);

        public Task<Stats.ProfileNameDTO> SaveNameAsync(Stats.ProfileNameDTO name, CancellationToken cancellationToken = default) =>
            Task.FromResult(_name = new Stats.ProfileNameDTO(Stats.ProfileNames.Normalize(name.Name)));
    }

    public sealed class FakeHomeFacilityService : IHomeFacilityService
    {
        public Guid? Current { get; private set; }
        public Task<Guid?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);
        public Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default) => Task.FromResult(Current = facilityId);
    }

    public sealed record SubmittedPreference(DateTimeOffset AtUtc, UpdateDisplayPreferenceRequest Request, string Outcome, DisplayPreferenceDTO? Persisted);
    public sealed record PreferenceRead(DateTimeOffset AtUtc, string Outcome, DisplayPreferenceDTO? Snapshot);
    public sealed record OwnershipSubmission(DateTimeOffset AtUtc, string Operation, Guid? OwnershipId, Guid? TransponderId, Guid? OwnerId,
        DateTimeOffset? OwnedFromUtc, DateTimeOffset? OwnedToUtc);

    public sealed class HarnessStore
    {
        public static readonly IReadOnlyList<TimeZoneOptionDTO> Zones = TimeZoneInfo.GetSystemTimeZones()
            .Select(zone => TimeZoneInfo.TryConvertIanaIdToWindowsId(zone.Id, out _) ? (Id: zone.Id, Zone: zone)
                : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? (Id: iana, Zone: zone) : (Id: null, Zone: zone))
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .GroupBy(item => item.Id!, StringComparer.Ordinal)
            .Select(group => group.OrderBy(item => item.Zone.Id, StringComparer.Ordinal).First())
            .Select(item => new TimeZoneOptionDTO(item.Id!, $"{item.Id} ({item.Zone.DisplayName})"))
            .OrderBy(zone => zone.Id, StringComparer.Ordinal).ToArray();
        public static readonly DisplayPreferenceDTO Default = new("m", "km/h", "browser", null);
        private readonly object _gate = new();
        public DisplayPreferenceDTO Current { get; private set; } = Default;
        public ConcurrentDictionary<string, bool> FailNext { get; } = new();
        private readonly List<SubmittedPreference> _submitted = [];
        private readonly List<PreferenceRead> _reads = [];
        private readonly List<OwnershipSubmission> _ownershipSubmissions = [];
        private int _zoneCatalogueReads;
        public List<TransponderDTO> Transponders { get; } = [];
        public HarnessStore() => Reset();

        public void Reset()
        {
            lock (Transponders)
            lock (_gate)
            {
                Current = Default; _submitted.Clear(); _reads.Clear(); _ownershipSubmissions.Clear(); _zoneCatalogueReads = 0; FailNext.Clear();
                Transponders.Clear();
                var dst = Guid.Parse("000000d1-0000-0000-0000-000000000001");
                var plain = Guid.Parse("000000d2-0000-0000-0000-000000000001");
                // 2026-10-25 Europe/Oslo repeated hour: 00:30Z = 02:30+02:00 and 01:30Z = 02:30+01:00.
                Transponders.Add(new(dst, "MyLaps X2", "DST-1001", "Oslo repeated hour",
                    [new(Guid.Parse("000000e1-0000-0000-0000-000000000001"), dst, UserId,
                        new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero))],
                    new DateTimeOffset(2026, 10, 25, 1, 15, 0, TimeSpan.Zero), CanViewStatus: true));
                Transponders.Add(new(plain, "MyLaps X2", "PLN-2002", "Open ownership",
                    [new(Guid.Parse("000000e2-0000-0000-0000-000000000001"), plain, OtherOwnerId,
                        new DateTimeOffset(2026, 3, 29, 0, 30, 0, TimeSpan.Zero), null)],
                    new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero)));
            }
        }
        public bool ConsumeFailure(string operation) => FailNext.TryRemove(operation, out var fail) && fail;
        public DisplayPreferenceDTO Read()
        {
            lock (_gate)
            {
                if (ConsumeFailure("get")) { _reads.Add(new(DateTimeOffset.UtcNow, "injected-503", null)); throw new HttpRequestException("Injected", null, System.Net.HttpStatusCode.ServiceUnavailable); }
                _reads.Add(new(DateTimeOffset.UtcNow, "ok", Current));
                return Current;
            }
        }
        public DisplayPreferenceDTO SaveTheme(string themeMode)
        {
            lock (_gate)
            {
                Current = Current with { ThemeMode = themeMode };
                return Current;
            }
        }
        public DisplayPreferenceDTO Save(UpdateDisplayPreferenceRequest request)
        {
            lock (_gate)
            {
                if (ConsumeFailure("save")) { _submitted.Add(new(DateTimeOffset.UtcNow, request, "injected-503", null)); throw new HttpRequestException("Injected", null, System.Net.HttpStatusCode.ServiceUnavailable); }
                var valid = request.DistanceUnit is "m" or "ft" && request.SpeedUnit is "km/h" or "mph" or "m/s" &&
                    (request.TimeMode is "browser" or "utc" ? request.TimeZoneId is null
                        : request.TimeMode == "timeZone" && Zones.Any(zone => zone.Id == request.TimeZoneId));
                if (!valid) { _submitted.Add(new(DateTimeOffset.UtcNow, request, "rejected-400", null)); throw new HttpRequestException("Invalid", null, System.Net.HttpStatusCode.BadRequest); }
                Current = new(request.DistanceUnit, request.SpeedUnit, request.TimeMode, request.TimeZoneId, request.DateTimeCulture, Current.ThemeMode, request.HourCycle, request.DateFormat);
                _submitted.Add(new(DateTimeOffset.UtcNow, request, "persisted", Current));
                return Current;
            }
        }
        public IReadOnlyList<TimeZoneOptionDTO> ReadZones()
        {
            if (ConsumeFailure("zones")) throw new HttpRequestException("Injected", null, System.Net.HttpStatusCode.ServiceUnavailable);
            Interlocked.Increment(ref _zoneCatalogueReads);
            return Zones;
        }
        private TransponderDTO[] SnapshotTransponders() { lock (Transponders) return Transponders.ToArray(); }
        public void RecordOwnership(OwnershipSubmission submission) { lock (_gate) _ownershipSubmissions.Add(submission); }
        public object Evidence()
        {
            // Mutation records evidence while holding Transponders: always take that lock first.
            lock (Transponders)
            lock (_gate)
            {
                return new
                {
                    user = UserId, persisted = Current, submitted = _submitted.ToArray(), reads = _reads.ToArray(),
                    zoneCatalogueReads = _zoneCatalogueReads, zoneCatalogueCount = Zones.Count,
                    ownershipSubmissions = _ownershipSubmissions.ToArray(),
                    transponders = SnapshotTransponders(), pendingInjectedFailures = FailNext.Keys.ToArray()
                };
            }
        }
    }

    public sealed class FakeDisplayPreferenceService(HarnessStore store) : IDisplayPreferenceService
    {
        public Task<DisplayPreferenceDTO> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(store.Read());
        public Task<DisplayPreferenceDTO> SaveAsync(UpdateDisplayPreferenceRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(store.Save(request));
        public Task<DisplayPreferenceDTO> SaveThemeModeAsync(string themeMode, CancellationToken cancellationToken = default) =>
            Task.FromResult(store.SaveTheme(themeMode));
        public Task<IReadOnlyList<TimeZoneOptionDTO>> GetTimeZonesAsync(CancellationToken cancellationToken = default) => Task.FromResult(store.ReadZones());
    }

    public sealed class FakeProfileService : IProfileService
    {
        public Task<string> GetUsernameAsync(CancellationToken ct = default) => Task.FromResult("harness.rider");
        public Task<IEnumerable<LinkedAccountView>> GetLinkedAccountsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IEnumerable<LinkedAccountView>>([new() { DisplayName = "Harness Strava", ProviderName = "strava", IsConnected = true, IsSocial = true }]);
        public Task<string> GetLinkAccountAsync(string RedirectUri, string Provider, CancellationToken cancellation = default) => Task.FromResult("/me/account");
        public Task DeleteLinkedAccountAsync(string Provider, CancellationToken cancellationToken = default) => Task.CompletedTask;
        private bool _assistant = true;
        public Task<AssistantConnectionView> GetAssistantConnectionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AssistantConnectionView
            {
                ServerUrl = "https://mcp.example.invalid/", Connected = _assistant, OfflineAccess = _assistant,
                ConnectedSince = _assistant ? new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero) : null,
            });
        public Task DisconnectAssistantsAsync(CancellationToken cancellationToken = default) { _assistant = false; return Task.CompletedTask; }
    }

    internal static readonly Guid FacilityId = Guid.Parse("000000f1-0000-0000-0000-000000000001");
    /// <summary>VELOTIMER_HARNESS_LIVE=off: Harness Arena has live timing switched off.</summary>
    private static bool LiveTimingOff => Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_LIVE") == "off";
    private static readonly Guid HarnessDerny = Guid.Parse("0000de71-0000-0000-0000-000000000001");

    /// <summary>In-memory periods left off leaderboards for the harness.</summary>
    public sealed class FakeLeaderboardExclusionService : ILeaderboardExclusionService
    {
        private readonly List<Stats.LeaderboardExclusionDTO> _periods;

        public FakeLeaderboardExclusionService(Guid facilityId, DateTimeOffset now)
        {
            // Whole hours of a day, so the list reads like periods an admin typed.
            var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            Stats.LeaderboardExclusionDTO Period(Stats.LeaderboardExclusionKind kind, string reason, double startHours, double hours) =>
                new(Guid.NewGuid(), facilityId, kind, reason, day.AddHours(startHours), day.AddHours(startHours + hours), now, now);
            _periods =
            [
                Period(Stats.LeaderboardExclusionKind.Race, "Winter Cup, round 3", 13 * 24 + 9, 7),
                Period(Stats.LeaderboardExclusionKind.Derny, "Derny night, transponder not read", -5 * 24 + 17, 2),
                Period(Stats.LeaderboardExclusionKind.Race, "Winter Cup, round 2", -15 * 24 + 9, 7),
                Period(Stats.LeaderboardExclusionKind.Other, "Loop replaced, times off by a few metres", -40 * 24 + 6, 52),
            ];
        }

        public Task<IReadOnlyList<Stats.LeaderboardExclusionDTO>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default)
        {
            lock (_periods) return Task.FromResult<IReadOnlyList<Stats.LeaderboardExclusionDTO>>(_periods.OrderByDescending(p => p.StartsAtUtc).ToList());
        }

        public Task<Stats.LeaderboardExclusionDTO> AddAsync(Guid facilityId, Stats.SaveLeaderboardExclusionDTO exclusion, CancellationToken cancellationToken = default) =>
            Put(facilityId, Guid.NewGuid(), exclusion);

        public Task<Stats.LeaderboardExclusionDTO> ReplaceAsync(Guid facilityId, Guid exclusionId, Stats.SaveLeaderboardExclusionDTO exclusion, CancellationToken cancellationToken = default) =>
            Put(facilityId, exclusionId, exclusion);

        public Task RemoveAsync(Guid facilityId, Guid exclusionId, CancellationToken cancellationToken = default)
        {
            lock (_periods) _periods.RemoveAll(p => p.Id == exclusionId);
            return Task.CompletedTask;
        }

        private Task<Stats.LeaderboardExclusionDTO> Put(Guid facilityId, Guid id, Stats.SaveLeaderboardExclusionDTO exclusion)
        {
            var now = DateTimeOffset.UtcNow;
            var saved = new Stats.LeaderboardExclusionDTO(id, facilityId, exclusion.Kind, exclusion.Reason, exclusion.StartsAtUtc, exclusion.EndsAtUtc, now, now);
            lock (_periods) { _periods.RemoveAll(p => p.Id == id); _periods.Add(saved); }
            return Task.FromResult(saved);
        }
    }

    /// <summary>In-memory derny transponders per facility for the harness.</summary>
    public sealed class FakeDernyTransponderService(IEnumerable<Guid> initial) : IDernyTransponderService
    {
        private readonly List<Guid> _dernies = [.. initial];

        public Task<IReadOnlyList<Guid>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default) => Snapshot();

        public Task<IReadOnlyList<Guid>> AddAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default)
        {
            lock (_dernies) if (!_dernies.Contains(transponderId)) _dernies.Add(transponderId);
            return Snapshot();
        }

        public Task<IReadOnlyList<Guid>> RemoveAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default)
        {
            lock (_dernies) _dernies.Remove(transponderId);
            return Snapshot();
        }

        private Task<IReadOnlyList<Guid>> Snapshot()
        {
            lock (_dernies) return Task.FromResult<IReadOnlyList<Guid>>(_dernies.ToList());
        }
    }
    private static readonly Guid ItemId = Guid.Parse("000000a1-0000-0000-0000-000000000001");
    private static readonly Guid ConfigId = Guid.Parse("000000c1-0000-0000-0000-000000000001");
    private static readonly Guid PursuitConfigId = Guid.Parse("000000c2-0000-0000-0000-000000000001");

    /// <summary>Status for the harness's own transponder, with a few warnings for the timeline.</summary>
    public sealed class FakeTransponderStatusService : ITransponderStatusService
    {
        public Task<TransponderStatusView> GetAsync(Guid id, int ownershipPage = 0, int warningPage = 0, int pageSize = 10,
            CancellationToken cancellationToken = default)
        {
            var end = DateTimeOffset.UtcNow;
            TransponderSighting Sighting(int hours, bool battery, bool strength, bool hits) =>
                new(Guid.NewGuid(), end.AddHours(-hours), FacilityId, Guid.NewGuid(), "Track loop", Guid.NewGuid(), "Finish", battery, strength, hits);
            var warnings = new[] { Sighting(3, true, false, false), Sighting(27, true, true, false), Sighting(75, false, false, true) };
            var status = new TransponderStatus(id, "Oslo repeated hour", "DST-1001", "DST-1001", "MyLaps X2", false,
                Sighting(1, false, false, false), end.AddDays(-7), end, true, true, true,
                [new(Guid.NewGuid(), id, UserId, end.AddDays(-120), null)], 1, warnings.Take(pageSize).ToArray(), warnings.Length);
            return Task.FromResult(new TransponderStatusView(status, new Dictionary<Guid, string> { [FacilityId] = "Harness Arena" }, null));
        }
    }

    /// <summary>One sample session at /sessions/{SampleSessionId}: two sets with a long break, four items, invalid results
    /// (one of them a double read).</summary>
    /// <summary>No export connections, so the session page's export menu has nothing to send to; with
    /// VELOTIMER_HARNESS_STRAVA=1 a Strava connection with automatic sending on.</summary>
    public sealed class FakeExportService : IExportService
    {
        public Task<IReadOnlyList<VeloTime.Module.Export.Interface.ExportConnectionDTO>> GetConnectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VeloTime.Module.Export.Interface.ExportConnectionDTO>>(
                Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_STRAVA") == "1"
                    ? [new("strava", VeloTime.Module.Export.Interface.ExportConnectionStatus.Connected, DateTimeOffset.UnixEpoch, "42", true, true)]
                    : []);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, IReadOnlyList<Guid>> LapPoints = new();
        public Task<IReadOnlyList<VeloTime.Module.Export.Interface.ExportLapPointsDTO>> GetLapPointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VeloTime.Module.Export.Interface.ExportLapPointsDTO>>(
                LapPoints.Select(choice => new VeloTime.Module.Export.Interface.ExportLapPointsDTO(choice.Key, choice.Value)).ToList());
        public Task<VeloTime.Module.Export.Interface.ExportLapPointsDTO> SaveLapPointsAsync(Guid facilityId, IReadOnlyList<Guid> coursePointIds,
            CancellationToken cancellationToken = default)
        {
            if (coursePointIds.Count == 0) LapPoints.TryRemove(facilityId, out _);
            else LapPoints[facilityId] = coursePointIds;
            return Task.FromResult(new VeloTime.Module.Export.Interface.ExportLapPointsDTO(facilityId, coursePointIds));
        }
        public Task<string> StartConnectAsync(string provider, string returnPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DisconnectAsync(string provider, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VeloTime.Module.Export.Interface.ExportConnectionDTO> SetAutoExportAsync(string provider, VeloTime.Module.Export.Interface.UpdateAutoExportRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VeloTime.Module.Export.Interface.ExportJobDTO> SendSessionAsync(Guid sessionId, SendSessionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<VeloTime.Module.Export.Interface.ExportJobDTO>> GetSessionExportsAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VeloTime.Module.Export.Interface.ExportJobDTO>>([]);
    }

    /// <summary>A Garmin recording of the sample session (api/device-recording-contract.md): 1 Hz samples a little after whole
    /// seconds, speed pinned to the session's laps, heart rate and power that rise with the speed and fall in the pause,
    /// and the distance over the measuring line per set. Deleting it shows the empty state; uploading any file brings it back.</summary>
    public sealed class HarnessDeviceRecordingService(IRiderSessionService sessions) : IDeviceRecordingService
    {
        private static readonly Guid RecordingId = Guid.Parse("de71ce00-0000-4000-8000-0000000000f1");
        private volatile bool _present = Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_DEVICE") != "0";

        public async Task<Stats.SessionDeviceDataDTO> GetAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default)
        {
            if (!_present || sessionId != FakeRiderSessionService.SampleSessionId) return new([], [], []);
            var laps = (await sessions.GetSamplesAsync(riderId, sessionId, cancellationToken)).Samples.Where(s => s.Speed < 30).ToList();
            var sets = (await sessions.GetSetsAsync(riderId, sessionId, cancellationToken)).Sets;
            var (start, end) = (laps[0].TimeStart, laps[^1].TimeEnd);
            var samples = new List<Stats.DeviceSampleDTO>();
            var heartRate = 105.0;
            var distance = 0.0;
            for (var time = start.AddSeconds(0.37); time <= end; time = time.AddSeconds(1))
            {
                var lap = laps.FirstOrDefault(l => l.TimeStart <= time && l.TimeEnd > time);
                var second = (time - start).TotalSeconds;
                double? speed = lap is null ? null : lap.Speed * (1 + 0.03 * Math.Sin(second / 4.0));
                if (speed is { } v) distance += v;
                heartRate += ((speed is { } s ? 128 + (s - 10) * 11 : 102) - heartRate) / 25;
                samples.Add(new(time, speed is null ? null : distance, speed, (int)Math.Round(heartRate + Math.Sin(second / 9.0) * 2),
                    speed is { } w ? (int)Math.Round(180 + (w - 10) * 75 + Math.Sin(second / 3.0) * 25) : 0,
                    speed is null ? null : (int)Math.Round(96 + (speed.Value - 11) * 6)));
            }
            return new(
                [new(RecordingId, Stats.DeviceRecordingSources.Upload, "Garmin Edge 1050", start.AddMinutes(-4), end.AddMinutes(3), DateTimeOffset.UtcNow.AddHours(-1), true)],
                samples,
                sets.Select((set, index) => new Stats.DeviceSetDTO(set.Start, set.End, index == 0 ? 0.013 : 0.009, index == 0 ? 7.39 : 8.31)).ToList(),
                PowerBests(start.AddMinutes(8), 0));
        }

        /// <summary>A falling power curve; earlier sessions a little lower.</summary>
        private static List<Stats.DevicePowerBestDTO> PowerBests(DateTimeOffset start, int sessionsAgo) =>
            new (int Seconds, double Watts)[] { (1, 1104), (5, 993), (15, 705), (30, 558), (60, 431), (300, 312), (1200, 254) }
                .Select(b => new Stats.DevicePowerBestDTO(TimeSpan.FromSeconds(b.Seconds), b.Watts * (1 - 0.012 * sessionsAgo - 0.03 * (sessionsAgo % 3)), start)).ToList();

        public async Task<Stats.RiderPowerBestsDTO> GetPowerBestsAsync(Guid? riderId, CancellationToken cancellationToken = default)
        {
            if (!_present) return new([], [], false);
            var start = (await sessions.GetSamplesAsync(riderId, FakeRiderSessionService.SampleSessionId, cancellationToken)).Samples[0].TimeStart;
            var rides = Enumerable.Range(0, 12).Select(i => new Stats.RiderSessionPowerDTO(FakeRiderSessionService.SampleSessionId, FacilityId,
                start.AddDays(-5 * i), PowerBests(start.AddDays(-5 * i).AddMinutes(8), i))).ToList();
            return new(rides[0].Bests.Select(b => new Stats.RiderPowerBestDTO(b.Duration, b.Power, b.Start, rides[0].SessionId, FacilityId)).ToList(), rides, false);
        }

        private double? _kilograms;

        /// <summary>Two steady stretches alone and one behind somebody; the drag area shows once a weight is saved.</summary>
        public async Task<Stats.SessionSteadyEffortsDTO> GetSteadyEffortsAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default)
        {
            if (!_present || sessionId != FakeRiderSessionService.SampleSessionId) return new([], null, null, null, 0.0025, 0.98);
            var start = (await sessions.GetSamplesAsync(riderId, sessionId, cancellationToken)).Samples[0].TimeStart;
            Stats.SteadyEffortDTO Effort(int minute, int laps, double speed, double power, bool drafting, double area, double spread, int others) =>
                new(start.AddMinutes(minute), start.AddMinutes(minute).AddSeconds(laps * 250 / speed), laps, laps * 250, speed, power, drafting, others, 1.193,
                    true, _kilograms is null ? null : area, _kilograms is null ? null : area - spread, _kilograms is null ? null : area + spread);
            return new([Effort(2, 8, 12.4, 268, false, 0.221, 0.007, 3), Effort(7, 11, 12.6, 171, true, 0.128, 0.006, 5), Effort(14, 7, 12.9, 291, false, 0.216, 0.009, 2)],
                null, _kilograms is null ? Stats.DragAreaMissingReasons.TotalMass : null, riderId is null ? _kilograms : null, 0.0025, 0.98);
        }

        public Task SaveTotalMassAsync(Guid sessionId, double? kilograms, CancellationToken cancellationToken = default)
        {
            _kilograms = kilograms;
            return Task.CompletedTask;
        }

        public async Task<DeviceRecordingUpload> UploadAsync(Guid sessionId, Stream content, string fileName, string? contentType,
            CancellationToken cancellationToken = default)
        {
            await content.CopyToAsync(Stream.Null, cancellationToken);
            if (fileName.Contains("other", StringComparison.OrdinalIgnoreCase))
                throw new DeviceRecordingFailure(System.Net.HttpStatusCode.UnprocessableEntity, Stats.DeviceRecordingProblems.NoOverlap, "No overlap.");
            var already = _present;
            _present = true;
            var data = await GetAsync(null, sessionId, cancellationToken);
            return new(data.Recordings.Count > 0 ? data.Recordings[0]
                : new(RecordingId, Stats.DeviceRecordingSources.Upload, "Garmin Edge 1050", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true), already);
        }

        public Task<bool> DeleteAsync(Guid recordingId, CancellationToken cancellationToken = default)
        {
            var was = _present && recordingId == RecordingId;
            if (was) _present = false;
            return Task.FromResult(was);
        }
    }

    /// <summary>Invented hall conditions for every session, and results spread over a season of air densities, so the
    /// session section and the rider's Results and conditions page have something to show.</summary>
    public sealed class HarnessRiderConditionsService : VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService
    {
        public Task<Stats.RiderSessionConditionsDTO?> GetSessionAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stats.RiderSessionConditionsDTO?>(new(sessionId, FacilityId, "Indoor", 3, 1.172, 1.169, 1.175, true, 1.184,
                99790, 295.15, 0.45, "Typical", 275.25, 0.765));

        public Task<Stats.RiderConditionsAnalysisDTO> GetAnalysisAsync(Guid? riderId, Guid statisticsItemId, DateTimeOffset? from,
            DateTimeOffset? to, VeloTime.WebUI.Mud.Client.Conditions.RiderConditionsReference? chosen = null,
            CancellationToken cancellationToken = default)
        {
            const double metres = 200, own = 1.180;
            static Stats.RiderConditionsReferenceFacilityDTO At(Guid facility, double density, DateTimeOffset? time) =>
                new(facility, time is null ? "Average" : "Current", density, facility == FacilityId, 99_000 + (density - 1.17) * 85_000, 295.15, 0.45, time);
            var now = DateTimeOffset.UtcNow;
            // The harness's own hall averages 1.180 and reads 1.172 now; any other track averages 1.105 and reads 1.098 now.
            var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
            var (reference, described) = chosen switch
            {
                { IsCustom: true } custom => (VeloTime.WebUI.Mud.Client.Conditions.ConditionsReferenceDensity.Of(custom)!.Value,
                    new Stats.RiderConditionsReferenceDTO("Custom", null, null, VeloTime.WebUI.Mud.Client.Conditions.ConditionsReferenceDensity.Of(custom),
                        null, false, custom.Elevation, custom.Pressure ?? (custom.Elevation is { } e && custom.SeaLevelPressure is null
                            ? VeloTime.Module.Conditions.Interface.AirDensity.StandardPressure(e) : custom.SeaLevelPressure is { } sl
                            ? VeloTime.Module.Conditions.Interface.AirDensity.StationPressure(sl, custom.Elevation ?? 0, custom.Temperature ?? 288.15) : null),
                        custom.Temperature ?? (custom.Elevation is { } t && custom.AirDensity is null
                            ? VeloTime.Module.Conditions.Interface.AirDensity.StandardTemperature(t) : null),
                        custom.AirDensity is null ? custom.RelativeHumidity ?? 0 : null)),
                { FacilityId: { } other } when other != FacilityId => chosen.Current
                    ? (1.098, new Stats.RiderConditionsReferenceDTO("Facility", "Current", other, 1.098, hour.AddHours(-1), false,
                        Facilities: [At(other, 1.098, hour.AddHours(-1))]))
                    : (1.105, new Stats.RiderConditionsReferenceDTO("Facility", "Average", other, 1.105, null, false,
                        Facilities: [At(other, 1.105, null)])),
                { Current: true } => (1.172, new Stats.RiderConditionsReferenceDTO(chosen.FacilityId is null ? "Own" : "Facility", "Current",
                    chosen.FacilityId, 1.172, hour.AddHours(-1), false, Facilities: [At(FacilityId, 1.172, hour.AddHours(-1))])),
                _ => (own, new Stats.RiderConditionsReferenceDTO(chosen?.FacilityId is null ? "Own" : "Facility", "Average", chosen?.FacilityId, own,
                    null, false, Facilities: [At(FacilityId, own, null)])),
            };
            var points = Enumerable.Range(0, 48).Select(i =>
            {
                var density = 1.150 + (i * 37 % 48) / 48.0 * 0.055;
                var seconds = 11.45 * Math.Pow(density / own, 1.0 / 3) * (1 + (i * 13 % 9) * 0.0035);
                var adjusted = seconds * Math.Pow(reference / density, 1.0 / 3);
                return new Stats.RiderConditionsPointDTO(Guid.NewGuid(), Guid.NewGuid(), FacilityId, now.AddDays(-i * 6.5),
                    TimeSpan.FromSeconds(Math.Round(seconds, 3)), metres / seconds, density, true, 99000 + density * 700, 295.15,
                    reference, TimeSpan.FromSeconds(Math.Round(adjusted, 3)));
            }).Where(p => from is null || p.TimeEnd >= from).ToList();
            var bands = points.GroupBy(p => Math.Floor(p.AirDensity / 0.01 + 1e-9) * 0.01).OrderByDescending(g => g.Key)
                .Select(g => new Stats.RiderConditionsBandDTO(g.Key, g.Key + 0.01, g.Count(), g.Min(p => p.Duration),
                    g.MinBy(p => p.Duration)!.SessionId)).ToList();
            return Task.FromResult(new Stats.RiderConditionsAnalysisDTO(statisticsItemId, points.Count + 3, 3, points, bands, 0.01, described));
        }
    }

    public sealed class FakeRiderSessionService : IRiderSessionService
    {
        public static readonly Guid SampleSessionId = Guid.Parse("5e550000-0000-0000-0000-000000000001");
        private static readonly (Guid Id, string Name, double Metres, double Lap)[] Items =
        [
            (Guid.Parse("5e550000-0000-0000-0000-0000000000a1"), "Lap 250 m", 250, 1),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000a2"), "Flying 200 m", 200, 0.8),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000a3"), "Flying 500 m", 500, 2),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000a4"), "Standing start kilometre", 1000, 4),
        ];
        private readonly DateTimeOffset _start = new(DateTimeOffset.UtcNow.Date.AddHours(-6), TimeSpan.Zero);
        private readonly List<Guid> _selected = [];

        // The harness layout's finish line (StatisticsDefinitionSamples), so passings show point names.
        private static readonly Guid HarnessLayout = Guid.Parse("0000000d-0000-0000-0000-000000000001");
        private static readonly Guid HarnessFinish = Guid.Parse("0000000a-0000-0000-0000-000000000001");

        private IReadOnlyList<Stats.RiderSessionSampleDTO> Samples()
        {
            var samples = new List<Stats.RiderSessionSampleDTO>();
            var time = _start;
            for (var set = 0; set < 2; set++)
            {
                for (var lap = 0; lap < 24; lap++)
                {
                    var speed = 11.5 + set * 0.6 + Math.Sin(lap / 3.0) * 1.4;
                    var duration = TimeSpan.FromSeconds(250 / speed);
                    samples.Add(new(time, time + duration, duration, 250, speed, 250, HarnessLayout, HarnessFinish, HarnessFinish));
                    time += duration;
                    if (set == 0 && lap == 9) // sample 10, which the lap results cover
                    {
                        // A double read: a lap far too fast to be real, an invalid result the speed chart leaves out.
                        var glitch = TimeSpan.FromSeconds(4);
                        samples.Add(new(time, time + glitch, glitch, 250, 250 / glitch.TotalSeconds, 250, HarnessLayout, HarnessFinish, HarnessFinish));
                        time += glitch;
                    }
                }
                time += TimeSpan.FromMinutes(7);
            }
            return samples;
        }

        /// <summary>The lap the session's scratch race starts on.</summary>
        private const int RaceFrom = 45;

        private IReadOnlyList<Stats.RiderSessionEntryDTO> Entries()
        {
            var samples = Samples();
            var entries = new List<Stats.RiderSessionEntryDTO>();
            foreach (var item in Items)
            {
                var step = Math.Max(1, (int)Math.Ceiling(item.Lap));
                for (var i = 0; i + step <= samples.Count; i += step + 1)
                {
                    var end = samples[i + step - 1].TimeEnd;
                    // Whole laps start at a passing, so their passings show; shorter efforts start between passings.
                    var duration = item.Metres >= 250 ? end - samples[i].TimeStart : TimeSpan.FromSeconds(item.Metres / samples[i].Speed);
                    var glitch = samples[i].Speed > 30;
                    var valid = i != 3 && !glitch;
                    // A derny paced the start of the second set.
                    var paced = i >= 25 && i < 33;
                    // A scratch race ended the session.
                    var race = i >= RaceFrom;
                    // Stable ids, so a result's parts can be found again.
                    var entryId = new Guid(item.Id.ToString("N")[..24] + i.ToString("x8"));
                    entries.Add(new(entryId, item.Id, end - duration, end, duration, samples[i].Speed, item.Metres, valid,
                        valid ? null : glitch ? Stats.StatisticsEntryInvalidReason.BelowMinimumDuration
                            : Stats.StatisticsEntryInvalidReason.RequiredCoursePointsNotSatisfied, paced,
                        race ? Stats.LeaderboardExclusionKind.Race : null)
                    {
                        Intermediates = item.Metres == 1000 ? [] : HarnessIntermediates(item.Metres, duration),
                        Breakdown = item.Metres == 200 ? HarnessBreakdown(duration, i) : null,
                        PartCount = item.Metres == 1000 ? 4 : null // the kilometre is a Multi of 4 laps
                    });
                }
            }
            return entries;
        }

        /// <summary>Intermediate times as configured at the harness track: 100 m of a 200 m, every lap of a kilometre.
        /// A standing start is slower over the first part.</summary>
        internal static IReadOnlyList<Stats.StatisticsIntermediateTimeDTO> HarnessIntermediates(double metres, TimeSpan duration) =>
            (metres switch { 200 => [100], 1000 => [250, 500, 750], _ => Array.Empty<double>() })
            .Select(at => new Stats.StatisticsIntermediateTimeDTO(Guid.Empty, at,
                TimeSpan.FromSeconds(Math.Round(duration.TotalSeconds * (at / metres) * (metres == 1000 ? 1 + (750 - at) / 3000 : 1.03), 3))))
            .ToList();

        /// <summary>A sprint breakdown at Sola's loops for a 200 m: the first 100 m in 48.5% of the time, a drop-off that
        /// grows through the session, and a missed entry passing on every fifth effort.</summary>
        internal static Stats.StatisticsSprintBreakdownDTO HarnessBreakdown(TimeSpan duration, int index)
        {
            Guid Point(int n) => new($"5e550000-0000-0000-0000-0000000000c{n}");
            Stats.StatisticsSprintSegmentDTO Part(int from, int to, double metres, double seconds) =>
                new(Point(from), Point(to), metres, TimeSpan.FromSeconds(Math.Round(seconds, 3)), metres / Math.Round(seconds, 3));
            var total = duration.TotalSeconds;
            var share = 0.485 + Math.Min(index, 40) * 0.0004;
            var first = total * share;
            var final = total - first;
            var segments = new[] { Part(1, 2, 60, first * 0.61), Part(2, 3, 40, first * 0.39), Part(3, 4, 85, final * 0.84), Part(4, 0, 15, final * 0.16) };
            var missed = index % 5 == 4;
            var firstPart = Part(1, 3, 100, first);
            var finalPart = Part(3, 0, 100, final);
            return new(missed ? null : Part(0, 0, 250, total * 1.55), missed ? null : Part(0, 1, 50, total * 0.26), segments,
                firstPart, finalPart, 1 - finalPart.Speed / firstPart.Speed, finalPart.Duration - firstPart.Duration);
        }

        private Stats.RiderSessionSummaryDTO Summary()
        {
            var samples = Samples();
            var moving = TimeSpan.FromTicks(samples.Sum(s => s.Duration.Ticks));
            var distance = samples.Sum(s => s.DistanceMetres);
            return new(SampleSessionId, FacilityId, samples[0].TimeStart, samples[^1].TimeEnd, samples[^1].TimeEnd - samples[0].TimeStart, moving,
                distance, distance / moving.TotalSeconds, samples.Max(s => s.Speed), 40, Items.Select(i => new Stats.RiderSessionItemDTO(i.Id, i.Name)).ToList());
        }

        public Task<Stats.RiderSessionsPageDTO> ListAsync(Guid? riderId, Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
            CancellationToken cancellationToken = default)
        {
            var summary = Summary();
            var inRange = (from is null || summary.TimeEnd >= from) && (to is null || summary.TimeStart < to);
            return Task.FromResult(new Stats.RiderSessionsPageDTO(inRange ? [summary] : [], null));
        }

        public Task<Stats.RiderSessionDetailDTO?> GetAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default)
        {
            if (id != SampleSessionId) return Task.FromResult<Stats.RiderSessionDetailDTO?>(null);
            var entries = Entries();
            var bests = Items.Select((item, index) =>
            {
                var mine = entries.Where(e => e.StatisticsItemId == item.Id).ToList();
                var best = mine.Where(e => e.IsValid).OrderBy(e => e.Duration).First();
                return new Stats.RiderSessionItemBestDTO(item.Id, item.Name, item.Metres, best.Id, best.Duration, best.Speed, best.TimeEnd,
                    mine.Count(e => e.IsValid), mine.Count, index == 1, Guid.NewGuid(), _start.AddDays(-7),
                    best.Duration + TimeSpan.FromSeconds(index % 2 == 0 ? 0.412 : -0.137), best.DernyPaced,
                    BestLeaderboardExclusion: best.LeaderboardExclusion);
            }).ToList();
            return Task.FromResult<Stats.RiderSessionDetailDTO?>(new(Summary(), bests)
            {
                LeaderboardExclusions = [new(Stats.LeaderboardExclusionKind.Race, "Winter Cup, scratch race", Samples()[RaceFrom].TimeStart, Samples()[^1].TimeEnd.AddMinutes(20))]
            });
        }

        public Task<IReadOnlyList<Stats.RiderSessionEntryDTO>> GetEntriesAsync(Guid? riderId, Guid id, Guid? statisticsItemId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Entries());

        public Task<Stats.RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Stats.RiderSessionSamplesDTO(Samples(), false));

        public Task<Stats.RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Task.FromResult(TestSessionSets.Inside(Samples(), from, to));

        /// <summary>A kilometre's laps: one per lap sample inside it, with the time at the half-lap line.</summary>
        public Task<IReadOnlyList<Stats.RiderSessionEntryDTO>> GetPartsAsync(Guid? riderId, Guid id, Guid entryId, CancellationToken cancellationToken = default)
        {
            var entry = Entries().First(e => e.Id == entryId);
            return Task.FromResult<IReadOnlyList<Stats.RiderSessionEntryDTO>>(Samples()
                .Where(s => s.TimeStart >= entry.TimeStart && s.TimeEnd <= entry.TimeEnd)
                .Select(s => new Stats.RiderSessionEntryDTO(Guid.NewGuid(), Items[0].Id, s.TimeStart, s.TimeEnd, s.Duration, s.Speed, 250, s.Speed < 30,
                    s.Speed < 30 ? null : Stats.StatisticsEntryInvalidReason.BelowMinimumDuration)
                {
                    Intermediates = [new(Guid.Empty, 125, TimeSpan.FromSeconds(Math.Round(s.Duration.TotalSeconds * 0.52, 3)))]
                })
                .ToList());
        }

        public Task<Stats.RiderSessionSetsDTO> GetSetsAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(TestSessionSets.From(Samples(), [new(500, TimeSpan.FromSeconds(29.8), 500 / 29.8), new(1000, TimeSpan.FromSeconds(61.4), 1000 / 61.4)], sample => sample.Speed > 30)); // the double read is an invalid effort

        public Task<Stats.RiderItemTrendDTO> GetTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default)
        {
            if (Items.FirstOrDefault(i => i.Id == statisticsItemId) is not { Metres: 200 }) return Task.FromResult(new Stats.RiderItemTrendDTO(statisticsItemId, []));
            return Task.FromResult(new Stats.RiderItemTrendDTO(statisticsItemId, Enumerable.Range(0, 8).Select(i =>
            {
                var seconds = 12.2 - i * 0.08 + Math.Sin(i) * 0.12;
                return new Stats.RiderSessionBestPointDTO(Guid.NewGuid(), _start.AddDays(-3.5 * (7 - i)), TimeSpan.FromSeconds(seconds), 200 / seconds);
            }).Where(p => InRange(p.TimeStart, from, to)).ToList()));
        }

        /// <summary>A 200 m drop-off trend that falls as the season goes on, so the chart has something to show.</summary>
        public Task<Stats.RiderDropOffTrendDTO> GetDropOffTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, double? maxSeconds, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default)
        {
            if (Items.FirstOrDefault(i => i.Id == statisticsItemId) is not { Metres: 200 }) return Task.FromResult(new Stats.RiderDropOffTrendDTO(statisticsItemId, []));
            return Task.FromResult(new Stats.RiderDropOffTrendDTO(statisticsItemId, Enumerable.Range(0, 8).Select(i =>
                new Stats.RiderSessionDropOffPointDTO(Guid.NewGuid(), _start.AddDays(-3.5 * (7 - i)), 4 + i % 3,
                    0.062 - i * 0.004 + Math.Sin(i) * 0.006, 0.045 - i * 0.003 + Math.Cos(i) * 0.008,
                    TimeSpan.FromSeconds(12.0 - i * 0.08), 16.2 + i * 0.05)).Where(p => InRange(p.TimeStart, from, to)).ToList()));
        }

        private static bool InRange(DateTimeOffset start, DateTimeOffset? from, DateTimeOffset? to) =>
            (from is null || start >= from) && (to is null || start < to);

        public Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>(_selected.ToList());

        public Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default)
        {
            _selected.Clear();
            _selected.AddRange(statisticsItemIds);
            return Task.FromResult<IReadOnlyList<Guid>>(_selected.ToList());
        }

        /// <summary>Personal bests over a season of sessions: each item's top results, a few weeks apart, best first.</summary>
        private static readonly (Guid Id, string Name, double Metres, double Seconds, bool BySpeed, long Count)[] Bests =
        [
            (Guid.Parse("5e550000-0000-0000-0000-0000000000b0"), "Lap", 0, 17.982, true, 4812),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000b1"), "200m", 200, 11.412, false, 318),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000b2"), "500m", 500, 31.207, false, 1260),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000b3"), "1000m", 1000, 64.25, false, 1034),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000b4"), "3000m", 3000, 203.884, false, 41),
            (Guid.Parse("5e550000-0000-0000-0000-0000000000b5"), "4000m", 4000, 272.8, false, 12),
        ];

        private IReadOnlyList<Stats.RiderPersonalResultDTO> Top(Guid item, int limit)
        {
            var best = Bests.Single(b => b.Id == item);
            var metres = best.BySpeed ? 250 : best.Metres;
            return Enumerable.Range(0, (int)Math.Min(limit, best.Count)).Select(rank =>
            {
                var seconds = best.Seconds * (1 + rank * 0.0041 + (rank % 3) * 0.0007);
                var end = _start.AddDays(-(rank * 11 + (int)(best.Seconds % 7))).AddMinutes(rank * 37 % 120);
                return new Stats.RiderPersonalResultDTO(Guid.NewGuid(), rank == 0 ? SampleSessionId : Guid.NewGuid(), FacilityId, end,
                    TimeSpan.FromSeconds(Math.Round(seconds, 3)), metres / seconds, metres,
                    LeaderboardExclusion: best.Metres == 1000 && rank == 0 ? Stats.LeaderboardExclusionKind.Race : null)
                { Intermediates = HarnessIntermediates(metres, TimeSpan.FromSeconds(seconds)) };
            }).ToList();
        }

        public Task<Stats.RiderPersonalBestsDTO> GetPersonalBestsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Stats.RiderPersonalBestsDTO(Bests.Select(b => new Stats.RiderPersonalBestDTO(b.Id, b.Name, b.Metres, b.BySpeed,
                b.Count, Top(b.Id, 1)[0])).ToList(), 4812, 4812 * 250));

        public Task<Stats.RiderItemTopResultsDTO> GetTopResultsAsync(Guid? riderId, Guid statisticsItemId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Stats.RiderItemTopResultsDTO(statisticsItemId, Bests.Single(b => b.Id == statisticsItemId).BySpeed, Top(statisticsItemId, limit)));

        /// <summary>Weeks or months over the sample sessions, plus some invented riding so the overview chart has bars.</summary>
        public Task<Stats.RiderActivitySeriesDTO> GetActivityAsync(Guid? riderId, DateTimeOffset from, DateTimeOffset? to, string bucket, string timeZone,
            CancellationToken cancellationToken = default)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
            var end = to ?? DateTimeOffset.UtcNow;
            var local = TimeZoneInfo.ConvertTime(from, zone).Date;
            local = bucket == "month" ? new DateTime(local.Year, local.Month, 1) : bucket == "week" ? local.AddDays(-(((int)local.DayOfWeek + 6) % 7)) : local;
            var buckets = new List<Stats.RiderActivityBucketDTO>();
            for (var i = 0; ; i++)
            {
                var start = new DateTimeOffset(local, zone.GetUtcOffset(local));
                if (start >= end) break;
                local = bucket == "month" ? local.AddMonths(1) : bucket == "week" ? local.AddDays(7) : local.AddDays(1);
                var sessions = (i * 7 + 3) % 5 + 1;
                var metres = sessions * (bucket == "month" ? 120_000 : 28_000) + (i * 3_700 % 11_000);
                buckets.Add(new(start, new DateTimeOffset(local, zone.GetUtcOffset(local)), sessions, metres,
                    TimeSpan.FromMinutes(metres / 700), TimeSpan.FromMinutes(metres / 600)));
            }
            return Task.FromResult(new Stats.RiderActivitySeriesDTO(bucket, timeZone, buckets));
        }

        public Task<Stats.RiderProfileDTO?> GetRiderProfileAsync(Guid riderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(SquadRiders.Where(r => r.Id == riderId).Select(r => new Stats.RiderProfileDTO(r.Id, r.Name, false)).FirstOrDefault());
    }

    /// <summary>
    /// A rider on track (VELOTIMER_HARNESS_LIVE=idle shows no session): eight laps around 22-23 s, a 250 m lap result
    /// for each, then a new lap every few seconds while the page is open. The squad stream does the same for each rider,
    /// except the last of <see cref="SquadRiders"/>, who is not riding.
    /// </summary>
    public sealed class FakeRiderLiveService : IRiderLiveService
    {
        private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);
        private static readonly Guid LapItem = Guid.Parse("0000000c-0000-0000-0000-00000000000c");
        private static readonly Guid Loop = Guid.Parse("0000000d-0000-0000-0000-00000000000d");

        public Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken) =>
            Task.FromResult(StreamAsync([riderId ?? UserId], idle: Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_LIVE") == "idle"
                ? [riderId ?? UserId] : [], cancellationToken, off: LiveTimingOff ? [riderId ?? UserId] : []));

        /// <summary>With VELOTIMER_HARNESS_LIVE=off, the second last squad rider rides where live timing is off.</summary>
        public Task<IAsyncEnumerable<RiderLiveMessage>> OpenSquadAsync(IReadOnlyList<Guid> riderIds, CancellationToken cancellationToken) =>
            Task.FromResult(StreamAsync(riderIds, [SquadRiders[^1].Id], cancellationToken,
                off: LiveTimingOff && SquadRiders.Count > 1 ? [SquadRiders[^2].Id] : []));

        /// <summary>A team from 500 m to the finish, a half lap each second. VELOTIMER_HARNESS_LIVE=idle waits, =off is switched off, =groups has two,
        /// and VELOTIMER_HARNESS_TEAM_HALVES stops after so many half laps.</summary>
        public async Task<IAsyncEnumerable<RiderLiveMessage>> OpenTeamAsync(Guid teamId, int metres, DateTimeOffset? start, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return Ride();

            async IAsyncEnumerable<RiderLiveMessage> Ride()
            {
                var mode = Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_LIVE");
                var last = int.TryParse(Environment.GetEnvironmentVariable("VELOTIMER_HARNESS_TEAM_HALVES"), out var stop) ? stop : 32;
                if (mode == "idle") yield return FakeTeamLive.Message();
                else if (LiveTimingOff) yield return Message(Stats.TeamLiveEvents.Team, new Stats.TeamLiveDTO([], FacilityId));
                else
                    for (var half = Math.Min(4, last); half <= last && !cancellationToken.IsCancellationRequested; half++)
                    {
                        var effort = FakeTeamLive.At(half, DateTimeOffset.UtcNow.AddSeconds(-8 * half - 2), metres, rolling: start is not null);
                        yield return mode == "groups" ? FakeTeamLive.Message(effort, effort with { Line = effort.Line.Skip(2).ToList() }) : FakeTeamLive.Message(effort);
                        try { await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken); }
                        catch (OperationCanceledException) { }
                    }
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                catch (OperationCanceledException) { }
            }
        }

        private sealed class Rider(Guid id, Guid session, DateTimeOffset start, int seed)
        {
            public Guid Id { get; } = id;
            public Guid Session { get; } = session;
            public DateTimeOffset Start { get; } = start;
            public Random Random { get; } = new(seed);
            public int Laps { get; set; }
        }

        private static async IAsyncEnumerable<RiderLiveMessage> StreamAsync(IReadOnlyList<Guid> riderIds, IReadOnlyList<Guid> idle,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken, IReadOnlyList<Guid>? off = null)
        {
            var riding = new List<Rider>();
            for (var i = 0; i < riderIds.Count; i++)
            {
                var id = riderIds[i];
                if (off?.Contains(id) == true)
                {
                    yield return Message(Stats.RiderLiveEvents.Session, new Stats.RiderLiveSessionStateDTO(id, null, FacilityId));
                    continue;
                }
                if (idle.Contains(id))
                {
                    yield return Message(Stats.RiderLiveEvents.Session, new Stats.RiderLiveSessionStateDTO(id, null));
                    continue;
                }
                var laps = new[] { 23.41, 22.87, 22.63, 22.18, 22.35, 21.96, 22.04, 22.21 }.Select(l => Math.Round(l + i * 0.7, 2)).ToArray();
                var now = DateTimeOffset.UtcNow.AddSeconds(-4 - i * 7);
                var start = now.AddSeconds(-laps.Sum() - 300);
                var rider = new Rider(id, Guid.NewGuid(), start, 7 + i) { Laps = laps.Length };
                riding.Add(rider);
                yield return Message(Stats.RiderLiveEvents.Session, State(rider, now));
                var end = start.AddSeconds(300);
                foreach (var seconds in laps)
                {
                    foreach (var message in LapMessages(rider, end, seconds)) yield return message;
                    end = end.AddSeconds(seconds);
                }
            }
            if (riding.Count == 0)
            {
                // Keep the stream open like the real one, so the page shows as connected.
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                catch (OperationCanceledException) { }
                yield break;
            }
            var turn = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(6.0 / riding.Count), cancellationToken); }
                catch (OperationCanceledException) { yield break; }
                var rider = riding[turn++ % riding.Count];
                var seconds = Math.Round(21.8 + rider.Random.NextDouble() * 1.2, 2);
                var end = DateTimeOffset.UtcNow;
                foreach (var message in LapMessages(rider, end.AddSeconds(-seconds), seconds)) yield return message;
                rider.Laps++;
                yield return Message(Stats.RiderLiveEvents.Session, State(rider, end));
            }
        }

        private static IEnumerable<RiderLiveMessage> LapMessages(Rider rider, DateTimeOffset start, double seconds)
        {
            var end = start.AddSeconds(seconds);
            var duration = TimeSpan.FromSeconds(seconds);
            yield return Message(Stats.RiderLiveEvents.Sample, new Stats.RiderLiveSampleDTO(Guid.NewGuid(), rider.Id, rider.Session, Loop, Loop,
                start, end, duration, 250, 250 / seconds, 250));
            yield return Message(Stats.RiderLiveEvents.Entry, new Stats.RiderLiveEntryDTO(Guid.NewGuid(), rider.Id, rider.Session, LapItem,
                "Lap 250 m", 250, start, end, duration, 250 / seconds, 250, true, null));
        }

        private static Stats.RiderLiveSessionStateDTO State(Rider rider, DateTimeOffset end) =>
            new(rider.Id, new Stats.RiderSessionSummaryDTO(rider.Session, FacilityId, rider.Start, end, end - rider.Start,
                end - rider.Start - TimeSpan.FromMinutes(5), rider.Laps * 250, 250 / 22.4, 250 / 21.96, rider.Laps,
                [new Stats.RiderSessionItemDTO(LapItem, "Lap 250 m")]));

        private static RiderLiveMessage Message<T>(string type, T value) => new(type, System.Text.Json.JsonSerializer.Serialize(value, Json));
    }

    /// <summary>The public facility map: the harness velodrome (the admin editor's oval), an ice oval in Hamar and one without a pin.</summary>
    /// <summary>A heated hall with typical values (estimated density) and an outdoor ice oval with wind.</summary>
    private static FakeFacilityConditionsService HarnessConditions()
    {
        var conditions = new FakeFacilityConditionsService();
        var hour = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, DateTime.UtcNow.Hour, 0, 0, TimeSpan.Zero);
        conditions.Conditions[FacilityId] = new VeloTime.Module.Conditions.Interface.FacilityConditionsDTO
        {
            FacilityId = FacilityId, Environment = VeloTime.Module.Conditions.Interface.ConditionsEnvironment.Indoor,
            Time = hour, UpdatedAt = hour.AddMinutes(12), Pressure = 99790, PressureSeaLevel = 100240,
            Temperature = 295.15, RelativeHumidity = 0.5, TemperatureSource = VeloTime.Module.Conditions.Interface.ConditionsSourceKind.Typical,
            OutsideTemperature = 275.25, OutsideRelativeHumidity = 0.765, WindSpeed = 4.2, WindFromDirection = 225,
            AirDensity = 1.172, AirDensityEstimated = true, AirDensityMean = 1.181,
        };
        conditions.Forecasts[FacilityId] = new VeloTime.Module.Conditions.Interface.FacilityConditionsForecastDTO
        {
            FacilityId = FacilityId, UpdatedAt = hour, AirDensityMean = 1.181,
            Hours = Enumerable.Range(1, 48).Select(i => new VeloTime.Module.Conditions.Interface.FacilityConditionsForecastHourDTO
                { Time = hour.AddHours(i), AirDensity = 1.172 - i * 0.0003, AirDensityEstimated = true }).ToList(),
        };
        var ice = Guid.Parse("1ce00000-0000-4000-8000-0000000000f1");
        conditions.Conditions[ice] = new VeloTime.Module.Conditions.Interface.FacilityConditionsDTO
        {
            FacilityId = ice, Environment = VeloTime.Module.Conditions.Interface.ConditionsEnvironment.Outdoor,
            Time = hour, UpdatedAt = hour.AddMinutes(8), Pressure = 98420, PressureSeaLevel = 101380,
            Temperature = 266.35, RelativeHumidity = 0.82, TemperatureSource = VeloTime.Module.Conditions.Interface.ConditionsSourceKind.MetForecast,
            OutsideTemperature = 266.35, OutsideRelativeHumidity = 0.82, WindSpeed = 2.6, WindFromDirection = 20,
            AirDensity = 1.287, AirDensityMean = 1.270,
        };
        return conditions;
    }

    public sealed class FakeFacilityMapService : VeloTime.WebUI.Mud.Client.Maps.IFacilityMapService
    {
        public Task<IReadOnlyList<VeloTime.WebUI.Mud.Client.Maps.FacilityMapView>> GetFacilityMapAsync(CancellationToken cancellationToken = default)
        {
            var layout = HarnessLayout;
            var ice = VeloTime.Module.Facilities.Interface.Course.LayoutOutlineBuilder.Oval(11.0866, 60.7929, 162, 26, 400, 0);
            Guid lane = Guid.Parse("1ce00000-0000-4000-8000-000000000001"), back = Guid.Parse("1ce00000-0000-4000-8000-000000000002");
            IReadOnlyList<VeloTime.WebUI.Mud.Client.Maps.FacilityMapView> map =
            [
                new()
                {
                    Id = FacilityId, Name = "Harness Arena", Latitude = 59.9178, Longitude = 10.7600,
                    Tracks = [new()
                    {
                        Id = layout.Id, Closed = true, Outline = layout.Outline!.ToArray(),
                        Segments = layout.Segments.OrderBy(segment => segment.Order).Select(segment => new VeloTime.WebUI.Mud.Client.Maps.FacilityMapSegment(
                            segment.Start.Id, segment.Start.Name, segment.End.Id, segment.End.Name, segment.Length,
                            segment.Start.TimingPointId is not null, segment.End.TimingPointId is not null)).ToList()
                    }]
                },
                new()
                {
                    Id = Guid.Parse("1ce00000-0000-4000-8000-0000000000f1"), Name = "Harness Ice Oval",
                    Sport = VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating,
                    Latitude = 60.7929, Longitude = 11.0866,
                    Tracks = [new()
                    {
                        Closed = true, Outline = ice.ToArray(),
                        Segments = [new(lane, "Finish", back, "200 m", 200, true, true), new(back, "200 m", lane, "Finish", 200, true, true)]
                    }]
                },
                new() { Id = Guid.Parse("1ce00000-0000-4000-8000-0000000000f2"), Name = "Harness Hall", WebsiteOff = true },
            ];
            return Task.FromResult(map);
        }
    }

    public sealed class FakeFacilityService : IFacilityService
    {
        public Task<IReadOnlyList<SessionLapPointView>> GetLapPointsAsync(Guid facilityId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionLapPointView>>(
                [new(Guid.Parse("0000000a-0000-0000-0000-000000000001"), "Finish", true), new(Guid.Parse("0000000a-0000-0000-0000-000000000004"), "Red", false),
                 new(Guid.Parse("0000000a-0000-0000-0000-000000000005"), "200 m", false), new(Guid.Parse("0000000a-0000-0000-0000-000000000006"), "Green", false)]);
        public Task<IEnumerable<FacilityView>> GetVisibleFacilitiesAsync(CancellationToken cancellationToken = default) =>
            GetFacilitiesAsync(cancellationToken);
        public Task<IEnumerable<FacilityView>> GetFacilitiesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IEnumerable<FacilityView>>([new FacilityView { Id = FacilityId, Name = "Harness Arena", TimeZone = "Europe/Oslo" }]);
        public Task<IEnumerable<CourseLayoutView>> GetFacilityLayoutsAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IEnumerable<CourseLayoutView>>(facilityId == FacilityId ? [StatisticsDefinitionSamples.Layout] : []);
        public Task<IEnumerable<InstallationView>> GetInstallationsAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CourseLayoutDetailView> GetCourseLayoutDetailAsync(Guid layoutId, CancellationToken cancellationToken = default) =>
            layoutId == StatisticsDefinitionSamples.Layout.Id ? Task.FromResult(StatisticsDefinitionSamples.LayoutDetail) : throw new NotSupportedException();
    }

    /// <summary>One 250 m layout (Finish → 100 m → Pursuit A → Finish), a lap and a 4-lap configuration, and the lap's three versions.</summary>
    private static class StatisticsDefinitionSamples
    {
        private static readonly Guid Finish = Guid.Parse("0000000a-0000-0000-0000-000000000001");
        private static readonly Guid Hundred = Guid.Parse("0000000a-0000-0000-0000-000000000002");
        private static readonly Guid PursuitA = Guid.Parse("0000000a-0000-0000-0000-000000000003");
        private static readonly Guid LapItem = Guid.Parse("0000000b-0000-0000-0000-000000000001");
        private static readonly Guid KiloItem = Guid.Parse("0000000b-0000-0000-0000-000000000002");
        private static readonly Guid LapConfig = Guid.Parse("0000000c-0000-0000-0000-000000000001");
        private static readonly Guid KiloConfig = Guid.Parse("0000000c-0000-0000-0000-000000000002");
        private static readonly Guid LayoutId = Guid.Parse("0000000d-0000-0000-0000-000000000001");
        private static readonly (Guid Id, string Name, Guid Start, string StartName, Guid End, string EndName, double Distance)[] Segments =
        [
            (Guid.NewGuid(), "Finish - 100 m", Finish, "Finish", Hundred, "100 m", 100),
            (Guid.NewGuid(), "100 m - Pursuit A", Hundred, "100 m", PursuitA, "Pursuit A", 25),
            (Guid.NewGuid(), "Pursuit A - Finish", PursuitA, "Pursuit A", Finish, "Finish", 125),
        ];

        internal static CourseLayoutView Layout { get; } = new()
        {
            Id = LayoutId,
            Segments = Segments.Select((segment, order) => new SegmentView
            {
                Id = segment.Id, Name = segment.Name, StartName = segment.StartName, EndName = segment.EndName, Distance = segment.Distance, Order = order
            }).ToList()
        };

        internal static CourseLayoutDetailView LayoutDetail { get; } = new()
        {
            Id = LayoutId,
            Segments = Segments.Select((segment, order) => new SegmentDetailView
            {
                Id = segment.Id, Distance = segment.Distance, Order = order,
                StartPoint = new() { Id = segment.Start, Name = segment.StartName },
                EndPoint = new() { Id = segment.End, Name = segment.EndName }
            }).ToList()
        };

        internal static IReadOnlyList<Stats.StatisticsItemDTO> Items { get; } =
        [
            new(LapItem, "Lap 250 m", "One lap", 250, TimeSpan.FromSeconds(10), null),
            new(KiloItem, "1000 m", "Four laps", 1000, null, null),
        ];

        internal static IReadOnlyList<Stats.StatisticsConfigurationDTO> Configurations { get; } =
        [
            new(LapConfig, LapItem, Stats.StatisticsConfigurationType.Simple, Finish, Finish, null, null, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(25))
            {
                RequiredCoursePoints = new(LayoutId, [Hundred, PursuitA]) { Match = Stats.StatisticsRequiredPointsMatch.Any },
                IntermediateCoursePointIds = [Hundred]
            },
            new(KiloConfig, KiloItem, Stats.StatisticsConfigurationType.Multi, null, null, LapConfig, 4, null, null) { SetBestOnly = false },
        ];

        internal static IReadOnlyList<StatisticsConfigurationView> ConfigurationViews =>
            VeloTime.WebUI.Mud.Services.StatisticsConfigurationViews.Resolve(Configurations, Segments
                .SelectMany(segment => new[] { (segment.Start, segment.StartName), (segment.End, segment.EndName) }).DistinctBy(point => point.Item1)
                .Select(point => new VeloTime.WebUI.Mud.Services.CourseReferenceSnapshot
                {
                    FacilityId = FacilityId, FacilityName = "Harness Arena", LayoutId = LayoutId, PointId = point.Item1, PointName = point.Item2
                }).ToArray());

        internal static IReadOnlyDictionary<Guid, string> PointNames { get; } = Segments.ToDictionary(segment => segment.Start, segment => segment.StartName);

        internal static IReadOnlyList<Stats.ManualDecisionReviewDTO> Reviews
        {
            get
            {
                var at = new DateTimeOffset(2026, 12, 20, 17, 42, 10, TimeSpan.Zero);
                Stats.ManualDecisionReviewDTO Review(Stats.ManualDecisionReviewOutcome outcome, double seconds, string? note, Stats.ManualDecisionReviewEntryDTO? now) =>
                    new(Guid.NewGuid(), outcome, Guid.NewGuid(), LapItem, "Lap 250 m", LapConfig, Stats.StatisticsConfigurationType.Simple, FacilityId,
                        Guid.NewGuid(), at, at.AddSeconds(seconds), TimeSpan.FromSeconds(seconds), 250, UserId, at.AddHours(3), note, at.AddDays(2), now);
                return
                [
                    Review(Stats.ManualDecisionReviewOutcome.Changed, 9.412, "Loop fault, far too fast for this rider",
                        new(Guid.NewGuid(), FacilityId, at, at.AddSeconds(16.87), TimeSpan.FromSeconds(16.87), 250, true, null)),
                    Review(Stats.ManualDecisionReviewOutcome.Removed, 31.204, null, null),
                ];
            }
        }

        internal static IReadOnlyList<Stats.StatisticsConfigurationVersionDTO> Versions(Guid configurationId)
        {
            var october = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
            var november = new DateTime(2026, 11, 20, 17, 30, 0, DateTimeKind.Utc);
            if (configurationId == KiloConfig)
                return [Version(KiloConfig, KiloItem, null, null, 1000, null, null, null, null, october) with { ParentConfigId = LapConfig, Repetitions = 4, SetBestOnly = false }];
            return
            [
                Version(LapConfig, LapItem, null, october, 250, null, null, null, TimeSpan.FromSeconds(30), october.AddDays(-20)),
                Version(LapConfig, LapItem, october, november, 250, TimeSpan.FromSeconds(10), null, null, TimeSpan.FromSeconds(25), october),
                Version(LapConfig, LapItem, november, null, 250, TimeSpan.FromSeconds(10), null, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(25), november),
            ];
        }

        private static Stats.StatisticsConfigurationVersionDTO Version(Guid config, Guid item, DateTime? from, DateTime? to, float distance,
            TimeSpan? itemMin, TimeSpan? itemMax, TimeSpan? min, TimeSpan? max, DateTime created) =>
            new(Guid.NewGuid(), config, item, from, to, distance, Stats.StatisticsDistanceMode.Fixed, itemMin, itemMax, min, max,
                item == LapItem ? Finish : null, item == LapItem ? Finish : null,
                item == LapItem ? new(LayoutId, [Hundred, PursuitA]) : null, null, null)
            { CreatedAtUtc = created };
    }

    public sealed class FakeStatisticsService : IStatisticsService
    {
        public Task<Stats.ActivitySummaryDTO> GetActivityAsync(DateTimeOffset from, DateTimeOffset? to = null, Guid? facilityId = null,
            CancellationToken cancellationToken = default, string? sport = null) =>
            Task.FromResult(new Stats.ActivitySummaryDTO(14, 9, 3, 412_500, TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow));
        public Task<HallOfFameView> GetHallOfFameAsync(Stats.HallOfFameRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(request.Gender is not null || request.AgeGroup is not null
                ? new HallOfFameView(true,
                    request.Category == "laps" ? [] :
                    [
                        new("Grouped rider", TimeSpan.FromSeconds(21.1), 11.85, "Harness Arena"),
                        new("Second grouped", TimeSpan.FromSeconds(22.6), 11.06, "Harness Arena")
                    ],
                    request.Category == "laps" ? [new("Grouped rider", 6, 1500)] : [])
                : new HallOfFameView(true,
                request.Category == "laps" ? [] :
                [
                    new("Harness rider", TimeSpan.FromSeconds(20), 12.5, "Harness Arena"),
                    new("Second rider", TimeSpan.FromSeconds(20.4), 12.25, "Harness Arena"),
                    new("Third rider", TimeSpan.FromSeconds(20.9), 11.96, "Harness Arena"),
                    new("Fourth rider", TimeSpan.FromSeconds(21.3), 11.74, "Harness Arena")
                ],
                request.Category == "laps" ? [new("Harness rider", 10, 2500), new("Second rider", 8, 2000)] : []));
        public Task<Stats.PublicStatisticsDiscoveryDTO> GetPublicDiscoveryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new Stats.PublicStatisticsDiscoveryDTO([new(ItemId, "Lap", "250m", 250)],
                [
                    new(ConfigId, ItemId, FacilityId, Stats.StatisticsConfigurationType.Simple, Guid.NewGuid(), "Start", Guid.NewGuid(), "Finish", null, null),
                    new(PursuitConfigId, ItemId, FacilityId, Stats.StatisticsConfigurationType.Simple, Guid.NewGuid(), "Pursuit A", Guid.NewGuid(), "Pursuit A", null, null)
                ], []));
        public Task<Stats.PublicStatisticsResultsPageDTO> GetPublicResultsAsync(Stats.GetPublicStatisticsResultsRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Stats.PublicStatisticsResultsPageDTO(
            [
                new(Guid.Parse("00000101-0000-0000-0000-000000000001"), "Rider 45 kmh", ItemId, ConfigId, FacilityId, TimeSpan.FromSeconds(20), 45, new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero)),
                new(Guid.Parse("00000102-0000-0000-0000-000000000001"), "Rider 36 kmh", ItemId, request.StatisticsItemConfigId ?? PursuitConfigId, FacilityId, TimeSpan.FromSeconds(25), 36, new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero))
            ], null, null));
        public Task<IReadOnlyList<BestStatisticsResultView>> GetBestResultsAsync(Guid? facilityId = null, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default, string? sport = null) =>
            Task.FromResult<IReadOnlyList<BestStatisticsResultView>>(
            [
                new(Guid.NewGuid(), "Lap", "Rider 45 kmh", "Harness Arena", TimeSpan.FromSeconds(20), 45),
                new(Guid.NewGuid(), "200m", "Sprint rider", "Harness Arena", TimeSpan.FromSeconds(11.412), 63.09),
                new(Guid.NewGuid(), "1000m", "Kilo rider", "Harness Arena", TimeSpan.FromSeconds(64.25), 56.03),
                new(Guid.NewGuid(), "4000m", "Pursuit rider", "Harness Arena", TimeSpan.FromSeconds(272.8), 52.79)
            ]);
        public Task<Stats.PublicLapTotalsDTO> GetLapTotalsAsync(Stats.PublicLapTotalsRequest request, CancellationToken cancellationToken = default)
        {
            Stats.PublicLapTotalsRowDTO[] rows =
            [
                new(0, "Harness rider", 112, 28_000), new(0, "Second rider", 96, 24_000), new(0, "Third rider", 96, 24_250),
                new(0, "Kilo rider", 71, 17_750), new(0, "Sprint rider", 40, 10_000), new(0, "Pursuit rider", 38, 12_160)
            ];
            var ordered = request.Measure == Stats.PublicLapTotalsMeasure.Distance
                ? rows.OrderByDescending(row => row.TotalDistanceMetres).ThenByDescending(row => row.LapCount).ToArray()
                : rows.OrderByDescending(row => row.LapCount).ThenByDescending(row => row.TotalDistanceMetres).ToArray();
            var ranked = new List<Stats.PublicLapTotalsRowDTO>();
            for (var index = 0; index < ordered.Length && index < request.Limit; index++)
            {
                var tied = index > 0 && (request.Measure == Stats.PublicLapTotalsMeasure.Distance
                    ? ordered[index].TotalDistanceMetres == ordered[index - 1].TotalDistanceMetres
                    : ordered[index].LapCount == ordered[index - 1].LapCount);
                ranked.Add(ordered[index] with { Rank = tied ? ranked[index - 1].Rank : index + 1 });
            }
            return Task.FromResult(new Stats.PublicLapTotalsDTO(true, ItemId, ranked));
        }
    }

    public sealed class FakeTransponderOwnerService : ITransponderOwnerService
    {
        private static readonly TransponderOwnerView[] Owners =
            [new(UserId, "Harness Rider", "Harness", "Rider", true), new(OtherOwnerId, "Other Rider", "Other", "Rider", true)];
        public Task<OwnTransponderProfile> GetOwnProfileAsync(CancellationToken cancellationToken = default) => Task.FromResult(new OwnTransponderProfile(UserId, "Harness Rider"));
        public Task<IReadOnlyList<TransponderOwnerView>> ResolveAsync(IReadOnlyList<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TransponderOwnerView>>(Owners.Where(owner => userIds.Contains(owner.UserId)).ToArray());
        public Task<TransponderOwnerPage> SearchAsync(string query, int? profileOffset = 0, int? keycloakOffset = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TransponderOwnerPage(Owners.Where(owner => owner.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray(), null, null));
    }

    public sealed class FakeAdminLookupService(HarnessStore store) : IAdminLookupService
    {
        public Task<TransponderOptionPage> SearchTranspondersAsync(string search, int page = 0, CancellationToken cancellationToken = default)
        {
            lock (store.Transponders)
            {
                var items = store.Transponders.Where(t => string.IsNullOrWhiteSpace(search) || t.Label.Contains(search, StringComparison.OrdinalIgnoreCase))
                    .Select(t => new TransponderOption(t.Id, t.Label, t.SystemId, t.Type, null)).ToArray();
                return Task.FromResult(new TransponderOptionPage(items.Skip(page * 10).Take(10).ToArray(), items.Length));
            }
        }

        public Task<IReadOnlyList<TransponderOption>> ResolveTranspondersAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
        {
            lock (store.Transponders)
                return Task.FromResult<IReadOnlyList<TransponderOption>>(store.Transponders.Where(t => ids.Contains(t.Id))
                    .Select(t => new TransponderOption(t.Id, t.Label, t.SystemId, t.Type, null)).ToArray());
        }

        public Task<IReadOnlyList<UserNameOption>> ResolveUserNamesAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserNameOption>>(ids.Select(id => new UserNameOption(id, null)).ToArray());
    }

    public sealed class FakeTransponderManagementService(HarnessStore store) : ITransponderManagementService
    {
        public Task<TransponderPage> GetTranspondersAsync(bool administration, int page = 0, int pageSize = 10, string search = "", bool includeHistory = true,
            CancellationToken cancellationToken = default, TransponderColumnFilters? filters = null, string? sortBy = null, bool sortDescending = false)
        {
            lock (store.Transponders)
            {
                var rows = store.Transponders
                    .Where(t => string.IsNullOrWhiteSpace(search) || t.Label.Contains(search, StringComparison.OrdinalIgnoreCase) || t.SystemId.Contains(search, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(t => t.Ownerships.Where(o => administration || o.OwnerId == UserId).Select(o => new TransponderRow(t, o))
                        .DefaultIfEmpty(administration ? new TransponderRow(t, null) : null!))
                    .Where(row => row is not null).ToArray();
                return Task.FromResult(new TransponderPage(rows.Skip(page * pageSize).Take(pageSize).ToArray(), rows.Length));
            }
        }
        public Task RegisterAsync(string code, bool administration, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RegisterTransponderResult> RegisterOwnershipAsync(RegisterTransponderRequest request, bool administration, CancellationToken cancellationToken = default)
        {
            lock (store.Transponders)
            {
                var id = Guid.NewGuid();
                var owner = request.OwnerId ?? UserId;
                store.Transponders.Add(new(id, "MyLaps X2", request.Code, request.Code, [new(Guid.NewGuid(), id, owner, request.OwnedFrom.ToUniversalTime(), request.OwnedTo?.ToUniversalTime())]));
                store.RecordOwnership(new(DateTimeOffset.UtcNow, "register", null, id, owner, request.OwnedFrom, request.OwnedTo));
            }
            return Task.FromResult(new RegisterTransponderResult(false, null, []));
        }
        public Task SaveOwnershipAsync(Guid? id, SaveTransponderOwnershipRequest request, CancellationToken cancellationToken = default)
        {
            lock (store.Transponders)
            {
                var index = store.Transponders.FindIndex(t => t.Id == request.TransponderId);
                if (index < 0) throw new HttpRequestException("Missing", null, System.Net.HttpStatusCode.NotFound);
                var transponder = store.Transponders[index];
                var ownership = new TransponderOwnershipDTO(id ?? Guid.NewGuid(), request.TransponderId, request.OwnerId,
                    request.OwnedFrom.ToUniversalTime(), request.OwnedTo?.ToUniversalTime());
                store.Transponders[index] = transponder with { Ownerships = transponder.Ownerships.Where(o => o.Id != ownership.Id).Append(ownership).ToArray() };
                store.RecordOwnership(new(DateTimeOffset.UtcNow, id.HasValue ? "update" : "create", ownership.Id, request.TransponderId, request.OwnerId, request.OwnedFrom, request.OwnedTo));
            }
            return Task.CompletedTask;
        }
        public Task EndOwnershipAsync(Guid id, bool administration, CancellationToken cancellationToken = default) => Mutate(id, "end",
            o => o with { OwnedTo = DateTimeOffset.UtcNow });
        public Task DeleteOwnershipAsync(Guid id, bool administration, CancellationToken cancellationToken = default) => Mutate(id, "delete", _ => null);
        public Task SaveTransponderAsync(Guid id, string label, CancellationToken cancellationToken = default)
        {
            lock (store.Transponders)
            {
                var index = store.Transponders.FindIndex(t => t.Id == id);
                if (index >= 0) store.Transponders[index] = store.Transponders[index] with { Label = label };
            }
            return Task.CompletedTask;
        }
        public Task DeleteTransponderAsync(Guid id, CancellationToken cancellationToken = default)
        {
            lock (store.Transponders) store.Transponders.RemoveAll(t => t.Id == id && t.Ownerships.Count == 0);
            return Task.CompletedTask;
        }
        private Task Mutate(Guid ownershipId, string operation, Func<TransponderOwnershipDTO, TransponderOwnershipDTO?> change)
        {
            lock (store.Transponders)
            {
                for (var i = 0; i < store.Transponders.Count; i++)
                {
                    var t = store.Transponders[i];
                    if (t.Ownerships.FirstOrDefault(o => o.Id == ownershipId) is not { } existing) continue;
                    var changed = change(existing);
                    store.Transponders[i] = t with { Ownerships = t.Ownerships.Select(o => o.Id == ownershipId ? changed : o).Where(o => o is not null).ToArray()! };
                    store.RecordOwnership(new(DateTimeOffset.UtcNow, operation, ownershipId, t.Id, existing.OwnerId, changed?.OwnedFrom, changed?.OwnedTo));
                }
            }
            return Task.CompletedTask;
        }
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) return directory.FullName;
        throw new InvalidOperationException("Could not locate repository.");
    }

    private static void MapPackageAsset(WebApplication app, string package, string asset, string? route = null)
    {
        var root = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var folder = Path.Combine(root, package.ToLowerInvariant());
        var path = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, asset, SearchOption.AllDirectories).FirstOrDefault() : null;
        if (path is null) throw new InvalidOperationException($"Missing restored {package}/{asset} browser asset.");
        app.MapGet(route ?? $"/_content/{package}/{asset}", () => Http.File(path, asset.EndsWith(".css") ? "text/css" : "text/javascript"));
    }
}

public sealed class DisplaySettingsBrowserHostFactAttribute : FactAttribute
{
    public DisplaySettingsBrowserHostFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("VELOTIMER_DISPLAY_SETTINGS_BROWSER_HOST") != "1")
            Skip = "Interactive test-only host. Opt in with VELOTIMER_DISPLAY_SETTINGS_BROWSER_HOST=1; bounded by /__test/shutdown or 10 minutes.";
    }
}
