using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class NotificationsRenderingTests
{
    private static NotificationDTO Notice(NotificationSeverity severity = NotificationSeverity.Warning, long version = 1,
        NotificationHideDTO? hide = null) => new(Guid.Parse("10000000-0000-0000-0000-000000000001"), version,
            new(new("English <script>", "<b>plain text</b>"), new("Norsk <script>", "<b>ren tekst</b>")),
            severity, DateTimeOffset.UtcNow.AddHours(-1), null, hide);

    private static NotificationUiSnapshot Snapshot(bool authenticated, params NotificationDTO[] items) =>
        new(new(DateTimeOffset.UtcNow, null, items), authenticated);

    [Theory]
    [InlineData("en", NotificationSeverity.Info, false, "Hide permanently", "Hide for 1 day(s)")]
    [InlineData("en", NotificationSeverity.Warning, false, "Hide for 1 day(s)", "Hide for this browser tab")]
    [InlineData("en", NotificationSeverity.Error, false, "Hide for this browser tab", "Hide permanently")]
    [InlineData("en", NotificationSeverity.Info, true, "Hide for this browser tab", "Hide permanently")]
    [InlineData("nb-NO", NotificationSeverity.Warning, false, "Skjul i 1 dag(er)", "Skjul for denne nettleserfanen")]
    public async Task SnackbarShowsPlainTextAndTheHideOptionsForItsSeverity(string culture, NotificationSeverity severity,
        bool anonymous, string expected, string absent)
    {
        await using var provider = Services().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var root = await renderer.RenderComponentAsync<NotificationSnackbar>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(NotificationSnackbar.Notice)] = Notice(severity),
                [nameof(NotificationSnackbar.Anonymous)] = anonymous,
                [nameof(NotificationSnackbar.Settings)] = DisplayTestRendering.Utc,
                [nameof(NotificationSnackbar.Hide)] = (Func<NotificationHideOption, Task>)(_ => Task.CompletedTask)
            }));
            return root.ToHtmlString();
        });
        Assert.Contains(expected, html);
        Assert.DoesNotContain(absent, html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;b&gt;", html);
        Assert.Contains("aria-live=\"polite\"", html);
    }

    [Fact]
    public async Task HostSkipsHiddenAndNotYetStartedNotices()
    {
        var hidden = Notice(NotificationSeverity.Error, hide: new(NotificationHideOption.Good, DateTimeOffset.UtcNow, null))
            with { Id = Guid.NewGuid() };
        var future = Notice(NotificationSeverity.Error) with { Id = Guid.NewGuid(), StartsAtUtc = DateTimeOffset.UtcNow.AddHours(1) };
        var visible = Notice(NotificationSeverity.Info);
        var services = Services();
        services.AddSingleton<AuthenticationStateProvider>(new AnonymousAuthentication());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((_, _) => Snapshot(true, hidden, future, visible)));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            NotificationsHost? host = null;
            await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => host = value) }));
            await host!.Refresh();
            var shown = Assert.Single(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
            Assert.Equal(Severity.Info, shown.Severity);
        });
    }

    [Fact]
    public async Task HideIsOptimisticAndAFailedSaveShowsNoError()
    {
        var notice = Notice(NotificationSeverity.Info);
        var services = Services();
        services.AddSingleton<AuthenticationStateProvider>(new AnonymousAuthentication());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((method, _) => method.Name switch
        {
            nameof(INotificationsService.ActiveAsync) => Snapshot(true, notice),
            nameof(INotificationsService.HideAsync) => throw new NotificationUiException(503, NotificationErrorCodes.DependencyUnavailable),
            _ => throw new NotSupportedException(method.Name)
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            NotificationsHost? host = null;
            var root = await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => host = value) }));
            await host!.Refresh();
            Assert.Single(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
            await Call(host, "Hide", notice, NotificationHideOption.Good, (int)Field(host, "_epoch")!);
            Assert.Empty(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
            Assert.DoesNotContain("role=\"alert\"", root.ToHtmlString());
        });
    }

    [Fact]
    public async Task SignedInHideIsSentToTheBff()
    {
        var notice = Notice(NotificationSeverity.Info);
        var js = new NotificationsUiTransportTests.Browser();
        js.Replies.Enqueue((200, new ActiveNotificationsDTO(DateTimeOffset.UtcNow, null, [notice]), true, false));
        js.Replies.Enqueue((204, "", true, false));
        var services = Services();
        services.AddSingleton<INotificationsService>(new NotificationsBrowserService(js));
        services.AddSingleton<AuthenticationStateProvider>(new AnonymousAuthentication());
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            NotificationsHost? host = null;
            await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => host = value) }));
            await host!.Refresh();
            Assert.False((bool)Field(host, "_anonymous")!);
            await Call(host, "Hide", notice, NotificationHideOption.Good, (int)Field(host, "_epoch")!);
            Assert.Contains(js.Requests, r => r.Method == "PUT" && r.Path == $"/api/notifications/{notice.Id}/hide" &&
                r.Body == "{\"for\":\"good\"}");
        });
    }

    [Fact]
    public async Task HostDeduplicatesByUuidVersionAndRemovesEndedOrLoggedOutNotices()
    {
        var current = Notice();
        var services = Services();
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((method, _) =>
        {
            Assert.Equal(nameof(INotificationsService.ActiveAsync), method.Name);
            var now = DateTimeOffset.UtcNow;
            // Fresh object/collection each time, just as after JSON deserialization.
            return new NotificationUiSnapshot(new(now, null, [current with { }]), true);
        }));
        var authentication = new AnonymousAuthentication();
        services.AddSingleton<AuthenticationStateProvider>(authentication);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            NotificationsHost? component = null;
            await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => component = value) }));
            var snackbar = provider.GetRequiredService<ISnackbar>();
            await component!.Refresh();
            var first = Assert.Single(snackbar.ShownSnackbars);
            await component.Refresh();
            Assert.Same(first, Assert.Single(snackbar.ShownSnackbars));
            current = current with { Version = 2 };
            await component.Refresh();
            Assert.NotSame(first, Assert.Single(snackbar.ShownSnackbars));
            current = current with { EndsAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1) };
            await component.Refresh();
            Assert.Empty(snackbar.ShownSnackbars);
            current = Notice();
            await component.Refresh();
            Assert.Single(snackbar.ShownSnackbars);
            await Call(component, "AuthenticationChanged", authentication.GetAuthenticationStateAsync());
            Assert.Empty(snackbar.ShownSnackbars);
        });
    }

    [Fact]
    public async Task HostSubscribesOnlyOnInteractiveRenderMarshalsCallbacksRestartsForAuthAndDisposes()
    {
        var source = new RecordingNotificationRefreshSource();
        var authenticated = true;
        var calls = 0;
        var services = Services();
        services.AddSingleton<INotificationRefreshSource>(source);
        services.AddSingleton<IJSRuntime>(new NotificationsUiTransportTests.Browser());
        services.AddSingleton<AuthenticationStateProvider>(new AnonymousAuthentication());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((method, _) =>
        {
            Assert.Equal(nameof(INotificationsService.ActiveAsync), method.Name);
            calls++;
            var now = DateTimeOffset.UtcNow;
            return new NotificationUiSnapshot(new(now, null, authenticated ? [Notice()] : []), authenticated);
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        NotificationsHost? host = null;
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => host = value) }));
            Assert.Equal(0, source.Subscriptions);
            Assert.Equal(0, calls);
            await Call(host!, "OnAfterRenderAsync", true);
            await Call(host!, "OnAfterRenderAsync", false);
            Assert.Equal(1, source.Subscriptions);
            Assert.Equal([true], source.Activations);
            Assert.Equal(1, calls);
            Assert.Single(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
        });
        // Real transport callbacks arrive outside the circuit/render dispatcher.
        await Task.Run(() => source.Callback!(NotificationRefreshKind.Refresh));
        Assert.Equal(2, calls);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await Call(host!, "AuthenticationChanged", Task.FromResult(new AuthenticationState(
                new(new System.Security.Claims.ClaimsIdentity()))));
            Assert.Equal([true, false, true], source.Activations);
            Assert.Empty(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
            Assert.False(provider.GetRequiredService<NotificationUiState>().Authenticated);
            Assert.True((bool)Field(host!, "_awaitingAnonymous")!);
            // A still-authenticated cookie snapshot cannot resurrect content
            // after a provider logout. Normal snapshots (not probes) repair it.
            authenticated = false;
            await source.Callback!(NotificationRefreshKind.Refresh);
            Assert.False((bool)Field(host!, "_awaitingAnonymous")!);
            await host!.DisposeAsync();
            Assert.True(source.Disposed);
        });
        var before = calls;
        await Task.Run(() => source.Callback!(NotificationRefreshKind.Connected));
        Assert.Equal(before, calls);
    }

    [Fact]
    public async Task WasmNegotiationStallDoesNotDelayFirstBffSnapshot()
    {
        using var server = new TestServer(new WebHostBuilder().Configure(_ => { }));
        var negotiationEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new WasmNotificationRefreshSource(() => new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/notifications", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ =>
                    new StallingNegotiationHandler(server.CreateHandler(), negotiationEntered);
            }).Build());
        var snapshots = 0;
        var services = Services();
        services.AddSingleton<INotificationRefreshSource>(source);
        services.AddSingleton<IJSRuntime>(new NotificationsUiTransportTests.Browser());
        services.AddSingleton<AuthenticationStateProvider>(new AnonymousAuthentication());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((method, _) =>
        {
            Assert.Equal(nameof(INotificationsService.ActiveAsync), method.Name);
            Interlocked.Increment(ref snapshots);
            var now = DateTimeOffset.UtcNow;
            return new NotificationUiSnapshot(new(now, null, []), false);
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        NotificationsHost? host = null;
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => host = value) }));
            await Call(host!, "OnAfterRenderAsync", true);
        });

        await negotiationEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref snapshots));
        Assert.True((bool)Field(host!, "_hasSnapshot")!);
        await renderer.Dispatcher.InvokeAsync(async () => await host!.DisposeAsync());
    }

    [Theory]
    [InlineData(NotificationRefreshKind.Connected)]
    [InlineData(NotificationRefreshKind.TransportFailed)]
    public async Task FirstTransportEventOwnsExactlyOneSnapshotAndFailureDoesNotBlockContent(NotificationRefreshKind kind)
    {
        var source = new RecordingNotificationRefreshSource { ActivationKind = kind };
        var calls = 0;
        var services = Services();
        services.AddSingleton<INotificationRefreshSource>(source);
        services.AddSingleton<IJSRuntime>(new NotificationsUiTransportTests.Browser());
        services.AddSingleton<AuthenticationStateProvider>(new AnonymousAuthentication());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((_, _) =>
        {
            calls++;
            var now = DateTimeOffset.UtcNow;
            return new NotificationUiSnapshot(new(now, null, [Notice()]), true);
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            NotificationsHost? host = null;
            await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => host = value) }));
            await Call(host!, "OnAfterRenderAsync", true);
            Assert.Equal(1, calls);
            Assert.Single(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
            Assert.Equal(kind == NotificationRefreshKind.TransportFailed, Field(host!, "_transportFailed"));
            await source.Callback!(NotificationRefreshKind.Connected);
            Assert.Equal(2, calls);
            Assert.False((bool)Field(host!, "_transportFailed")!);
        });
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task HostAuthorizationFailureClearsPrivateSnapshotWithoutAnError(int status)
    {
        var rejected = false;
        var services = Services();
        services.AddSingleton<AuthenticationStateProvider>(new AnonymousAuthentication());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((_, _) =>
        {
            if (rejected) throw new NotificationUiException(status, "notifications.forbidden");
            var now = DateTimeOffset.UtcNow;
            return new NotificationUiSnapshot(new(now, null, [Notice()]), true);
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            NotificationsHost? host = null;
            var root = await renderer.RenderComponentAsync<Capture<NotificationsHost>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationsHost>)(value => host = value) }));
            await host!.Refresh();
            Assert.Single(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
            rejected = true;
            await host.Refresh();
            Assert.Empty(provider.GetRequiredService<ISnackbar>().ShownSnackbars);
            Assert.False(provider.GetRequiredService<NotificationUiState>().Authenticated);
            Assert.False((bool)Field(host, "_hasSnapshot")!);
            Assert.DoesNotContain("role=\"alert\"", root.ToHtmlString()); // Readers never see notification errors.
        });
    }

    [Fact]
    public async Task ProfileListsHiddenNoticesShowsAgainAndClearsOnLogout()
    {
        var hidden = Notice(hide: new(NotificationHideOption.Good, DateTimeOffset.UtcNow, null));
        var unhidden = new List<Guid>();
        var services = Services();
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((method, args) =>
        {
            switch (method.Name)
            {
                case nameof(INotificationsService.ActiveAsync): return Snapshot(true, unhidden.Count == 0 ? hidden : hidden with { Hide = null }, Notice() with { Id = Guid.NewGuid() });
                case nameof(INotificationsService.UnhideAsync): unhidden.Add((Guid)args[0]!); return Task.CompletedTask;
                default: throw new NotSupportedException(method.Name);
            }
        }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            NotificationDismissals? component = null;
            var root = await renderer.RenderComponentAsync<Capture<NotificationDismissals>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationDismissals>)(value => component = value) }));
            await Call(component!, "Load"); Rerender(component!);
            Assert.Single((IReadOnlyList<NotificationDTO>)Field(component!, "_items")!);
            Assert.Contains("Hide permanently", root.ToHtmlString());
            await Call(component!, "Restore", hidden); Rerender(component!);
            Assert.Equal([hidden.Id], unhidden);
            Assert.Empty((IReadOnlyList<NotificationDTO>)Field(component!, "_items")!);

            await Call(component!, "Load"); Rerender(component!);
            provider.GetRequiredService<NotificationUiState>().SetAuthenticated(false);
            Rerender(component!);
            Assert.DoesNotContain("English", root.ToHtmlString());
        });
    }

    [Fact]
    public async Task ProfileListIsBlockedWhenLoggedOut()
    {
        var serviceCalls = new List<string>();
        var services = Services();
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<INotificationsService>((method, _) =>
        {
            serviceCalls.Add(method.Name);
            throw new InvalidOperationException($"Unexpected request: {method.Name}");
        }));
        await using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<NotificationUiState>().SetAuthenticated(false);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            NotificationDismissals? component = null;
            await renderer.RenderComponentAsync<Capture<NotificationDismissals>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Captured"] = (Action<NotificationDismissals>)(value => component = value) }));
            await Call(component!, "Load");
            await Call(component!, "Restore", Notice());
            Assert.Empty(serviceCalls);
            Assert.Equal("SignInRequired", Field(component!, "_error"));
        });
    }

    [Fact]
    public void EditorKeepsExactRecipientAndStart()
    {
        var editor = new VeloTime.WebUI.Mud.Client.Pages.Admin.Notifications();
        typeof(PresentationComponentBase).GetProperty(nameof(PresentationComponentBase.Display))!.SetValue(editor, DisplayTestRendering.Utc);
        Invoke(editor, "New");
        Assert.Equal(NotificationSeverity.Info, Field(editor, "_severity"));
        var notice = Notice();
        Invoke(editor, "Edit", new NotificationAdministrationDTO(notice.Id, 9, notice.Content, notice.Severity,
            new(NotificationAudienceKind.User, RecipientIssuer: "https://Exact.invalid/", RecipientSubject: "Subject "),
            notice.StartsAtUtc, notice.EndsAtUtc, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        Assert.Equal(NotificationSeverity.Warning, Field(editor, "_severity"));
        Assert.Equal("https://Exact.invalid/", Field(editor, "_issuer"));
        Assert.Equal("Subject ", Field(editor, "_subject"));
        Assert.Equal(notice.StartsAtUtc, ((ZonedInstantDraft)Field(editor, "_start")!).Resolve(DisplayTestRendering.Utc));
    }

    private static object? Field(object component, string name) =>
        component.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(component);
    private static object? Invoke(object component, string name, params object[] args) =>
        component.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(component, args);

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging(); services.AddMudServices();
        services.AddLocalization(o => o.ResourcesPath = "Resources");
        services.AddSingleton<NotificationUiState>();
        services.AddSingleton<INotificationRefreshSource, RecordingNotificationRefreshSource>();
        services.AddSingleton<NavigationManager>(new TestNavigation());
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IJSRuntime>((_, _) => null));
        return services;
    }
    private static Task Call(object component, string method, params object[] args) =>
        (Task)component.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(component, args)!;
    private static void Rerender(ComponentBase component) =>
        typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(component, null);
    private sealed class AnonymousAuthentication : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new(new System.Security.Claims.ClaimsIdentity())));
    }
    private sealed class StallingNegotiationHandler(HttpMessageHandler inner,
        TaskCompletionSource negotiationEntered) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/negotiate", StringComparison.Ordinal))
            {
                negotiationEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://ui.invalid/", "https://ui.invalid/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
    public sealed class Capture<T> : ComponentBase where T : IComponent
    {
        [Parameter] public Action<T>? Captured { get; set; }
        [Parameter] public Dictionary<string, object?> Parameters { get; set; } = [];
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<T>(0);
            builder.AddMultipleAttributes(1, Parameters.Select(p => new KeyValuePair<string, object>(p.Key, p.Value!)));
            builder.AddComponentReferenceCapture(2, value => Captured?.Invoke((T)value));
            builder.CloseComponent();
        }
    }
}
