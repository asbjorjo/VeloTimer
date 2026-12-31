using System.Globalization;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using DetailPage = VeloTime.WebUI.Mud.Client.Pages.Sessions.Detail;
using ListPage = VeloTime.WebUI.Mud.Client.Pages.Sessions.Index;
using AcceptInvitePage = VeloTime.WebUI.Mud.Client.Pages.AcceptInvite;

namespace VeloTime.Platform.Test;

/// <summary>
/// Access-control phase 3 in the WebUI (api/access-contract.md "Coach access (phase 3)"): the coach switcher on My
/// riding, the read-only coach view, the forbidden state, and Account → Privacy (coaches, coach invites, riders I coach).
/// </summary>
public sealed class CoachAccessRenderingTests
{
    private static readonly Guid Coached = Guid.Parse("c0ac0000-0000-4000-8000-000000000001");
    private static readonly Guid Unnamed = Guid.Parse("c0ac0000-0000-4000-8000-000000000002");
    private static readonly Guid Stranger = Guid.Parse("c0ac0000-0000-4000-8000-000000000003");
    private static readonly Guid SessionId = Guid.Parse("c0ac0000-0000-4000-8000-000000000010");
    private static readonly Guid FacilityId = Guid.Parse("c0ac0000-0000-4000-8000-000000000011");
    private static readonly Guid Lap = Guid.Parse("c0ac0000-0000-4000-8000-000000000012");
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);

    // My riding: the switcher

    [Fact]
    public async Task SessionList_ShowsTheSwitcherOnlyToCoaches()
    {
        var rider = new Sessions();
        var plain = WebUtility.HtmlDecode(await Render<ListPage>(User(), rider));
        Assert.DoesNotContain("coach-switcher", plain);
        Assert.DoesNotContain("Showing", plain);
        Assert.Contains("My sessions", plain);
        Assert.DoesNotContain(rider.Calls, call => call.Method == nameof(IRiderSessionService.GetRiderProfileAsync));
        Assert.All(rider.Calls, call => Assert.Null(call.Rider));

        var coach = new Sessions();
        var html = WebUtility.HtmlDecode(await Render<ListPage>(User(Coached, Unnamed), coach));
        Assert.Contains("coach-switcher", html);
        Assert.Contains("Showing", html);
        Assert.Contains("value=\"Me\"", html); // the signed-in rider is selected by default
        Assert.Equal([Coached, Unnamed], coach.Calls.Where(call => call.Method == nameof(IRiderSessionService.GetRiderProfileAsync))
            .Select(call => call.Rider!.Value).Order());
        // The rider's own list still uses the /me reads.
        Assert.All(coach.Calls.Where(call => call.Method != nameof(IRiderSessionService.GetRiderProfileAsync)), call => Assert.Null(call.Rider));
        Assert.Contains($"href=\"me/sessions/{SessionId:D}\"", html);
    }

    [Fact]
    public async Task CoachedRiders_ReadsRiderGrantsOnlyAndFallsBackToRider()
    {
        Assert.Empty(CoachedRiders.Ids(User()));
        Assert.Empty(CoachedRiders.Ids(TestAccessRendering.PlatformAdministrator())); // decision 2: platform admins need a grant
        Assert.Equal([Coached], CoachedRiders.Ids(User(Coached)));
        var riders = await CoachedRiders.LoadAsync([Unnamed, Coached], null, new Sessions(), CancellationToken.None);
        Assert.Equal([(Coached, "Kari Rider"), (Unnamed, (string?)null)], riders.Select(r => (r.Id, r.Name)));
    }

    // My riding: the coach view

    [Fact]
    public async Task CoachList_ReadsTheRiderAndKeepsTheRiderInLinks()
    {
        var sessions = new Sessions();
        var html = WebUtility.HtmlDecode(await Render<ListPage>(User(Coached), sessions, Query(Coached)));

        Assert.Contains("Sessions of Kari Rider", html);
        Assert.Contains("coach-read-only", html);
        Assert.Contains("read-only", html);
        Assert.Contains($"href=\"coach/riders/{Coached:D}/sessions/{SessionId:D}\"", html);
        Assert.All(sessions.Calls, call => Assert.Equal(Coached, call.Rider));
        Assert.Contains(sessions.Calls, call => call.Method == nameof(IRiderSessionService.ListAsync));
    }

    [Fact]
    public async Task CoachDetail_HasNoEditControls()
    {
        var own = WebUtility.HtmlDecode(await Render<DetailPage>(User(Coached), new Sessions(), Detail()));
        Assert.Contains("session-items-editor", own);
        Assert.DoesNotContain("coach-read-only", own);

        var sessions = new Sessions();
        var html = WebUtility.HtmlDecode(await Render<DetailPage>(User(Coached), sessions, Detail(Coached)));
        Assert.DoesNotContain("session-items-editor", html);
        Assert.DoesNotContain("mud-chipset", html);
        Assert.Contains("coach-read-only", html);
        Assert.Contains("Kari Rider", html);
        Assert.Contains("0:17.500", html); // the same results as the rider sees
        Assert.Contains($"href=\"api/riders/{Coached:D}/sessions/{SessionId:D}/entries.csv\"", html);
        Assert.Contains($"href=\"api/riders/{Coached:D}/sessions/{SessionId:D}/activity.fit\"", html);
        Assert.Contains($"href=\"api/riders/{Coached:D}/sessions/{SessionId:D}/activity.tcx\"", html);
        Assert.Contains($"href=\"coach/riders/{Coached:D}/sessions\"", html); // breadcrumb back to the rider's list
        Assert.All(sessions.Calls, call => Assert.Equal(Coached, call.Rider));
        Assert.DoesNotContain(sessions.Calls, call => call.Method == nameof(IRiderSessionService.SaveSelectedItemsAsync));
    }

    [Fact]
    public async Task NonCoach_GetsTheForbiddenState()
    {
        var sessions = new Sessions();
        var list = WebUtility.HtmlDecode(await Render<ListPage>(User(), sessions, Query(Stranger)));
        Assert.Contains("coach-forbidden", list);
        Assert.Contains("You do not have coach access to this rider.", list);
        Assert.DoesNotContain("coach-read-only", list);
        Assert.DoesNotContain("api/riders", list);
        // A rider in the URL keeps the switcher, so the user can go back to their own sessions.
        Assert.Contains("coach-switcher", list);

        var detail = WebUtility.HtmlDecode(await Render<DetailPage>(User(), new Sessions(), Detail(Stranger)));
        Assert.Contains("coach-forbidden", detail);
        Assert.DoesNotContain("0:17.500", detail);
    }

    [Fact]
    public void AcceptedCoachInvite_ContinuesToTheRidersOverview()
    {
        AccessGrantDTO Grant(string role, string type, Guid? id) => new(Guid.NewGuid(), Guid.NewGuid(), role, type, id, Guid.NewGuid(), Start, null, null, null);
        Assert.Equal($"/coach/riders/{Coached:D}", AcceptInvitePage.ContinueUrl(Grant(AccessRoles.Coach, AccessObjectTypes.Rider, Coached)));
        Assert.Equal("/", AcceptInvitePage.ContinueUrl(Grant(AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, FacilityId)));
        Assert.Equal("/", AcceptInvitePage.ContinueUrl(null));
    }

    // Account → Privacy

    [Fact]
    public async Task Privacy_ListsCoachesInvitesAndRidersICoach()
    {
        await using var test = new PrivacyHarness();
        await test.Begin();
        var text = test.Text();

        Assert.Contains("Coaches", text);
        Assert.Contains("Coach Carter", text);
        Assert.Contains("Unknown coach", text); // a grant without a recorded name
        Assert.Contains("Since", text);
        Assert.Contains("until", text); // the second coach's access ends
        Assert.Contains("Open invites", text);
        Assert.Contains("Coach access ends", text);
        Assert.Contains("Riders I coach", text);
        Assert.Contains("Kari Rider", text);
        Assert.Contains("Stop coaching", text);
        // Only live coach grants on riders count as riders I coach.
        Assert.Single(test.Buttons("Stop coaching"));
        Assert.Equal(2, test.Buttons("Remove").Count);
    }

    [Fact]
    public async Task Privacy_InvitesRevokesAndLeaves()
    {
        await using var test = new PrivacyHarness();
        await test.Begin();

        await test.Click("Invite a coach");
        await test.Click("Create link");
        var invite = Assert.Single(test.Access.Calls, call => call.Method.Name == nameof(IAccessAdministrationService.CreateCoachInviteAsync));
        Assert.Null(((CreateCoachInviteRequest)invite.Arguments[0]!).GrantExpiresAt); // no end date by default (decision 6)
        Assert.Contains("http://localhost/invite/one-time-token", test.Text());
        Assert.Contains("Copy link", test.Attributes("aria-label"));

        await test.Click(test.Buttons("Remove")[0]);
        var revoke = Assert.Single(test.Access.Calls, call => call.Method.Name == nameof(IAccessAdministrationService.RevokeCoachAsync));
        Assert.Equal(PrivacyHarness.CoachGrant, revoke.Arguments[0]);

        await test.Click("Withdraw");
        var withdraw = Assert.Single(test.Access.Calls, call => call.Method.Name == nameof(IAccessAdministrationService.RevokeCoachInviteAsync));
        Assert.Equal(PrivacyHarness.OpenInvite, withdraw.Arguments[0]);

        await test.Click("Stop coaching");
        var leave = Assert.Single(test.Access.Calls, call => call.Method.Name == nameof(IAccessAdministrationService.RevokeGrantAsync));
        Assert.Equal(PrivacyHarness.CoachingGrant, leave.Arguments[0]);
        test.Renderer.Check();
    }

    private static ClaimsPrincipal User(params Guid[] coached) => TestAccessRendering.User(new AccessSnapshotDTO
    {
        Permissions = coached.Select(rider => new AccessPermissionEntry(AccessPermissions.RiderView, AccessObjectTypes.Rider, rider)).ToList()
    });

    private static Dictionary<string, object?> Query(Guid rider) => new() { [nameof(ListPage.RiderId)] = rider };

    private static Dictionary<string, object?> Detail(Guid? rider = null) => new()
    {
        [nameof(DetailPage.Id)] = SessionId,
        [nameof(DetailPage.RiderId)] = rider
    };

    /// <summary>A fake session service: Kari Rider is coached and named, Unnamed has no profile, Stranger refuses (403).</summary>
    private sealed class Sessions : IRiderSessionService
    {
        public readonly List<(string Method, Guid? Rider)> Calls = [];

        private static readonly RiderSessionDetailDTO Session = new(
            new(SessionId, FacilityId, Start, Start.AddMinutes(30), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(25), 10000, 6.6, 15, 2, [new(Lap, "Lap")]),
            [new(Lap, "Lap", 250, Guid.NewGuid(), TimeSpan.FromSeconds(17.5), 250 / 17.5, Start.AddMinutes(5), 2, 2, true, null, null, null)]);

        private Task<T> Read<T>(string method, Guid? rider, T value)
        {
            Calls.Add((method, rider));
            return rider == Stranger ? throw new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden) : Task.FromResult(value);
        }

        public Task<RiderSessionsPageDTO> ListAsync(Guid? riderId, Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
            CancellationToken cancellationToken = default) => Read(nameof(ListAsync), riderId, new RiderSessionsPageDTO([Session.Session], null));

        public Task<RiderSessionDetailDTO?> GetAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
            Read<RiderSessionDetailDTO?>(nameof(GetAsync), riderId, Session);

        public Task<IReadOnlyList<RiderSessionEntryDTO>> GetEntriesAsync(Guid? riderId, Guid id, Guid? statisticsItemId, CancellationToken cancellationToken = default) =>
            Read<IReadOnlyList<RiderSessionEntryDTO>>(nameof(GetEntriesAsync), riderId,
                [new(Session.Bests[0].BestEntryId!.Value, Lap, Start.AddMinutes(5).AddSeconds(-17.5), Start.AddMinutes(5), TimeSpan.FromSeconds(17.5), 250 / 17.5, 250, true, null)]);

        public Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
            Read(nameof(GetSamplesAsync), riderId, new RiderSessionSamplesDTO([], false));

        public Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Read(nameof(GetSamplesAsync), riderId, new RiderSessionSamplesDTO([], false));

        public Task<IReadOnlyList<RiderSessionEntryDTO>> GetPartsAsync(Guid? riderId, Guid id, Guid entryId, CancellationToken cancellationToken = default) =>
            Read(nameof(GetPartsAsync), riderId, (IReadOnlyList<RiderSessionEntryDTO>)[]);

        public Task<RiderSessionSetsDTO> GetSetsAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default) =>
            Read(nameof(GetSetsAsync), riderId, new RiderSessionSetsDTO([], [], false));

        public Task<RiderItemTrendDTO> GetTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default) =>
            Read(nameof(GetTrendAsync), riderId, new RiderItemTrendDTO(statisticsItemId, []));

        public Task<RiderDropOffTrendDTO> GetDropOffTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, double? maxSeconds, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default) =>
            Read(nameof(GetDropOffTrendAsync), riderId, new RiderDropOffTrendDTO(statisticsItemId, []));

        public Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
            Read<IReadOnlyList<Guid>>(nameof(GetSelectedItemsAsync), riderId, []);

        public Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default) =>
            Read(nameof(SaveSelectedItemsAsync), null, statisticsItemIds);

        public Task<RiderPersonalBestsDTO> GetPersonalBestsAsync(Guid? riderId, CancellationToken cancellationToken = default) =>
            Read(nameof(GetPersonalBestsAsync), riderId, new RiderPersonalBestsDTO(
                [new(Lap, "Lap", 250, false, 2, new(Session.Bests[0].BestEntryId!.Value, SessionId, FacilityId, Start.AddMinutes(5),
                    TimeSpan.FromSeconds(17.5), 250 / 17.5, 250))], 2, 500));

        public Task<RiderItemTopResultsDTO> GetTopResultsAsync(Guid? riderId, Guid statisticsItemId, int limit, CancellationToken cancellationToken = default) =>
            Read(nameof(GetTopResultsAsync), riderId, new RiderItemTopResultsDTO(statisticsItemId, false, []));

        public Task<RiderActivitySeriesDTO> GetActivityAsync(Guid? riderId, DateTimeOffset from, DateTimeOffset? to, string bucket, string timeZone,
            CancellationToken cancellationToken = default) =>
            Read(nameof(GetActivityAsync), riderId, new RiderActivitySeriesDTO(bucket, timeZone, []));

        public Task<RiderProfileDTO?> GetRiderProfileAsync(Guid riderId, CancellationToken cancellationToken = default)
        {
            Calls.Add((nameof(GetRiderProfileAsync), riderId));
            return Task.FromResult(riderId == Coached ? new RiderProfileDTO(riderId, "Kari Rider", false) : null);
        }
    }

    private static async Task<string> Render<TPage>(ClaimsPrincipal user, IRiderSessionService sessions, Dictionary<string, object?>? parameters = null)
        where TPage : IComponent
    {
        var services = new ServiceCollection();
        services.AddTestAuthenticationState(user);
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(sessions);
        services.AddSingleton<IRidingTeamsService>(new FakeRidingTeams(empty: true)).AddSingleton<ITeamEffortsService>(new FakeTeamEfforts(empty: true));
        services.AddSingleton<VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService>(new FakeRiderConditionsService());
        services.AddSingleton<IDeviceRecordingService>(new FakeDeviceRecordingService());
        // Strava not set up: the session page shows no export controls.
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IExportService>((method, _) => method.Name switch
        {
            nameof(IExportService.GetConnectionsAsync) => (IReadOnlyList<VeloTime.Module.Export.Interface.ExportConnectionDTO>)[],
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            nameof(IFacilityService.GetFacilitiesAsync) or nameof(IFacilityService.GetVisibleFacilitiesAsync) => (IEnumerable<FacilityView>)[new FacilityView { Id = FacilityId, Name = "Arena" }],
            _ => throw new NotSupportedException(method.Name)
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(
                DisplayTestRendering.Parameters<TPage>(ParameterView.FromDictionary(parameters ?? []))).ConfigureAwait(false)).ToHtmlString());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous; }
    }

    /// <summary>Account → Privacy on a real event-dispatching renderer, so button clicks run the component's own handlers.</summary>
    private sealed class PrivacyHarness : IAsyncDisposable
    {
        public static readonly Guid CoachGrant = Guid.Parse("9a000000-0000-4000-8000-000000000001");
        public static readonly Guid EndingCoachGrant = Guid.Parse("9a000000-0000-4000-8000-000000000002");
        public static readonly Guid OpenInvite = Guid.Parse("9a000000-0000-4000-8000-000000000003");
        public static readonly Guid CoachingGrant = Guid.Parse("9a000000-0000-4000-8000-000000000004");
        private static readonly Guid Me = Guid.Parse("9a000000-0000-4000-8000-0000000000ff");

        private readonly ServiceProvider provider;
        private readonly CultureInfo culture = CultureInfo.CurrentUICulture;
        public readonly EventRenderer Renderer;
        public readonly PlatformServiceTests.TestProxy Access;

        public PrivacyHarness()
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            AccessGrantDTO Grant(Guid id, Guid user, Guid rider, string? name, DateTimeOffset? ends = null) =>
                new(id, user, AccessRoles.Coach, AccessObjectTypes.Rider, rider, rider, Start, ends, null, null, name);
            var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, args) => method.Name switch
            {
                nameof(IAccessAdministrationService.MyCoachesAsync) => (IReadOnlyList<AccessGrantDTO>)
                    [Grant(CoachGrant, Guid.NewGuid(), Me, "Coach Carter"), Grant(EndingCoachGrant, Guid.NewGuid(), Me, null, Start.AddDays(60))],
                nameof(IAccessAdministrationService.MyCoachInvitesAsync) => (IReadOnlyList<AccessInviteDTO>)
                    [new(OpenInvite, AccessRoles.Coach, AccessObjectTypes.Rider, Me, Me, Start, Start.AddDays(7), Start.AddDays(90), null, null, null)],
                nameof(IAccessAdministrationService.MyGrantsAsync) => (IReadOnlyList<AccessGrantDTO>)
                [
                    Grant(CoachingGrant, Me, Coached, "Me"),
                    Grant(Guid.NewGuid(), Me, Unnamed, "Me") with { RevokedAt = Start },
                    new(Guid.NewGuid(), Me, AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, FacilityId, Guid.NewGuid(), Start, null, null, null)
                ],
                nameof(IAccessAdministrationService.CreateCoachInviteAsync) => new AccessInviteCreatedDTO(
                    new(Guid.NewGuid(), AccessRoles.Coach, AccessObjectTypes.Rider, Me, Me, Start, Start.AddDays(7), null, null, null, null), "one-time-token"),
                nameof(IAccessAdministrationService.RevokeCoachAsync) or nameof(IAccessAdministrationService.RevokeCoachInviteAsync)
                    or nameof(IAccessAdministrationService.RevokeGrantAsync) => null,
                _ => throw new NotSupportedException(method.Name)
            });
            Access = (PlatformServiceTests.TestProxy)(object)access;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton(access);
            services.AddSingleton<IRiderSessionService>(new Sessions());
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IDialogService>((method, _) => method.Name == nameof(IDialogService.ShowMessageBoxAsync)
                ? true : throw new NotSupportedException(method.Name)));
            provider = services.BuildServiceProvider();
            Renderer = new(provider, provider.GetRequiredService<ILoggerFactory>());
        }

        public Task Begin() => Renderer.Dispatcher.InvokeAsync(() => Renderer.Start());

        public string Text() => string.Concat(Renderer.Frames().Where(frame => frame.FrameType == RenderTreeFrameType.Text || frame.FrameType == RenderTreeFrameType.Markup)
            .Select(frame => frame.FrameType == RenderTreeFrameType.Text ? frame.TextContent : frame.MarkupContent));

        public IReadOnlyList<string> Attributes(string name) => Renderer.Frames()
            .Where(frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == name)
            .Select(frame => frame.AttributeValue?.ToString() ?? "").ToList();

        public IReadOnlyList<MudButton> Buttons(string text) =>
            Renderer.Components<MudButton>().Where(button => Renderer.Text(button).Trim() == text).ToList();

        public Task Click(string text) => Click(Buttons(text).Single());

        public Task Click(MudButton button) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Click(button));

        public async ValueTask DisposeAsync()
        {
            await Renderer.DisposeAsync();
            await provider.DisposeAsync();
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
        }
    }

    private sealed class PrivacyHost : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
            builder.AddAttribute(1, "Value", DisplayTestRendering.Utc);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
            {
                child.OpenComponent<CoachAccessSettings>(0);
                child.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    private sealed class EventRenderer(IServiceProvider services, ILoggerFactory logger) : Renderer(services, logger)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        private readonly List<Exception> errors = [];
        private int root;
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
        protected override void HandleException(Exception exception) => errors.Add(exception);
        public void Check() => Assert.Empty(errors);

        public Task Start()
        {
            root = AssignRootComponentId(new PrivacyHost());
            return RenderRootComponentAsync(root, ParameterView.Empty);
        }

        public IEnumerable<RenderTreeFrame> Frames(int? id = null)
        {
            var frames = GetCurrentRenderTreeFrames(id ?? root);
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames.Array[i];
                yield return frame;
                if (frame.FrameType == RenderTreeFrameType.Component)
                    foreach (var child in Frames(frame.ComponentId)) yield return child;
            }
        }

        public IEnumerable<T> Components<T>() => Frames().Where(frame => frame.FrameType == RenderTreeFrameType.Component).Select(frame => frame.Component).OfType<T>();

        private int Id(IComponent component) => Frames().First(frame => frame.FrameType == RenderTreeFrameType.Component && ReferenceEquals(frame.Component, component)).ComponentId;

        public string Text(IComponent component) => string.Concat(Frames(Id(component)).Where(frame => frame.FrameType == RenderTreeFrameType.Text).Select(frame => frame.TextContent));

        public Task Click(IComponent component)
        {
            var frame = Frames(Id(component)).First(frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == "onclick" && frame.AttributeEventHandlerId != 0);
            return DispatchEventAsync(frame.AttributeEventHandlerId, null, new MouseEventArgs());
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/me/sessions");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}
