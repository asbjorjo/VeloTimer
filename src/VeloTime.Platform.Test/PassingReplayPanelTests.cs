using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class PassingReplayPanelTests
{
    private static AgentCapabilitiesDTO StoreReport() => new()
    {
        ReportedAtUtc = DateTime.UtcNow.AddMinutes(-5), AgentType = "Dummy", AgentVersion = "1", ControlProtocolVersion = 1,
        Capabilities =
        [
            new AgentCapabilityDTO
            {
                Name = "passing-replay",
                PassingReplay = new PassingReplayCapabilityDTO { Mode = "AgentStore", MaxRangeSeconds = 30 * 86400d, SupportsLoopFilter = true }
            }
        ]
    };

    [Fact]
    public async Task Panel_OffersReplayOnlyWhenTheAgentAdvertisesIt()
    {
        var advertised = await Render(StoreReport(), []);
        Assert.Contains("Replay passings", advertised);
        Assert.Contains("No replays requested yet.", advertised);
        Assert.DoesNotContain("has not said it can replay", advertised);

        var silent = await Render(null, []);
        Assert.Contains("The agent has not said it can replay passings.", silent);
        Assert.DoesNotContain("Replay passings", silent);
    }

    [Fact]
    public void Form_StartsFromTheLoopsThatCanBeReplayedAndChecksThemAll()
    {
        var oldest = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var mode = new PassingReplayCapabilityDTO
        {
            Mode = "Source", SupportsLoopFilter = true, OldestAvailableUtc = oldest,
            Loops =
            [
                new() { LoopId = "L1", Available = true, OldestAvailableUtc = oldest },
                new() { LoopId = "L2", Available = true, OldestAvailableUtc = oldest.AddDays(14) },
                new() { LoopId = "L3", Available = false }
            ]
        };

        Assert.Equal(["L1", "L2", "L4", "L3"], PassingReplayPanel.SelectableLoops(mode, ["L1", "L2", "L4"]));
        Assert.Equal(["L1", "L2"], PassingReplayPanel.DefaultLoops(mode, ["L1", "L2", "L4"]));
        string? Check(int fromDay, params string[] loops) =>
            PassingReplayPanel.Check(mode, oldest.AddDays(fromDay - 1), oldest.AddDays(fromDay + 1), loops);
        Assert.Equal("LoopUnavailable", Check(20));
        Assert.Equal("LoopUnavailable", Check(20, "L1", "L3"));
        Assert.Null(Check(20, "L1", "L2"));
        Assert.Equal("LoopsNotCovered", Check(14, "L1", "L2"));
        Assert.Null(Check(14, "L2"));
        Assert.Equal("OutOfRetention", Check(5, "L2"));

        // With every loop available the form starts from all loops, as for an agent that reports none.
        mode.Loops[2].Available = true;
        Assert.Empty(PassingReplayPanel.DefaultLoops(mode, ["L1", "L2"]));
        mode.Loops = null;
        Assert.Empty(PassingReplayPanel.DefaultLoops(mode, ["L1", "L2"]));
        Assert.Null(Check(5));
        // Without a list the mode's oldest time (the 1st) is that of every loop; the agent store may be cut short.
        Assert.Equal("LoopsNotCovered", Check(0));
        Assert.Equal("LoopsNotCovered", Check(0, "L1", "L2"));
        Assert.Null(Check(0, "L1"));
        mode.Mode = "AgentStore";
        Assert.Null(Check(0));
        // One reported loop: naming no loops asks for that one.
        mode.Mode = "Source";
        mode.Loops = [new() { LoopId = "L1", Available = true, OldestAvailableUtc = oldest }];
        Assert.Null(Check(0));
        Assert.Equal("LoopUnavailable", Check(0, "L1", "L2"));
    }

    [Fact]
    public async Task Panel_ShowsHistoryWithStateReasonAndCounts()
    {
        var history = new List<PassingReplayRequestDTO>
        {
            new()
            {
                RequestId = Guid.NewGuid(), Mode = "AgentStore", State = "Completed", LoopIds = ["L1"],
                Read = 12, Published = 12, Recorded = 3, Duplicate = 9
            },
            new() { RequestId = Guid.NewGuid(), Mode = "AgentStore", State = "Rejected", Reason = "Busy" },
            new() { RequestId = Guid.NewGuid(), Mode = "Source", State = "Running", Read = 40, Recorded = 7, Duplicate = 33, NewInAgentStore = 7 },
            new()
            {
                RequestId = Guid.NewGuid(), Mode = "Source", State = "Failed", Reason = "Timeout", Read = 5, Recorded = 5,
                NewInAgentStore = 5, AgentRejected = 2
            },
            new()
            {
                RequestId = Guid.NewGuid(), Mode = "Source", State = "Completed", Read = 10, Recorded = 10, NewInAgentStore = 0,
                AgentRejected = 6,
                AgentRejectReasons =
                [
                    new() { Reason = "Unsupported v1 timing system 3", Count = 5 },
                    new() { Reason = "Other reasons", Count = 1 }
                ]
            }
        };

        var html = await Render(StoreReport(), history);

        Assert.Contains("From the agent&#x27;s store (L1)", html);
        Assert.Contains("12 read, 3 recorded, 9 duplicates, 0 conflicts, 0 rejected", html);
        Assert.Contains("Rejected: A replay is already running for this agent.", html);
        Assert.Contains("40 read, 7 recorded, 33 duplicates, 0 conflicts, 0 rejected, 7 new to the agent<", html);
        Assert.Contains("Failed: The replay ran longer than the agent allows and was stopped.", html);
        Assert.Contains("5 read, 5 recorded, 0 duplicates, 0 conflicts, 0 rejected, 5 new to the agent, 2 rejected by the agent", html);
        Assert.Contains("Rejected by the agent:", html);
        Assert.Contains("Unsupported v1 timing system 3 (5)", html);
        Assert.Contains("Other reasons (1)", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "data-testid=\"replay-reject-reasons\""));
    }

    private static async Task<string> Render(AgentCapabilitiesDTO? report, IReadOnlyList<PassingReplayRequestDTO> history)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            var service = DispatchProxy.Create<IInfrastructureAdministrationService, HistoryService>();
            ((HistoryService)(object)service).History = history;
            services.AddSingleton(service);
            await using var provider = services.BuildServiceProvider();
            await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var output = await renderer.RenderComponentAsync<PassingReplayPanel>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(PassingReplayPanel.InstallationId)] = Guid.NewGuid(),
                        [nameof(PassingReplayPanel.Report)] = report,
                        [nameof(PassingReplayPanel.LastSeen)] = DateTime.UtcNow,
                        [nameof(PassingReplayPanel.LoopIds)] = (IReadOnlyList<string>)["L1", "L2"]
                    }));
                await output.QuiescenceTask;
                return output.ToHtmlString();
            });
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    public class HistoryService : DispatchProxy
    {
        public IReadOnlyList<PassingReplayRequestDTO> History { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IInfrastructureAdministrationService.GetPassingReplaysAsync)
                ? Task.FromResult(History)
                : throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin/timing/installations");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
    }
}
