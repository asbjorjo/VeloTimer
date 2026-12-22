using System.Globalization;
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

    [Theory]
    [InlineData("https://velotime.test/?facilityId=8b7c1d8e-0000-4000-8000-000000000001", true)]
    [InlineData("https://velotime.test/hall-of-fame?tab=laps&facilityId=8b7c1d8e-0000-4000-8000-000000000001", true)]
    [InlineData("https://velotime.test/results/8b7c1d8e-0000-4000-8000-000000000001/0f000000-0000-4000-8000-000000000200", true)]
    [InlineData("https://velotime.test/?facilityId=all", false)]
    [InlineData("https://velotime.test/", false)]
    [InlineData("https://velotime.test/results", false)]
    [InlineData("https://velotime.test/sessions/8b7c1d8e-0000-4000-8000-000000000001", false)]
    public void ThePageFacilityComesFromTheUrl(string uri, bool facility) =>
        Assert.Equal(facility ? Guid.Parse("8b7c1d8e-0000-4000-8000-000000000001") : null, NotificationPageFacility.From(uri));

    [Fact]
    public async Task AnotherPageFacilityReadsTheListAgainWithoutTheETag()
    {
        var service = new FakeNotices { Default = () => new(List(), "\"etag\"") };
        var state = State(service);
        var facility = Guid.NewGuid();
        Assert.True(state.SetPageFacility(facility));
        await state.RefreshAsync();
        await state.RefreshAsync();
        Assert.False(state.SetPageFacility(facility));
        Assert.True(state.SetPageFacility(null));
        await state.RefreshAsync();

        Assert.Equal([facility, facility, null], service.Facilities);
        Assert.Equal([null, "\"etag\"", null], service.ETags);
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
    public async Task SeenNoticesHideAtOnceButStayOnScreenUntilTheReaderMovesOn()
    {
        var info = Notice(NotificationSeverity.Info);
        var warning = Notice(NotificationSeverity.Warning);
        var error = Notice(NotificationSeverity.Error);
        var service = new FakeNotices();
        var state = State(service);
        state.Seed(List(info, warning, error));

        await state.MarkSeenAsync(state.Current());

        // Saved at once (warnings for a day), so the next page load no longer shows them.
        Assert.Equal([(error.Id, NotificationHideOption.Session), (warning.Id, NotificationHideOption.Day), (info.Id, NotificationHideOption.Good)],
            service.Hides);
        Assert.NotNull(state.Items.Single(n => n.Id == warning.Id).Hide!.HiddenUntilUtc);
        Assert.All(state.Items, item => Assert.NotNull(item.Hide));
        // Still on screen while being read.
        Assert.Equal(3, state.UnhiddenCount());
        Assert.Equal([error.Id, warning.Id], state.BannerNotices().Select(n => n.Id));
        Assert.False(state.ShowsAsHidden(state.Items.Single(n => n.Id == info.Id), state.Now));

        var changes = 0;
        state.Changed += () => changes++;
        state.SettleSeen();

        Assert.Equal(1, changes);
        Assert.Equal(0, state.UnhiddenCount());
        Assert.Empty(state.BannerNotices());
        Assert.True(state.ShowsAsHidden(state.Items.Single(n => n.Id == info.Id), state.Now));
    }

    [Fact]
    public async Task SeeingANoticeTwiceOrAfterItWasHiddenSavesNothingMore()
    {
        var seen = Notice(NotificationSeverity.Warning);
        var hidden = Notice(NotificationSeverity.Warning, new(NotificationHideOption.Day, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(3)));
        var later = Notice(NotificationSeverity.Warning, starts: DateTimeOffset.UtcNow.AddHours(1));
        var service = new FakeNotices();
        var state = State(service);
        state.Seed(List(seen, hidden, later));

        await state.MarkSeenAsync([seen, hidden, later]);
        await state.MarkSeenAsync([seen]);
        state.SettleSeen();
        await state.MarkSeenAsync([seen]);

        Assert.Equal([(seen.Id, NotificationHideOption.Day)], service.Hides);
        Assert.Equal(NotificationHideOption.Day, state.Items.Single(n => n.Id == hidden.Id).Hide!.Option);
    }

    [Fact]
    public async Task ANoticeShownAgainIsNotHiddenAutomaticallyAgain()
    {
        var notice = Notice(NotificationSeverity.Info);
        var service = new FakeNotices();
        var state = State(service);
        state.Seed(List(notice));

        await state.MarkSeenAsync([notice]);
        state.SettleSeen();
        await state.UnhideAsync(notice);
        await state.MarkSeenAsync(state.Current());
        state.SettleSeen();

        Assert.Single(service.Hides);
        Assert.Equal(1, state.UnhiddenCount());
    }

    [Fact]
    public async Task HidingASeenNoticeByHandTakesItOffScreenAtOnce()
    {
        var notice = Notice(NotificationSeverity.Warning);
        var service = new FakeNotices();
        var state = State(service);
        state.Seed(List(notice));

        await state.MarkSeenAsync([notice]);
        await state.HideAsync(notice, NotificationHideOption.Day);

        Assert.Empty(state.BannerNotices());
        Assert.Equal(NotificationHideOption.Day, Assert.Single(state.Items).Hide!.Option);
    }

    [Fact]
    public async Task ARefreshDuringReadingKeepsASeenNoticeOnScreen()
    {
        var notice = Notice(NotificationSeverity.Warning);
        var service = new FakeNotices();
        service.Reads.Enqueue(() => new(List(notice with { Hide = new(NotificationHideOption.Good, DateTimeOffset.UtcNow, null) }), null));
        var state = State(service);
        state.Seed(List(notice));

        await state.MarkSeenAsync([notice]);
        await state.RefreshAsync();

        Assert.Single(state.BannerNotices());
        state.SettleSeen();
        Assert.Empty(state.BannerNotices());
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
    [InlineData("en", NotificationSeverity.Warning, true, "Don&#x27;t show again")]
    [InlineData("en", NotificationSeverity.Warning, false, "Hide until I close the browser")]
    [InlineData("en", NotificationSeverity.Error, true, "Hide until I close the browser")]
    [InlineData("nb-NO", NotificationSeverity.Warning, true, "Ikke vis igjen")]
    public async Task BannerShowsTheMostSevereNoticeAsPlainTextWithItsHideOption(string culture, NotificationSeverity severity, bool signedIn, string close)
    {
        var top = Notice(severity, title: "Top <script>");
        var html = await Render<NotificationBanner>(culture, List(Notice(NotificationSeverity.Info), top), signedIn: signedIn);

        Assert.Contains("Top &lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains($"aria-label=\"{close}\"", html);
        Assert.Contains(culture == "en" ? "1 more" : "1 til", html);
        Assert.Contains(severity == NotificationSeverity.Error ? "role=\"alert\"" : "role=\"status\"", html);
    }

    [Fact]
    public async Task FacilityNoticesShowTheFacilityNameInTheBanner()
    {
        var html = await Render<NotificationBanner>("en",
            List(Notice(NotificationSeverity.Warning) with { FacilityId = Guid.NewGuid(), FacilityName = "Sola <Arena>" }));
        Assert.Contains("<span class=\"vt-banner-facility\">Sola &lt;Arena&gt;</span>", html);
    }

    [Fact]
    public async Task BannerIsEmptyForInfoAndHiddenNotices()
    {
        var html = await Render<NotificationBanner>("en", List(Notice(NotificationSeverity.Info),
            Notice(NotificationSeverity.Error, new(NotificationHideOption.Session, DateTimeOffset.UtcNow, null))));
        Assert.DoesNotContain("vt-banner", html);
    }

    [Fact]
    public async Task APrerenderedBannerIsNotCountedAsSeen()
    {
        var service = new FakeNotices();
        var html = await Render<NotificationBanner>("en", List(Notice(NotificationSeverity.Warning)), service);
        Assert.Contains("vt-banner", html);
        Assert.Empty(service.Hides);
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
        Assert.Equal(NotificationSeverity.Info, NotificationDraft.New(DateTimeOffset.UtcNow, DisplayTestRendering.Utc).Severity);
        var notice = Notice();
        var draft = NotificationDraft.From(new NotificationAdministrationDTO(notice.Id, 9, notice.Content, notice.Severity,
            new(NotificationAudienceKind.User, RecipientIssuer: "https://Exact.invalid/", RecipientSubject: "Subject "),
            notice.StartsAtUtc, notice.EndsAtUtc, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), DisplayTestRendering.Utc);

        var request = draft.Build(DisplayTestRendering.Utc).Request!;

        Assert.Equal(NotificationSeverity.Warning, request.Severity);
        Assert.Equal(new NotificationAudienceDTO(NotificationAudienceKind.User, null, "https://Exact.invalid/", "Subject "), request.Audience);
        Assert.Equal(notice.StartsAtUtc, request.StartsAtUtc);
    }

    [Fact]
    public void EditorChecksFieldsLikeTheApi()
    {
        var draft = NotificationDraft.New(DateTimeOffset.UtcNow, DisplayTestRendering.Utc);
        draft.EnglishTitle = new string('x', NotificationLimits.MaximumTitleLength + 1);
        draft.Audience = NotificationAudienceKind.Role;
        draft.Role = " ";
        draft.HasEnd = true;
        draft.End = draft.Start;

        var result = draft.Build(DisplayTestRendering.Utc);

        Assert.Null(result.Request);
        Assert.Equal([NotificationRules.TooLong], result.Errors["content.english.title"]);
        Assert.Equal([NotificationRules.Required], result.Errors["content.norwegianBokmal.body"]);
        Assert.Equal([NotificationRules.Required], result.Errors["audience.role"]);
        Assert.Equal([NotificationRules.EndBeforeStart], result.Errors["endsAtUtc"]);
        Assert.DoesNotContain("audience.recipientIssuer", result.Errors.Keys);
    }

    [Fact]
    public void EditorSendsOnlyTheChosenAudienceFields()
    {
        var draft = NotificationDraft.New(DateTimeOffset.UtcNow, DisplayTestRendering.Utc);
        draft.EnglishTitle = draft.EnglishBody = draft.NorwegianTitle = draft.NorwegianBody = "x";
        draft.Audience = NotificationAudienceKind.User;
        draft.Issuer = "issuer";
        draft.Subject = "subject";
        var before = draft.Signature;
        draft.Audience = NotificationAudienceKind.Everyone;

        var request = draft.Build(DisplayTestRendering.Utc).Request!;

        Assert.Equal(new NotificationAudienceDTO(NotificationAudienceKind.Everyone), request.Audience);
        Assert.NotEqual(before, draft.Signature);
    }

    [Theory]
    [InlineData(NotificationSeverity.Info, "Info notices show in the bell only.")]
    [InlineData(NotificationSeverity.Error, "Hide until I close the browser")]
    public async Task PreviewShowsWhatReadersSee(NotificationSeverity severity, string expected)
    {
        var notice = Notice(severity, title: "Track closed");
        var html = await Render<NotificationPreview>("en", null, parameters: new Dictionary<string, object?>
        {
            [nameof(NotificationPreview.Content)] = notice.Content,
            [nameof(NotificationPreview.Severity)] = severity
        });
        Assert.Contains("Track closed", html);
        Assert.Contains(expected, html);
        Assert.Contains("data-preview=\"bell\"", html);
        Assert.Equal(severity != NotificationSeverity.Info, html.Contains("data-preview=\"banner\""));
    }

    private static async Task<string> Render<T>(string culture, ActiveNotificationsDTO? seed, FakeNotices? service = null,
        IDictionary<string, object?>? parameters = null, bool signedIn = false) where T : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging(); services.AddMudServices(); services.AddTestAdminFacilityChoice();
        services.AddLocalization(o => o.ResourcesPath = "Resources");
        services.AddSingleton<INotificationsService>(service ?? new FakeNotices());
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<NotificationsState>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(provider => new ComponentStatePersistenceManager(
            provider.GetRequiredService<ILogger<ComponentStatePersistenceManager>>()).State);
        services.AddSingleton<IJSRuntime, NoJs>();
        if (signedIn) services.AddTestAuthenticationState(TestAccessRendering.PlatformAdministrator());
        await using var provider = services.BuildServiceProvider();
        if (seed is not null) provider.GetRequiredService<NotificationsState>().Seed(seed);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            return (await renderer.RenderComponentAsync<WithPopovers<T>>(ParameterView.FromDictionary(new Dictionary<string, object?>
                { [nameof(WithPopovers<T>.Values)] = parameters }))).ToHtmlString();
        });
    }


    /// <summary>Like the layout: the popover provider renders before the components that use it.</summary>
    public sealed class WithPopovers<T> : ComponentBase where T : IComponent
    {
        [Parameter] public IDictionary<string, object?>? Values { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudBlazor.MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<T>(1);
            foreach (var (name, value) in Values ?? new Dictionary<string, object?>()) builder.AddComponentParameter(2, name, value);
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

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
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

        /// <summary>The page facility of each read.</summary>
        public List<Guid?> Facilities { get; } = [];

        public async Task<NotificationsRead> ActiveAsync(string? etag, CancellationToken ct, Guid? facilityId = null)
        {
            ETags.Add(etag);
            Facilities.Add(facilityId);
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

        /// <summary>The admin list; saves bump the version and a stale version is a conflict, like the API.</summary>
        public List<NotificationAdministrationDTO> Admin { get; } = [];

        public Task<IReadOnlyList<NotificationAdministrationDTO>> AdministrationAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NotificationAdministrationDTO>>(Admin.ToList());

        public Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Find(id));

        public Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct)
        {
            var now = DateTimeOffset.UtcNow;
            var created = new NotificationAdministrationDTO(Guid.NewGuid(), 1, request.Content, request.Severity, request.Audience,
                request.StartsAtUtc, request.EndsAtUtc, now, now);
            Admin.Add(created);
            return Task.FromResult(created);
        }

        public Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct) =>
            Task.FromResult(Replace(id, request.ExpectedVersion, old => old with
            {
                Content = request.Content, Severity = request.Severity, Audience = request.Audience,
                StartsAtUtc = request.StartsAtUtc, EndsAtUtc = request.EndsAtUtc
            }));

        public Task<NotificationAdministrationDTO> EndAsync(Guid id, long version, CancellationToken ct) =>
            Task.FromResult(Replace(id, version, old => old with { EndsAtUtc = DateTimeOffset.UtcNow }));

        private NotificationAdministrationDTO Find(Guid id) =>
            Admin.FirstOrDefault(n => n.Id == id) ?? throw new NotificationUiException(404, NotificationErrorCodes.NotFound);

        private NotificationAdministrationDTO Replace(Guid id, long expected, Func<NotificationAdministrationDTO, NotificationAdministrationDTO> change)
        {
            var old = Find(id);
            if (old.Version != expected) throw new NotificationUiException(409, NotificationErrorCodes.VersionConflict);
            var updated = change(old) with { Version = old.Version + 1, UpdatedAtUtc = DateTimeOffset.UtcNow };
            Admin[Admin.IndexOf(old)] = updated;
            return updated;
        }
    }
}
