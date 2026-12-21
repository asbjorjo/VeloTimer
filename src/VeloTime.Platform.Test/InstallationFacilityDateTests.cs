using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Pages.Admin;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The installation page dates facility changes and confirms before replacing recorded history (#151).</summary>
public sealed class InstallationFacilityDateTests
{
    private static readonly Guid Installation = Guid.NewGuid(), FacilityA = Guid.NewGuid(), FacilityB = Guid.NewGuid();
    private static readonly DateTime Left = new(2026, 9, 14, 8, 0, 0, DateTimeKind.Utc), Moved = new(2026, 10, 1, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task HistoryIsShownWithGapsAndAnUndatedSaveSendsNoDate()
    {
        await using var page = await Page.OpenAsync(MovedHistory());

        var html = await page.HtmlAsync();
        Assert.Contains("Facility history", html);
        Assert.Contains("Track B", html);
        Assert.Contains("Start of history", html);
        Assert.Contains("Ongoing", html);
        Assert.Equal([(FacilityA, Moved, null), (null, Left, Moved), (FacilityB, null, Left)], page.Rows());

        page.Set("_facilityId", (Guid?)FacilityB);
        await page.SaveAsync();

        var saved = Assert.Single(page.Saved);
        Assert.Equal((FacilityB, null, null), (saved.FacilityId, saved.FacilityValidFromUtc, saved.FacilityAppliesToAllHistory));
    }

    [Fact]
    public async Task ReplacingRecordedHistoryNeedsConfirmationOfWhatIsReplaced()
    {
        await using var page = await Page.OpenAsync(MovedHistory());
        page.ChooseMode("AllHistory");

        await page.SaveAsync();
        Assert.Empty(page.Saved);
        Assert.Contains("This change replaces recorded facility history with Track A:", await page.HtmlAsync());

        // Another administrator changed the history meanwhile: the new state needs its own confirmation.
        page.History = [new(Guid.NewGuid(), Installation, FacilityB, null, Moved), page.History[1]];
        await page.SaveAsync();
        Assert.Empty(page.Saved);

        await page.SaveAsync();
        var saved = Assert.Single(page.Saved);
        Assert.Equal((FacilityA, null, true), (saved.FacilityId, saved.FacilityValidFromUtc, saved.FacilityAppliesToAllHistory));
        Assert.Equal([page.History[0].Id], saved.FacilityReplacedAssignmentIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DatedChangeListsOnlyWhatItReplacesFromThatDate(bool unassign)
    {
        await using var page = await Page.OpenAsync(MovedHistory());
        page.Set("_facilityId", unassign ? null : (Guid?)FacilityB);
        page.ChooseMode("Date");
        var from = Moved.AddDays(10);
        page.ChooseDate(from);

        await page.SaveAsync();
        Assert.Empty(page.Saved);
        var warning = (await page.HtmlAsync()).Split("This change replaces recorded facility history with ")[1].Split("Results from passings")[0];
        Assert.StartsWith(unassign ? "Unassigned:" : "Track B:", warning);
        Assert.Contains("Track A: 10/11/2026", warning);
        Assert.DoesNotContain("Track B: ", warning);

        await page.SaveAsync();
        var saved = Assert.Single(page.Saved);
        Assert.Equal((unassign ? null : FacilityB, from), (saved.FacilityId, saved.FacilityValidFromUtc));
        Assert.Equal([page.History[1].Id], saved.FacilityReplacedAssignmentIds);
    }

    [Fact]
    public async Task AWarningWithNothingLeftToReplaceDoesNotBlockTheSave()
    {
        await using var page = await Page.OpenAsync(MovedHistory());
        page.ChooseMode("AllHistory");
        await page.SaveAsync();
        page.History = [page.History[1]];

        await page.SaveAsync();

        Assert.Empty(Assert.Single(page.Saved).FacilityReplacedAssignmentIds!);
    }

    [Fact]
    public async Task MovingTheStartLaterIsExplainedInsteadOfReportedAsSaved()
    {
        await using var page = await Page.OpenAsync(MovedHistory());
        page.ChooseMode("Date");
        page.ChooseDate(Moved.AddDays(13));

        await page.SaveAsync();

        Assert.Empty(page.Saved);
        Assert.Matches("Track A already applies from 10/0?1/2026", await page.HtmlAsync());
    }

    [Fact]
    public async Task AHistoryChangeRefusedByTheServerIsShownForConfirmation()
    {
        await using var page = await Page.OpenAsync(MovedHistory());
        page.ChooseMode("AllHistory");
        await page.SaveAsync();
        page.ConflictingHistory = [new(Guid.NewGuid(), Installation, FacilityB, null, Moved), page.History[1]];

        await page.SaveAsync();
        Assert.Empty(page.Saved);
        Assert.Contains("This change replaces recorded facility history with Track A:", await page.HtmlAsync());

        await page.SaveAsync();
        Assert.Equal([page.History[0].Id], Assert.Single(page.Saved).FacilityReplacedAssignmentIds);
    }

    [Fact]
    public async Task DatedChangeIsSentAsUtcAndAFutureDateIsRefused()
    {
        await using var page = await Page.OpenAsync(MovedHistory());
        page.ChooseMode("Date");

        page.ChooseDate(DateTime.UtcNow.AddDays(1));
        await page.SaveAsync();
        Assert.Empty(page.Saved);
        Assert.Contains("Choose a time that is not in the future.", await page.HtmlAsync());

        // In the time without a facility there is nothing to replace, so no confirmation is needed.
        var from = Left.AddDays(3);
        page.ChooseDate(from);
        await page.SaveAsync();
        var saved = Assert.Single(page.Saved);
        Assert.Equal((FacilityA, from, null), (saved.FacilityId, saved.FacilityValidFromUtc, saved.FacilityAppliesToAllHistory));
        Assert.Equal(DateTimeKind.Utc, saved.FacilityValidFromUtc!.Value.Kind);
    }

    [Fact]
    public async Task UnreadableHistoryBlocksOnlyBackdatedChanges()
    {
        await using var page = await Page.OpenAsync(MovedHistory());
        page.HistoryFails = true;
        page.ChooseMode("AllHistory");
        await page.SaveAsync();
        Assert.Empty(page.Saved);
        Assert.Contains("The facility history could not be loaded.", await page.HtmlAsync());

        page.ChooseMode("Now");
        await page.SaveAsync();
        Assert.Single(page.Saved);
    }

    private static InstallationFacilityAssignmentDTO[] MovedHistory() =>
    [
        new(Guid.NewGuid(), Installation, FacilityB, null, Left),
        new(Guid.NewGuid(), Installation, FacilityA, Moved, null)
    ];

    private sealed class Page : IAsyncDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private ServiceProvider _services = null!;
        private HtmlRenderer _renderer = null!;
        private HtmlRootComponent _root;
        private InstallationEditor _editor = null!;
        public IReadOnlyList<InstallationFacilityAssignmentDTO> History { get; set; } = [];
        public bool HistoryFails { get; set; }
        /// <summary>Another administrator's change that lands just before the next save, which the server then refuses.</summary>
        public IReadOnlyList<InstallationFacilityAssignmentDTO>? ConflictingHistory { get; set; }
        public List<SaveInstallationRequest> Saved { get; } = [];

        public static async Task<Page> OpenAsync(IReadOnlyList<InstallationFacilityAssignmentDTO> history)
        {
            var page = new Page { History = history };
            var installation = new InstallationDTO { Id = Installation, AgentId = "agent", FacilityId = FacilityA, TimingSystem = new() { Name = "MyLaps_X2" } };
            var service = DispatchProxy.Create<IInfrastructureAdministrationService, AssociationScheduleRaceRenderingTests.AdministrationServiceProxy>();
            ((AssociationScheduleRaceRenderingTests.AdministrationServiceProxy)(object)service).Handler = (method, args) => method.Name switch
            {
                nameof(IInfrastructureAdministrationService.GetFacilitiesAsync) => Task.FromResult<IReadOnlyList<FacilityDTO>>(
                    [new() { Id = FacilityA, Name = "Track A" }, new() { Id = FacilityB, Name = "Track B" }]),
                nameof(IInfrastructureAdministrationService.GetManagedInstallationsAsync) => Task.FromResult<IReadOnlyList<InstallationDTO>>([installation]),
                nameof(IInfrastructureAdministrationService.GetLayoutsAsync) => Task.FromResult<IReadOnlyList<CourseLayoutDTO>>([]),
                nameof(IInfrastructureAdministrationService.GetAgentTypesAsync) => Task.FromResult<IReadOnlyList<string>>([]),
                nameof(IInfrastructureAdministrationService.GetInstallationFacilityAssignmentsAsync) => page.HistoryFails
                    ? Task.FromException<IReadOnlyList<InstallationFacilityAssignmentDTO>>(new HttpRequestException("unavailable"))
                    : Task.FromResult(page.History),
                nameof(IInfrastructureAdministrationService.SaveInstallationAsync) => page.Save((SaveInstallationRequest)args[1]!, installation),
                // The other tabs load their own data; they are not under test.
                _ => throw new HttpRequestException(method.Name)
            };
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton<UnsavedChangesTracker>();
            services.AddSingleton(service);
            services.AddTestAuthenticationState(TestAccessRendering.PlatformAdministrator());
            page._services = services.BuildServiceProvider();
            page._renderer = new HtmlRenderer(page._services, page._services.GetRequiredService<ILoggerFactory>());
            page._root = await page._renderer.Dispatcher.InvokeAsync(() => page._renderer.BeginRenderingComponent<Host>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Host.Capture)] = (Action<InstallationEditor>)(editor => page._editor = editor) })));
            await page._root.QuiescenceTask;
            return page;
        }

        private Task<InstallationDTO> Save(SaveInstallationRequest request, InstallationDTO installation)
        {
            if (ConflictingHistory is { } changed)
            {
                (History, ConflictingHistory) = (changed, null);
                return Task.FromException<InstallationDTO>(new HttpRequestException("changed", null, System.Net.HttpStatusCode.Conflict));
            }
            Saved.Add(request);
            return Task.FromResult(installation);
        }

        public void Set(string field, object? value) => typeof(InstallationEditor).GetField(field, Private)!.SetValue(_editor, value);

        public void ChooseMode(string mode)
        {
            var field = typeof(InstallationEditor).GetField("_facilityMode", Private)!;
            field.SetValue(_editor, Enum.Parse(field.FieldType, mode));
            typeof(InstallationEditor).GetMethod("FacilityModeChanged", Private)!.Invoke(_editor, null);
        }

        public void ChooseDate(DateTime utc) => Set("_facilityFromDraft", new ZonedInstantDraft { Date = utc.Date, Time = utc.TimeOfDay });

        public Task SaveAsync() => _renderer.Dispatcher.InvokeAsync(() => EventCallback.Factory
            .Create(_editor, () => (Task)typeof(InstallationEditor).GetMethod("SaveInstallation", Private)!.Invoke(_editor, null)!).InvokeAsync());

        public Task<string> HtmlAsync() => _renderer.Dispatcher.InvokeAsync(() => System.Net.WebUtility.HtmlDecode(_root.ToHtmlString()));

        public (Guid?, DateTime?, DateTime?)[] Rows() =>
            ((System.Collections.IEnumerable)typeof(InstallationEditor).GetMethod("FacilityRows", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(_editor, [typeof(InstallationEditor).GetField("_facilityAssignments", Private)!.GetValue(_editor)])!).Cast<object>()
            .Select(row => ((Guid?)Value(row, "FacilityId"), (DateTime?)Value(row, "From"), (DateTime?)Value(row, "To"))).ToArray();

        private static object? Value(object row, string name) => row.GetType().GetProperty(name)!.GetValue(row);

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _services.DisposeAsync();
        }
    }

    public sealed class Host : ComponentBase
    {
        [Parameter] public Action<InstallationEditor>? Capture { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EffectiveDisplaySettings>>(0);
            builder.AddAttribute(1, nameof(CascadingValue<EffectiveDisplaySettings>.Value),
                EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "UTC", "en-US"));
            builder.AddAttribute(2, nameof(CascadingValue<EffectiveDisplaySettings>.ChildContent), (RenderFragment)(child =>
            {
                child.OpenComponent<InstallationEditor>(0);
                child.AddAttribute(1, nameof(InstallationEditor.InstallationId), (Guid?)Installation);
                child.AddComponentReferenceCapture(2, value => Capture?.Invoke((InstallationEditor)value));
                child.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/timing/installations");
    }
}
