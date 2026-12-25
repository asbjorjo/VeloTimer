using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Pages.Admin;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using Api = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task ManualDecisionReviewBrowserBffRoundtripsFiltersAndResolution()
    {
        var review = ManualDecisionReviewTests.Review();
        var request = new GetManualDecisionReviewsRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            review.TimeStart, review.TimeEnd, "2026-11-17T08:00:00.0000000Z|" + review.Id, 17);
        var resolution = new ResolveManualDecisionReviewRequest(ManualDecisionReviewResolution.Reapplied, review.CurrentEntry!.Id);
        var administration = PlatformServiceTests.TestProxy.Create<IStatisticsAdministrationService>((method, args) =>
        {
            if (method.Name == nameof(IStatisticsAdministrationService.ListManualDecisionReviewsAsync))
            {
                Assert.Equal(request, args[0]);
                return new ManualDecisionReviewsPageDTO([review], "next");
            }
            Assert.Equal(nameof(IStatisticsAdministrationService.ResolveManualDecisionReviewAsync), method.Name);
            Assert.Equal((review.Id, resolution), ((Guid)args[0]!, (ResolveManualDecisionReviewRequest)args[1]!));
            return null;
        });
        await using var app = await CreateAppAsync(administration: administration);
        using var client = CreateClient(app);
        await client.GetAsync(FacilityModeratorSignIn);
        var browser = new StatisticsAdministrationHttpService(client);
        var page = await browser.ListManualDecisionReviewsAsync(request);
        Assert.Equal(review, Assert.Single(page.Items));
        Assert.Equal("next", page.Next);
        await browser.ResolveManualDecisionReviewAsync(review.Id, resolution);
        Assert.Equal(2, ((PlatformServiceTests.TestProxy)(object)administration).Calls.Count);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("timing-admin")]
    public async Task ManualDecisionReviewBffRejectsOtherRoles(string role)
    {
        var administration = PlatformServiceTests.TestProxy.Create<IStatisticsAdministrationService>((_, _) => throw new InvalidOperationException("must not call"));
        await using var app = await CreateAppAsync(administration: administration);
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role={role}");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("api/admin/statistics/entries/reviews")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"api/admin/statistics/entries/reviews/{Guid.NewGuid()}/resolution",
            new ResolveManualDecisionReviewRequest(ManualDecisionReviewResolution.Dismissed))).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)administration).Calls);
    }
}

/// <summary>Manual decision reviews on the Statistics entries page (docs/replay-safe-statistics-plan.md §5.4).</summary>
public sealed class ManualDecisionReviewTests
{
    [Fact]
    public async Task ServerAdapterMapsReviewsAndResolutionsForModeratorsOnly()
    {
        var expected = Review();
        var entry = expected.CurrentEntry!;
        var request = new GetManualDecisionReviewsRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            expected.TimeStart, expected.TimeEnd, "cursor", 17);
        var calls = 0;
        var client = PlatformServiceTests.TestProxy.Create<Api.IStatisticsClient>((method, args) =>
        {
            calls++;
            if (method.Name == "ListManualDecisionReviewsAsync")
            {
                Assert.Equal([request.FacilityId, request.StatisticsItemId, request.StatisticsItemConfigId, request.TransponderId,
                    request.From, request.To, "cursor", 17], args[..8]);
                Api.ManualDecisionReviewDTO Row() => new()
                {
                    Id = expected.Id, Outcome = (int)expected.Outcome, EntryId = expected.EntryId, StatisticsItemId = expected.StatisticsItemId,
                    StatisticsItemName = expected.StatisticsItemName, StatisticsItemConfigId = expected.StatisticsItemConfigId,
                    StatisticsItemConfigType = (int?)expected.StatisticsItemConfigType, FacilityId = expected.FacilityId,
                    TransponderId = expected.TransponderId, TimeStart = expected.TimeStart, TimeEnd = expected.TimeEnd,
                    Duration = expected.Duration.ToString("c", CultureInfo.InvariantCulture), DistanceMetres = expected.DistanceMetres,
                    ChangedByUserId = expected.ChangedByUserId, ChangedAtUtc = expected.ChangedAtUtc, Note = expected.Note,
                    CreatedAtUtc = expected.CreatedAtUtc,
                    CurrentEntry = new()
                    {
                        Id = entry.Id, FacilityId = entry.FacilityId, TimeStart = entry.TimeStart, TimeEnd = entry.TimeEnd,
                        Duration = entry.Duration.ToString("c", CultureInfo.InvariantCulture), DistanceMetres = entry.DistanceMetres,
                        IsValid = entry.IsValid, InvalidReason = (int?)entry.InvalidReason
                    }
                };
                var bare = Row();
                (bare.StatisticsItemId, bare.StatisticsItemName, bare.StatisticsItemConfigId, bare.StatisticsItemConfigType, bare.CurrentEntry) = (null, null, null, null, null);
                return new Api.ManualDecisionReviewsPageDTO { Items = [Row(), bare], Next = "next" };
            }
            Assert.Equal("ResolveManualDecisionReviewAsync", method.Name);
            var body = Assert.IsType<Api.ResolveManualDecisionReviewRequest>(args[1]);
            Assert.Equal((expected.Id, 1, entry.Id), ((Guid)args[0]!, body.Resolution, body.EntryId));
            return null;
        });
        using var cache = new WebUiCacheTestHost(client);
        var service = cache.StatisticsAdministration(client);

        var page = await service.ListManualDecisionReviewsAsync(request);
        Assert.Equal([expected, expected with { StatisticsItemId = null, StatisticsItemName = null, StatisticsItemConfigId = null,
            StatisticsItemConfigType = null, CurrentEntry = null }], page.Items);
        Assert.Equal("next", page.Next);
        await service.ResolveManualDecisionReviewAsync(expected.Id, new(ManualDecisionReviewResolution.Reapplied, entry.Id));
        Assert.Equal(2, calls);
        cache.Authentication.User = WebUiCacheTestHost.Principal(admin: false);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.ListManualDecisionReviewsAsync(request));
        await Assert.ThrowsAsync<HttpRequestException>(() => service.ResolveManualDecisionReviewAsync(expected.Id, new(ManualDecisionReviewResolution.Dismissed)));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("en-US", "Manual decisions to review", "9.412 · 250 m", "Result changed")]
    [InlineData("nb-NO", "Manuelle avgjørelser til gjennomgang", "9,412 · 250 m", "Resultatet er endret")]
    public async Task ShowsTheMarkedResultTheResultNowAndTheDecisionWithoutIds(string locale, string title, string measurement, string outcome)
    {
        var review = Review() with { Note = "<script>fault</script>" };
        await using var test = new Harness(locale, _ => new([review], null));
        var html = await test.Render();
        var text = WebUtility.HtmlDecode(html);
        Assert.Contains(title, text);
        Assert.Contains(measurement, text);
        Assert.Contains(outcome, text);
        Assert.Contains("Red bike", text);
        Assert.Contains("Ada Admin", text);
        Assert.Contains("Test arena", text);
        Assert.Contains("<script>fault</script>", text);
        Assert.DoesNotContain("<script>fault</script>", html);
        foreach (var id in new[] { review.Id, review.EntryId, review.TransponderId, review.ChangedByUserId!.Value, review.CurrentEntry!.Id, review.FacilityId })
            Assert.DoesNotContain(id.ToString(), html);
    }

    [Fact]
    public async Task ShowsNothingWithoutReviews()
    {
        await using var test = new Harness("en-US", _ => new([], null));
        Assert.DoesNotContain("manual-decision-reviews", await test.Render());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DismissingAsksFirst(bool confirmed)
    {
        var review = Review();
        await using var test = new Harness("en-US", _ => new([review], null)) { Confirm = confirmed };
        await test.Render("manual-review-dismiss");
        if (confirmed) Assert.Equal((review.Id, new(ManualDecisionReviewResolution.Dismissed)), Assert.Single(test.Resolved));
        else Assert.Empty(test.Resolved);
        Assert.Equal(confirmed ? 2 : 1, test.Queries.Count);
        Assert.Equal(0, test.Reapplied);
    }

    [Fact]
    public async Task ReapplyingMarksTheShownEntryAndReloadsThePage()
    {
        var review = Review();
        await using var test = new Harness("en-US", query => new([review], null));
        await test.Render("manual-review-reapply");
        Assert.Equal((review.Id, new(ManualDecisionReviewResolution.Reapplied, review.CurrentEntry!.Id)), Assert.Single(test.Resolved));
        Assert.Equal((2, 1), (test.Queries.Count, test.Reapplied));
    }

    [Fact]
    public async Task LeavingWhileTheListReloadsDoesNotCallTheDisposedPage()
    {
        Harness test = null!;
        test = new Harness("en-US", _ =>
        {
            if (test.Resolved.Count == 0) return new([Review()], null);
            test.Leave!();
            throw new OperationCanceledException();
        }) { AnswerLater = true };
        await using var _ = test;
        await test.Render("manual-review-reapply");
        Assert.Single(test.Resolved);
        Assert.Equal((2, 0), (test.Queries.Count, test.Reapplied));
    }

    [Fact]
    public async Task ReapplyingIsOfferedOnlyForAnEntryThatIsNotAlreadyMarked()
    {
        var review = Review();
        foreach (var entry in new[] { null, review.CurrentEntry! with { IsValid = false, InvalidReason = StatisticsEntryInvalidReason.ManuallyInvalidated } })
        {
            await using var test = new Harness("en-US", _ => new([review with { CurrentEntry = entry }], null));
            var html = await test.Render();
            Assert.DoesNotContain("manual-review-reapply", html);
            Assert.Contains("manual-review-dismiss", html);
            Assert.Equal(entry is null, html.Contains("No result covers this time now."));
        }
    }

    [Fact]
    public async Task AConflictKeepsTheReviewsAndAsksForARefresh()
    {
        await using var test = new Harness("en-US", _ => new([Review()], null)) { Failure = new("conflict", null, HttpStatusCode.Conflict) };
        var html = await test.Render("manual-review-reapply");
        Assert.Contains("This review or its result has changed.", html);
        Assert.Contains("manual-review-dismiss", html);
        Assert.Equal((1, 0), (test.Queries.Count, test.Reapplied));
    }

    [Fact]
    public async Task ShowMoreAppendsTheNextPage()
    {
        await using var test = new Harness("en-US", query => query.Cursor is null
            ? new([Review() with { Note = "First page" }], "cursor") : new([Review() with { Note = "Second page" }], null));
        var html = await test.Render("manual-reviews-more");
        Assert.Equal([Harness.Filter, Harness.Filter with { Cursor = "cursor" }], test.Queries);
        Assert.Contains("First page", html);
        Assert.Contains("Second page", html);
        Assert.Contains("2 open", html);
        Assert.DoesNotContain("manual-reviews-more", html);
    }

    internal static ManualDecisionReviewDTO Review()
    {
        var start = new DateTimeOffset(2026, 11, 17, 8, 0, 0, TimeSpan.Zero);
        var facility = Guid.NewGuid();
        return new(Guid.NewGuid(), ManualDecisionReviewOutcome.Changed, Guid.NewGuid(), Guid.NewGuid(), "Lap", Guid.NewGuid(),
            StatisticsConfigurationType.Simple, facility, Guid.NewGuid(), start, start.AddSeconds(9.412), TimeSpan.FromSeconds(9.412), 250,
            Guid.NewGuid(), start.AddHours(1), "Loop fault", start.AddDays(1),
            new(Guid.NewGuid(), facility, start, start.AddSeconds(16.87), TimeSpan.FromSeconds(16.87), 250, true, null));
    }

    private sealed class Harness : IAsyncDisposable
    {
        public static readonly GetManualDecisionReviewsRequest Filter = new(Guid.NewGuid());
        private readonly ServiceProvider provider;
        private readonly ClickableHtmlRenderer renderer;
        private readonly EffectiveDisplaySettings settings;
        private readonly CultureInfo culture = CultureInfo.CurrentUICulture;
        public readonly List<GetManualDecisionReviewsRequest> Queries = [];
        public readonly List<(Guid Id, ResolveManualDecisionReviewRequest Request)> Resolved = [];
        public bool Confirm { get; init; } = true;
        public HttpRequestException? Failure { get; init; }
        public int Reapplied { get; private set; }
        /// <summary>Answers list requests after a yield: a page can only be left between two render batches.</summary>
        public bool AnswerLater { get; init; }
        /// <summary>Removes the reviews from the page, as leaving it does.</summary>
        public Action? Leave { get; private set; }

        public Harness(string locale, Func<GetManualDecisionReviewsRequest, ManualDecisionReviewsPageDTO> respond)
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
            settings = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "Europe/Oslo", locale, CultureInfo.GetCultureInfo(locale));
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddSingleton<IJSRuntime, NoBrowser>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IAdminLookupService>((method, args) => method.Name switch
            {
                nameof(IAdminLookupService.ResolveTranspondersAsync) => (IReadOnlyList<TransponderOption>)
                    ((IReadOnlyList<Guid>)args[0]!).Select(id => new TransponderOption(id, "Red bike", "HT-24422", "MylapsProChip", "Rider")).ToList(),
                nameof(IAdminLookupService.ResolveUserNamesAsync) => (IReadOnlyList<UserNameOption>)
                    ((IReadOnlyList<Guid>)args[0]!).Select(id => new UserNameOption(id, "Ada Admin")).ToList(),
                _ => throw new NotSupportedException(method.Name)
            }));
            services.AddSingleton(StatisticsAdminHeaderInteractionTests.AsyncProxy.Create<IStatisticsAdministrationService>((method, args) =>
            {
                if (method.Name == nameof(IStatisticsAdministrationService.ListManualDecisionReviewsAsync))
                {
                    var request = (GetManualDecisionReviewsRequest)args[0]!;
                    Queries.Add(request);
                    return Answer(request);
                }
                Assert.Equal(nameof(IStatisticsAdministrationService.ResolveManualDecisionReviewAsync), method.Name);
                if (Failure is not null) throw Failure;
                Resolved.Add(((Guid)args[0]!, (ResolveManualDecisionReviewRequest)args[1]!));
                return Task.CompletedTask;
            }));

            async Task<ManualDecisionReviewsPageDTO> Answer(GetManualDecisionReviewsRequest request)
            {
                if (AnswerLater) await Task.Yield();
                return respond(request);
            }

            services.AddSingleton(PlatformServiceTests.TestProxy.Create<IDialogService>((method, _) =>
                method.Name == nameof(IDialogService.ShowMessageBoxAsync) ? Confirm ? true : null : throw new NotSupportedException(method.Name)));
            provider = services.BuildServiceProvider();
            renderer = new(provider, provider.GetRequiredService<ILoggerFactory>());
        }

        public Task<string> Render(params string[] clicks) => renderer.RenderAsync<Host>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(Host.Settings)] = settings, [nameof(Host.OnReapplied)] = (Action)(() => Reapplied++),
            [nameof(Host.Capture)] = (Action<Action>)(leave => Leave = leave)
        }), clicks);

        public async ValueTask DisposeAsync()
        {
            await renderer.DisposeAsync();
            await provider.DisposeAsync();
            CultureInfo.CurrentUICulture = culture;
        }
    }

    private sealed class Host : ComponentBase
    {
        [Parameter] public EffectiveDisplaySettings Settings { get; set; } = default!;
        [Parameter] public Action OnReapplied { get; set; } = default!;
        [Parameter] public Action<Action> Capture { get; set; } = default!;
        private bool left;
        protected override void OnInitialized() => Capture(() => { left = true; StateHasChanged(); });
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
            builder.AddAttribute(1, "Value", Settings);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
            {
                if (left) return;
                child.OpenComponent<ManualDecisionReviews>(0);
                child.AddAttribute(1, nameof(ManualDecisionReviews.Filter), Harness.Filter);
                child.AddAttribute(2, nameof(ManualDecisionReviews.FacilityName), (Func<Guid, string>)(_ => "Test arena"));
                child.AddAttribute(3, nameof(ManualDecisionReviews.ConfigurationName), (Func<Guid, StatisticsConfigurationType, string>)((_, type) => type.ToString()));
                child.AddAttribute(4, nameof(ManualDecisionReviews.Reapplied), EventCallback.Factory.Create(this, OnReapplied));
                child.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    private sealed class NoBrowser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => throw new JSDisconnectedException("Static renderer.");
        public ValueTask<T> InvokeAsync<T>(string id, CancellationToken token, object?[]? args) => throw new JSDisconnectedException("Static renderer.");
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/statistics/entries");
    }
}
