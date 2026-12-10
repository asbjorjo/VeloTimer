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
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using AccessPage = VeloTime.WebUI.Mud.Client.Pages.Admin.Access;

namespace VeloTime.Platform.Test;

/// <summary>
/// The access audit in the WebUI (api/access-contract.md "Audit"): the "Access history" table on Admin → Access and the
/// rider's "Coach history" on Account → Privacy. Rows carry localized kinds and roles and names, never ids.
/// </summary>
public sealed class AccessAuditRenderingTests
{
    private static readonly Guid Admin = Guid.Parse("a0d10000-0000-4000-8000-0000000000a1");
    private static readonly Guid Holder = Guid.Parse("a0d10000-0000-4000-8000-0000000000b1");
    private static readonly Guid Stranger = Guid.Parse("a0d10000-0000-4000-8000-0000000000c1");
    private static readonly Guid Facility = Guid.Parse("a0d10000-0000-4000-8000-0000000000f1");
    private static readonly Guid Invite = Guid.Parse("a0d10000-0000-4000-8000-0000000000d1");
    private static readonly Guid Grant = Guid.Parse("a0d10000-0000-4000-8000-0000000000e1");
    private static readonly DateTimeOffset At = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static AccessAuditView Row(string kind, Guid actor, string? actorName, Guid? subject, string? subjectName, Guid? invite = null, Guid? grant = null,
        string role = AccessRoles.FacilityDisplayAdmin, int minutes = 0) =>
        new(new(At.AddMinutes(minutes), kind, role, AccessObjectTypes.Facility, Facility, actor, subject, subjectName, grant, invite), actorName, subjectName);

    private static IReadOnlyList<AccessAuditView> History() =>
    [
        Row(AccessAuditKinds.Left, Holder, "Hanne Holder", Holder, "Hanne Holder", grant: Grant, minutes: 6),
        Row(AccessAuditKinds.Revoked, Admin, "Ada Admin", Stranger, null, grant: Guid.NewGuid(), minutes: 5),
        Row(AccessAuditKinds.Granted, Admin, "Ada Admin", Holder, "Hanne Holder", grant: Grant, minutes: 4),
        Row(AccessAuditKinds.Granted, Stranger, null, Holder, "Hanne Holder", invite: Invite, grant: Guid.NewGuid(), role: AccessRoles.FacilityTimingViewer, minutes: 3),
        Row(AccessAuditKinds.InviteAccepted, Holder, "Hanne Holder", Holder, "Hanne Holder", invite: Invite, minutes: 2),
        Row(AccessAuditKinds.InviteRevoked, Admin, "Ada Admin", null, null, invite: Guid.NewGuid(), minutes: 1),
        Row(AccessAuditKinds.InviteCreated, Stranger, null, null, null, invite: Invite, role: AccessRoles.FacilityAdmin),
    ];

    [Fact]
    public async Task Table_ShowsKindsRolesNamesAndFallbacksButNoIds()
    {
        var html = WebUtility.HtmlDecode(await Render(new() { [nameof(AccessAuditList.Items)] = History() }));

        foreach (var text in new[] { "When", "What", "Role", "By", "For" }) Assert.Contains($">{text}</th>", html);
        Assert.Contains("Left the role", html);
        Assert.Contains(">Revoked<", html);
        Assert.Contains("Granted directly", html);     // no inviteId
        Assert.Contains("Granted via invite", html);   // inviteId
        Assert.Contains("Invite accepted", html);
        Assert.Contains("Invite withdrawn", html);
        Assert.Contains("Invite created", html);
        Assert.Contains("Info screen admin", html);
        Assert.Contains("Timing viewer", html);
        Assert.Contains("Facility admin", html);
        Assert.Contains("Ada Admin", html);
        Assert.Contains("Hanne Holder", html);
        Assert.Contains("Unknown user", html);         // the stranger, as actor and as revoked holder
        Assert.Contains(At.AddMinutes(6).ToString("g", CultureInfo.GetCultureInfo("en-US")), html); // UTC display settings
        foreach (var id in new[] { Admin, Holder, Stranger, Facility, Invite, Grant }) Assert.DoesNotContain(id.ToString("D"), html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Table_LeavesForWhomEmptyForInviteCreationAndWithdrawal()
    {
        var created = WebUtility.HtmlDecode(await Render(new() { [nameof(AccessAuditList.Items)] = (IReadOnlyList<AccessAuditView>)[History()[^1]] }));
        Assert.Contains("Invite created", created);
        Assert.Equal(1, Count(created, "Unknown user")); // only the actor; the invite has no subject
        var withdrawn = WebUtility.HtmlDecode(await Render(new() { [nameof(AccessAuditList.Items)] = (IReadOnlyList<AccessAuditView>)[History()[^2]] }));
        Assert.Contains("Ada Admin", withdrawn);
        Assert.DoesNotContain("Unknown user", withdrawn);
    }

    [Fact]
    public async Task Table_LocalizesKindsInNorwegian()
    {
        var html = WebUtility.HtmlDecode(await Render(new() { [nameof(AccessAuditList.Items)] = History() }, "nb-NO"));
        Assert.Contains("Tildelt via invitasjon", html);
        Assert.Contains("Tildelt direkte", html);
        Assert.Contains("Forlot rollen", html);
        Assert.Contains("Invitasjon trukket tilbake", html);
        Assert.Contains("Ukjent bruker", html);
    }

    [Fact]
    public async Task UnknownKindAndRole_DoNotShowRawValues()
    {
        var odd = new AccessAuditView(new(At, "teleported", "wizard", AccessObjectTypes.Facility, Facility, Admin, null, null, null, null), "Ada Admin", null);
        var html = WebUtility.HtmlDecode(await Render(new() { [nameof(AccessAuditList.Items)] = (IReadOnlyList<AccessAuditView>)[odd] }));
        Assert.Contains("Access changed", html);
        Assert.Contains("Unknown role", html);
        Assert.DoesNotContain("teleported", html.Replace("data-kind=\"teleported\"", ""));
        Assert.DoesNotContain("wizard", html);
    }

    [Fact]
    public async Task ErrorAndEmptyStates()
    {
        var error = WebUtility.HtmlDecode(await Render(new() { [nameof(AccessAuditList.Error)] = "NoPermission" }));
        Assert.Contains("role=\"alert\"", error);
        Assert.Contains("You do not have permission", error);
        Assert.DoesNotContain("<table", error);

        var empty = WebUtility.HtmlDecode(await Render(new() { [nameof(AccessAuditList.Items)] = (IReadOnlyList<AccessAuditView>)[] }));
        Assert.Contains("No access changes yet", empty);
        var compactEmpty = WebUtility.HtmlDecode(await Render(new()
        {
            [nameof(AccessAuditList.Compact)] = true, [nameof(AccessAuditList.EmptyTitle)] = "No coach changes yet"
        }));
        Assert.Contains("No coach changes yet", compactEmpty);
    }

    [Fact]
    public async Task Compact_NamesTheSignedInUserAsYou()
    {
        var html = WebUtility.HtmlDecode(await Render(new()
        {
            [nameof(AccessAuditList.Items)] = (IReadOnlyList<AccessAuditView>)
            [
                Row(AccessAuditKinds.Granted, Stranger, null, Holder, "Coach Carter", invite: Invite, role: AccessRoles.Coach, minutes: 1),
                Row(AccessAuditKinds.InviteCreated, Stranger, null, null, null, invite: Invite, role: AccessRoles.Coach),
            ],
            [nameof(AccessAuditList.Compact)] = true,
            [nameof(AccessAuditList.Self)] = (Guid?)Stranger
        }));
        Assert.Contains("access-audit-list", html);
        Assert.Contains("Granted via invite · Coach", html);
        Assert.Contains("By You, for Coach Carter", html);
        Assert.Contains("Invite created · Coach", html);
        Assert.Contains(">By You<", html);
        Assert.DoesNotContain("Unknown user", html);
        Assert.DoesNotContain("<table", html);
    }

    [Fact]
    public async Task AccessPage_LoadsTheAuditOnlyWhenOpened()
    {
        var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, args) => method.Name switch
        {
            nameof(IAccessAdministrationService.ListGrantsAsync) => (IReadOnlyList<AccessGrantView>)[],
            nameof(IAccessAdministrationService.ListInvitesAsync) => (IReadOnlyList<AccessInviteDTO>)[],
            nameof(IAccessAdministrationService.ListAuditAsync) => History(),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var test = new Harness<AccessPage>(access, TestAccessRendering.PlatformAdministrator());
        await test.Begin();
        var calls = ((PlatformServiceTests.TestProxy)(object)access).Calls;
        Assert.DoesNotContain(calls, call => call.Method.Name == nameof(IAccessAdministrationService.ListAuditAsync));
        Assert.Contains("Access history", test.Text());
        Assert.DoesNotContain("Granted directly", test.Text());

        await test.Click("Show history");
        var audit = Assert.Single(calls, call => call.Method.Name == nameof(IAccessAdministrationService.ListAuditAsync));
        Assert.Equal([AccessObjectTypes.Platform, null], audit.Arguments.Take(2));
        Assert.Contains("Granted directly", test.Text());
        Assert.Contains("Unknown user", test.Text());
        Assert.Single(test.Buttons("Hide history"));

        // Refresh reloads the open history with the grants and invites.
        await test.Renderer.Dispatcher.InvokeAsync(() => test.Renderer.Click(test.Renderer.Components<MudIconButton>().First(b => b.Icon == Icons.Material.Filled.Refresh)));
        Assert.Equal(2, calls.Count(call => call.Method.Name == nameof(IAccessAdministrationService.ListAuditAsync)));

        await test.Click("Hide history");
        Assert.DoesNotContain("Granted directly", test.Text());
        test.Renderer.Check();
    }

    [Fact]
    public async Task AccessPage_LetsPlatformAdminsCoachARider()
    {
        var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, _) => method.Name switch
        {
            nameof(IAccessAdministrationService.ListGrantsAsync) => (IReadOnlyList<AccessGrantView>)[],
            nameof(IAccessAdministrationService.ListInvitesAsync) => (IReadOnlyList<AccessInviteDTO>)[],
            _ => throw new NotSupportedException(method.Name)
        });
        await using var test = new Harness<AccessPage>(access, TestAccessRendering.PlatformAdministrator());
        await test.Begin();
        // The form itself (rider picker, end date) is covered by the UI check in the PR; this renderer can't host pickers.
        Assert.Single(test.Buttons("Coach a rider"));
        test.Renderer.Check();

        await using var facilityAdmin = new Harness<AccessPage>(access,
            TestAccessRendering.FacilityUser((AccessPermissions.AccessManage, Guid.Parse("11111111-1111-1111-1111-111111111111"))));
        await facilityAdmin.Begin();
        Assert.Empty(facilityAdmin.Buttons("Coach a rider"));
    }

    [Fact]
    public async Task AccessPage_ShowsAuditErrorsWithTheirMessage()
    {
        var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, _) => method.Name switch
        {
            nameof(IAccessAdministrationService.ListGrantsAsync) => (IReadOnlyList<AccessGrantView>)[],
            nameof(IAccessAdministrationService.ListInvitesAsync) => (IReadOnlyList<AccessInviteDTO>)[],
            nameof(IAccessAdministrationService.ListAuditAsync) => throw new AccessUiException(403, AccessProblemCodes.Forbidden),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var test = new Harness<AccessPage>(access, TestAccessRendering.PlatformAdministrator());
        await test.Begin();
        await test.Click("Show history");
        Assert.Contains("You do not have permission", test.Text());
        Assert.Single(test.Buttons("Retry"));
        test.Renderer.Check();
    }

    [Fact]
    public async Task Privacy_ShowsTheCoachHistoryWhenOpened()
    {
        var me = Guid.Parse("9a000000-0000-4000-8000-0000000000ff");
        var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, _) => method.Name switch
        {
            nameof(IAccessAdministrationService.MyCoachesAsync) => (IReadOnlyList<AccessGrantDTO>)[],
            nameof(IAccessAdministrationService.MyCoachInvitesAsync) => (IReadOnlyList<AccessInviteDTO>)[],
            nameof(IAccessAdministrationService.MyGrantsAsync) => (IReadOnlyList<AccessGrantDTO>)[],
            nameof(IAccessAdministrationService.MyCoachHistoryAsync) => (IReadOnlyList<AccessAuditView>)
            [
                Row(AccessAuditKinds.Left, Holder, "Coach Carter", Holder, "Coach Carter", grant: Grant, role: AccessRoles.Coach, minutes: 2),
                Row(AccessAuditKinds.InviteCreated, me, null, null, null, invite: Invite, role: AccessRoles.Coach),
            ],
            _ => throw new NotSupportedException(method.Name)
        });
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", me.ToString())], "test"));
        await using var test = new Harness<CoachAccessSettings>(access, user);
        await test.Begin();
        var calls = ((PlatformServiceTests.TestProxy)(object)access).Calls;
        Assert.DoesNotContain(calls, call => call.Method.Name == nameof(IAccessAdministrationService.MyCoachHistoryAsync));
        Assert.Equal("false", test.Buttons("Coach history").Single().UserAttributes["aria-expanded"]);

        await test.Click("Coach history");
        Assert.Single(calls, call => call.Method.Name == nameof(IAccessAdministrationService.MyCoachHistoryAsync));
        var text = test.Text();
        Assert.Contains("Left the role · Coach", text);
        Assert.Contains("By Coach Carter, for Coach Carter", text);
        Assert.Contains("Invite created · Coach", text);
        Assert.Contains("By You", text);
        Assert.Equal("true", test.Buttons("Coach history").Single().UserAttributes["aria-expanded"]);
        test.Renderer.Check();
    }

    private static int Count(string text, string value) => (text.Length - text.Replace(value, "").Length) / value.Length;

    private static async Task<string> Render(Dictionary<string, object?> parameters, string culture = "en")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTestAdminFacilityChoice();
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(
                DisplayTestRendering.Parameters<AccessAuditList>(ParameterView.FromDictionary(parameters))).ConfigureAwait(false)).ToHtmlString());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous; }
    }

    /// <summary>One component on an event-dispatching renderer, so button clicks run the component's own handlers.</summary>
    private sealed class Harness<TComponent> : IAsyncDisposable where TComponent : IComponent
    {
        private readonly ServiceProvider provider;
        private readonly CultureInfo culture = CultureInfo.CurrentUICulture;
        public readonly EventRenderer Renderer;

        public Harness(IAccessAdministrationService access, ClaimsPrincipal user)
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            var services = new ServiceCollection();
            services.AddTestAuthenticationState(user);
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTestAdminFacilityChoice();
            services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton(access);
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
            {
                nameof(IFacilityService.GetFacilitiesAsync) or nameof(IFacilityService.GetVisibleFacilitiesAsync) => (IEnumerable<FacilityView>)[new FacilityView { Id = Facility, Name = "Arena" }],
                _ => throw new NotSupportedException(method.Name)
            }));
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, _) => throw new NotSupportedException(method.Name)));
            provider = services.BuildServiceProvider();
            Renderer = new(provider, provider.GetRequiredService<ILoggerFactory>());
        }

        public Task Begin() => Renderer.Dispatcher.InvokeAsync(() => Renderer.Start(new Host()));

        public string Text() => string.Concat(Renderer.Frames().Where(frame => frame.FrameType == RenderTreeFrameType.Text || frame.FrameType == RenderTreeFrameType.Markup)
            .Select(frame => frame.FrameType == RenderTreeFrameType.Text ? frame.TextContent : frame.MarkupContent));

        public IReadOnlyList<string> Attributes(string name) => Renderer.Frames()
            .Where(frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == name)
            .Select(frame => frame.AttributeValue?.ToString() ?? "").ToList();

        public IReadOnlyList<MudButton> Buttons(string text) =>
            Renderer.Components<MudButton>().Where(button => Renderer.Text(button).Trim() == text).ToList();

        public Task Click(string text) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Click(Buttons(text).Single()));

        public async ValueTask DisposeAsync()
        {
            await Renderer.DisposeAsync();
            await provider.DisposeAsync();
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
        }

        private sealed class Host : ComponentBase
        {
            protected override void BuildRenderTree(RenderTreeBuilder builder)
            {
                builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
                builder.AddAttribute(1, "Value", DisplayTestRendering.Utc);
                builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
                {
                    child.OpenComponent<TComponent>(0);
                    child.CloseComponent();
                }));
                builder.CloseComponent();
            }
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

        public Task Start(IComponent host)
        {
            root = AssignRootComponentId(host);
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
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/access");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}
