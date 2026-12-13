using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

/// <summary>Needs attention rules and the composite overview read (docs/facility-admin-overview-plan.md, phase 3).</summary>
public sealed class FacilityAttentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid Facility = Guid.Parse("0000000f-0000-0000-0000-000000000001");

    private static LoopHealthCurrent Loop(string name, int passings, DateTimeOffset? status = null, bool synced = true, int weak = 0) =>
        new(Guid.NewGuid(), name, name, status ?? Now.AddSeconds(-20), 12, synced, passings, weak, 0, 0, []);

    private static LoopHealthInstallation Agent(string name, string health, IReadOnlyList<LoopHealthCurrent>? loops = null,
        DateTimeOffset? codeExpires = null) =>
        new(Guid.NewGuid(), name.ToLowerInvariant(), name, Now.AddMinutes(-1), loops ?? [], Facility, "Active", "2.4.1", null, codeExpires, health);

    private static FacilityAttentionDTO Statistics(DateTimeOffset? lastPassing, int lowBattery = 0, int recomputes = 0) =>
        new(Facility, 14, Enumerable.Range(0, lowBattery).Select(_ => Guid.NewGuid()).ToList(), recomputes, lastPassing, Now);

    [Fact]
    public void AgentsOfflineOrIdleCountOnlyWhileRidersAreOnTrack()
    {
        var timing = new LoopHealthOverview(Now, 3600, [Agent("X2", AgentHealth.Offline), Agent("P3", AgentHealth.Idle)]);

        var riding = FacilityAttention.Evaluate(timing, Statistics(Now.AddMinutes(-30)), null, null, Now);
        Assert.Equal([(FacilityAttention.AgentOffline, AttentionSeverity.Error, "X2"), (FacilityAttention.AgentIdle, AttentionSeverity.Warning, "P3")],
            riding.Select(item => (item.Kind, item.Severity, item.Subject)));

        Assert.Empty(FacilityAttention.Evaluate(timing, Statistics(Now.AddHours(-2)), null, null, Now));
        Assert.Empty(FacilityAttention.Evaluate(timing, null, null, null, Now));
    }

    [Fact]
    public void LoopsOfOnlineAgentsReportTheirStateAndSilentLoops()
    {
        var timing = new LoopHealthOverview(Now, 3600,
        [
            Agent("X2", AgentHealth.Online, [Loop("Finish", 400), Loop("Green", 180, weak: 120), Loop("Clock", 300, synced: false), Loop("Pursuit", 0)]),
            // An idle agent's loops are stale; the agent rule covers them.
            Agent("P3", AgentHealth.Idle, [Loop("Back", 0, status: Now.AddHours(-1))])
        ]);

        var items = FacilityAttention.Evaluate(timing, Statistics(Now.AddHours(-3)), null, null, Now);

        Assert.Equal(
        [
            (FacilityAttention.LoopState, "Green · X2", "WeakReads"),
            (FacilityAttention.LoopState, "Clock · X2", "NoTimeSync"),
            (FacilityAttention.LoopNoPassings, "Pursuit · X2", (string?)null)
        ], items.Select(item => (item.Kind, item.Subject, item.State)));
        Assert.All(items, item => Assert.EndsWith("/loop-health", item.Href));
    }

    [Fact]
    public void EnrollmentBatteriesScreensAndRecomputesAreListedWorstFirst()
    {
        var timing = new LoopHealthOverview(Now, 3600,
            [Agent("New", AgentHealth.Pending, codeExpires: Now.AddHours(6)), Agent("Later", AgentHealth.Pending, codeExpires: Now.AddDays(5))]);

        var items = FacilityAttention.Evaluate(timing, Statistics(null, lowBattery: 2, recomputes: 3), displays: 2, displaysOn: false, Now);

        Assert.Equal(
        [
            (FacilityAttention.EnrollmentExpiring, AttentionSeverity.Warning, 1),
            (FacilityAttention.LowBattery, AttentionSeverity.Warning, 2),
            (FacilityAttention.DisplaysSubscriptionOff, AttentionSeverity.Warning, 2),
            (FacilityAttention.EnrollmentPending, AttentionSeverity.Info, 1),
            (FacilityAttention.Recompute, AttentionSeverity.Info, 3)
        ], items.Select(item => (item.Kind, item.Severity, item.Count)));
        Assert.Empty(FacilityAttention.Evaluate(null, Statistics(null), displays: 2, displaysOn: true, Now));
    }
}

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task FacilityOverview_ReadsOnlyThePermittedSectionsAndNamesTheFailedOnes()
    {
        var facility = Guid.NewGuid();
        var calls = new List<string>();
        object? Record(System.Reflection.MethodInfo method, object?[] _, object? result)
        {
            lock (calls) calls.Add(method.Name);
            return result;
        }
        var activity = PlatformServiceTests.TestProxy.Create<IFacilityActivityService>((method, args) =>
            method.Name == nameof(IFacilityActivityService.GetAttentionAsync)
                ? Record(method, args, new FacilityAttentionDTO(facility, 14, [Guid.NewGuid()], 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow))
                : throw new NotSupportedException(method.Name));
        var notices = PlatformServiceTests.TestProxy.Create<INotificationsService>((method, args) =>
        {
            Record(method, args, null);
            throw new HttpRequestException("Notifications is down.");
        });
        var displays = PlatformServiceTests.TestProxy.Create<IDisplaysAdministrationService>((method, args) => Record(method, args, null) ?? throw new NotSupportedException(method.Name));
        var access = PlatformServiceTests.TestProxy.Create<IAccessAdministrationService>((method, args) => Record(method, args, null) ?? throw new NotSupportedException(method.Name));
        var seen = PlatformServiceTests.TestProxy.Create<ITranspondersSeenService>((method, args) => Record(method, args, null) ?? throw new NotSupportedException(method.Name));
        var dernies = PlatformServiceTests.TestProxy.Create<IDernyTransponderService>((method, args) => Record(method, args, null) ?? throw new NotSupportedException(method.Name));
        await using var app = await CreateAppAsync(configure: services =>
        {
            services.AddSingleton(activity);
            services.AddSingleton(notices);
            services.AddSingleton(displays);
            services.AddSingleton(access);
            services.AddSingleton(seen);
            services.AddSingleton(dernies);
            services.AddScoped<IFacilityOverviewService, FacilityOverviewService>();
        });
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=user&grant=" + Uri.EscapeDataString($"timing.view|facility|{facility}")
            + "&grant=" + Uri.EscapeDataString($"notifications.manage|facility|{facility}"));

        var overview = await new FacilityOverviewHttpService(client).GetAsync(facility);

        // Timing viewers get the attention list; notices failed; nothing else was asked for.
        Assert.Equal(["notices"], overview.FailedSections);
        Assert.Equal([nameof(INotificationsService.AdministrationAsync), nameof(IFacilityActivityService.GetAttentionAsync)], calls.Order());
        Assert.Equal(FacilityAttention.LowBattery, Assert.Single(overview.Attention).Kind);
        Assert.Null(overview.Displays);
        Assert.Null(overview.Grants);
        Assert.Null(overview.WebsiteOn);

        using var other = await client.GetAsync($"api/admin/facilities/{Guid.NewGuid()}/overview");
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        using var anonymous = CreateClient(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"api/admin/facilities/{facility}/overview")).StatusCode);
    }
}
