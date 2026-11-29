using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Infrastructure;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor.Services;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class NotificationsRenderingTests
{
    private static int _ids;

    private static NotificationDTO Notice(NotificationSeverity severity = NotificationSeverity.Warning,
        NotificationHideDTO? hide = null, DateTimeOffset? starts = null, string title = "English <script>") =>
        new(Guid.Parse($"10000000-0000-0000-0000-{Interlocked.Increment(ref _ids):D12}"), 1,
            new(new(title, "<b>plain text</b>"), new("Norsk " + title, "<b>ren tekst</b>")),
            severity, starts ?? DateTimeOffset.UtcNow.AddHours(-1), null, hide);

    private static ActiveNotificationsDTO List(params NotificationDTO[] items) => new(DateTimeOffset.UtcNow, null, items);

    private static NotificationsState State(INotificationsService service) =>
        new(service, NullLogger<NotificationsState>.Instance, TimeProvider.System) { SaveRetryDelays = [TimeSpan.Zero, TimeSpan.Zero] };

    [Fact]
    public void StateOrdersBySeverityAndPicksTheBanner()
    {
        var info = Notice(NotificationSeverity.Info);
        var warning = Notice(NotificationSeverity.Warning);
        var hiddenError = Notice(NotificationSeverity.Error, new(NotificationHideOption.Session, DateTimeOffset.UtcNow, null));
        var later = Notice(NotificationSeverity.Error, starts: DateTimeOffset.UtcNow.AddHours(1));
        var expired = Notice(NotificationSeverity.Error,
            new(NotificationHideOption.Day, DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1)));
        var state = State(new FakeNotices());

        state.Seed(List(info, warning, hiddenError, later, expired));

        Assert.Equal([expired.Id, hiddenError.Id, warning.Id, info.Id], state.Current().Select(n => n.Id));
        Assert.Equal(3, state.UnhiddenCount());
        Assert.Equal([expired.Id, warning.Id], state.BannerNotices().Select(n => n.Id));
    }

    [Fact]
    public void VisibilityFollowsTheServerClock()
    {
        var state = State(new FakeNotices());
        var starts = DateTimeOffset.UtcNow.AddMinutes(30);
        state.Seed(new(DateTimeOffset.UtcNow.AddHours(1), null, [Notice(starts: starts)]));
        Assert.Single(state.Current());
    }

    [Fact]
    public async Task HideIsImmediateAndRetriesQuietly()
    {
        var notice = Notice(NotificationSeverity.Warning);
        var service = new FakeNotices { HideFailures = 2 };
        var state = State(service);
        state.Seed(List(notice));
        var changes = 0;
        state.Changed += () => changes++;

        var save = state.HideAsync(notice, NotificationHideOption.Day);
        Assert.Empty(state.BannerNotices());
        Assert.Equal(1, changes);
        await save;

        Assert.Equal(3, service.Hides.Count);
        Assert.All(service.Hides, hide => Assert.Equal((notice.Id, NotificationHideOption.Day), hide));
        var hide = Assert.Single(state.Items).Hide!;
        Assert.Equal(NotificationHideOption.Day, hide.Option);
        Assert.NotNull(hide.HiddenUntilUtc);
    }

    [Fact]
    public async Task AHideThatNeverSavesStaysHiddenWithoutAnError()
    {
        var notice = Notice(NotificationSeverity.Info);
        var service = new FakeNotices { HideFailures = int.MaxValue };
        var state = State(service);
        state.Seed(List(notice));

        await state.HideAsync(notice, NotificationHideOption.Good);

        Assert.Equal(3, service.Hides.Count);
        Assert.Equal(0, state.UnhiddenCount());
    }

    [Fact]
    public async Task ShowAgainUnhidesAndSaves()
    {
        var notice = Notice(NotificationSeverity.Info, new(NotificationHideOption.Good, DateTimeOffset.UtcNow, null));
        var service = new FakeNotices();
        var state = State(service);
        state.Seed(List(notice));

        await state.UnhideAsync(notice);

        Assert.Equal([notice.Id], service.Unhides);
        Assert.Equal(1, state.UnhiddenCount());
    }

    [Fact]
    public async Task AFailedRefreshKeepsTheLastGoodList()
    {
        var notice = Notice();
        var service = new FakeNotices();
        service.Reads.Enqueue(() => throw new HttpRequestException("down"));
        var state = State(service);
        state.Seed(List(notice));

        Assert.False(await state.RefreshAsync());
        Assert.Equal(notice.Id, Assert.Single(state.Items).Id);
    }

    [Fact]
    public async Task RefreshSendsTheETagAndKeepsTheListWhenUnchanged()
    {
        var notice = Notice();
        var service = new FakeNotices();
        service.Reads.Enqueue(() => new(List(notice), "\"one\""));
        service.Reads.Enqueue(() => new(null, "\"one\""));
        var state = State(service);

        Assert.True(await state.RefreshAsync());
        Assert.True(await state.RefreshAsync());

        Assert.Equal([null, "\"one\""], service.ETags);
        Assert.Equal(notice.Id, Assert.Single(state.Items).Id);
    }

    [Fact]
    public async Task ACircuitRefreshKeepsHidesOnlyTheBrowserKnows()
    {
        var hidden = Notice(NotificationSeverity.Error, new(NotificationHideOption.Session, DateTimeOffset.UtcNow, null));
        var service = new FakeNotices();
        service.Reads.Enqueue(() => new(List(hidden with { Hide = null }), null, IncludesBrowserHides: false));
        service.Reads.Enqueue(() => new(List(hidden with { Hide = null }), null, IncludesBrowserHides: true));
        var state = State(service);
        state.Seed(List(hidden));

        await state.RefreshAsync();
        Assert.Equal(0, state.UnhiddenCount());

        await state.RefreshAsync();
        Assert.Equal(1, state.UnhiddenCount());
    }

    [Fact]
    public async Task TabFocusRefreshesSoon()
    {
        var service = new FakeNotices();
        var refreshed = new TaskCompletionSource();
        service.Reads.Enqueue(() => { refreshed.TrySetResult(); return new(List(), null); });
        await using var state = State(service);
        state.Seed(List());
        state.Start();

        state.RefreshSoon();

        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("en", NotificationSeverity.Warning, "Don&#x27;t show again")]
    [InlineData("en", NotificationSeverity.Error, "Hide until I close the browser")]
    [InlineData("nb-NO", NotificationSeverity.Warning, "Ikke vis igjen")]
    public async Task BannerShowsTheMostSevereNoticeAsPlainTextWithItsHideOption(string culture, NotificationSeverity severity, string close)
    {
        var top = Notice(severity, title: "Top <script>");
        var html = await Render<NotificationBanner>(culture, List(Notice(NotificationSeverity.Info), top));

        Assert.Contains("Top &lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains($"aria-label=\"{close}\"", html);
        Assert.Contains(culture == "en" ? "1 more" : "1 til", html);
        Assert.Contains(severity == NotificationSeverity.Error ? "role=\"alert\"" : "role=\"status\"", html);
    }

    [Fact]
    public async Task BannerIsEmptyForInfoAndHiddenNotices()
    {
        var html = await Render<NotificationBanner>("en", List(Notice(NotificationSeverity.Info),
            Notice(NotificationSeverity.Error, new(NotificationHideOption.Session, DateTimeOffset.UtcNow, null))));
        Assert.DoesNotContain("vt-banner", html);
    }

    [Fact]
    public async Task BellBadgeCountsActiveUnhiddenNotices()
    {
        var html = await Render<NotificationBell>("en", List(Notice(NotificationSeverity.Info), Notice(),
            Notice(hide: new(NotificationHideOption.Good, DateTimeOffset.UtcNow, null)),
            Notice(starts: DateTimeOffset.UtcNow.AddHours(2))));
        Assert.Contains("aria-label=\"Notifications, 2 new\"", html);
    }

    [Fact]
    public async Task PrerenderLoadsNoticesIntoTheFirstPaint()
    {
        var service = new FakeNotices();
        service.Reads.Enqueue(() => new(List(Notice(NotificationSeverity.Error, title: "Track closed")), null));
        var html = await Render<Shell>("en", null, service);
        Assert.Contains("Track closed", html);
        Assert.Single(service.ETags);
    }

    [Fact]
    public async Task ASlowListDoesNotHoldUpPrerender()
    {
        var service = new FakeNotices { Stall = true };
        var started = DateTimeOffset.UtcNow;
        var html = await Render<Shell>("en", null, service);
        Assert.DoesNotContain("vt-banner", html);
        Assert.InRange(DateTimeOffset.UtcNow - started, TimeSpan.Zero, TimeSpan.FromSeconds(15));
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

    private static async Task<string> Render<T>(string culture, ActiveNotificationsDTO? seed, FakeNotices? service = null) where T : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging(); services.AddMudServices();
        services.AddLocalization(o => o.ResourcesPath = "Resources");
        services.AddSingleton<INotificationsService>(service ?? new FakeNotices());
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<NotificationsState>();
        services.AddSingleton(provider => new ComponentStatePersistenceManager(
            provider.GetRequiredService<ILogger<ComponentStatePersistenceManager>>()).State);
        services.AddSingleton<IJSRuntime, NoJs>();
        await using var provider = services.BuildServiceProvider();
        if (seed is not null) provider.GetRequiredService<NotificationsState>().Seed(seed);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            return (await renderer.RenderComponentAsync<WithPopovers<T>>()).ToHtmlString();
        });
    }

    private static object? Field(object component, string name) =>
        component.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(component);
    private static object? Invoke(object component, string name, params object[] args) =>
        component.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(component, args);

    /// <summary>Like the layout: the popover provider renders before the components that use it.</summary>
    public sealed class WithPopovers<T> : ComponentBase where T : IComponent
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudBlazor.MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<T>(1);
            builder.CloseComponent();
        }
    }

    /// <summary>The layout's notification parts in prerender order.</summary>
    public sealed class Shell : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<NotificationsLoader>(0);
            builder.CloseComponent();
            builder.OpenComponent<NotificationBanner>(1);
            builder.CloseComponent();
        }
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);
    }

    internal sealed class FakeNotices : INotificationsService
    {
        public Queue<Func<NotificationsRead>> Reads { get; } = [];
        public List<string?> ETags { get; } = [];
        public List<(Guid, NotificationHideOption)> Hides { get; } = [];
        public List<Guid> Unhides { get; } = [];
        public int HideFailures { get; set; }
        public bool Stall { get; set; }
        /// <summary>Answers reads once <see cref="Reads"/> is empty.</summary>
        public Func<NotificationsRead>? Default { get; set; }

        public async Task<NotificationsRead> ActiveAsync(string? etag, CancellationToken ct)
        {
            ETags.Add(etag);
            if (Stall) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Reads.Count > 0 ? Reads.Dequeue()() : Default?.Invoke() ?? new(List(), null);
        }

        public Task HideAsync(Guid id, NotificationHideOption option, CancellationToken ct)
        {
            Hides.Add((id, option));
            return Hides.Count <= HideFailures ? Task.FromException(new HttpRequestException("down")) : Task.CompletedTask;
        }

        public Task UnhideAsync(Guid id, CancellationToken ct)
        {
            Unhides.Add(id);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<NotificationAdministrationDTO>> AdministrationAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<NotificationAdministrationDTO> EndAsync(Guid id, long version, CancellationToken ct) => throw new NotSupportedException();
    }
}
