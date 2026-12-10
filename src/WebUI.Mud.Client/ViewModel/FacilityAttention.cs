using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

public enum AttentionSeverity
{
    Error = 0,
    Warning = 1,
    Info = 2
}

/// <summary>
/// One line of the Overview's Needs attention list. <see cref="Kind"/> picks the text (<c>Attention_{Kind}</c>, with
/// <see cref="Subject"/> and <see cref="Count"/> as its arguments); <see cref="Href"/> is the page that fixes it.
/// <see cref="State"/> is the loop health state for <see cref="FacilityAttention.LoopState"/>.
/// </summary>
public sealed record AttentionItem(string Kind, AttentionSeverity Severity, string Subject, int Count, string? Href, string? State = null);

/// <summary>
/// The Needs attention rules (docs/facility-admin-overview-plan.md). Shared by the BFF overview and the Timing tile, so
/// both count the same things. Each input is null when the caller may not read it or it failed to load; its rules
/// are then skipped.
/// </summary>
public static class FacilityAttention
{
    public const string AgentOffline = nameof(AgentOffline);
    public const string AgentIdle = nameof(AgentIdle);
    public const string LoopState = nameof(LoopState);
    public const string LoopNoPassings = nameof(LoopNoPassings);
    public const string EnrollmentPending = nameof(EnrollmentPending);
    public const string EnrollmentExpiring = nameof(EnrollmentExpiring);
    public const string LowBattery = nameof(LowBattery);
    public const string DisplaysSubscriptionOff = nameof(DisplaysSubscriptionOff);
    public const string Recompute = nameof(Recompute);

    /// <summary>Riders count as on track for the agent rules when a session ended this recently.</summary>
    public static readonly TimeSpan RidingWindow = TimeSpan.FromHours(1);

    /// <summary>An enrollment code expiring within this is flagged.</summary>
    public static readonly TimeSpan EnrollmentWarning = TimeSpan.FromDays(1);

    /// <summary>A loop with no passings is flagged when another loop of the same agent had at least this many.</summary>
    public const int NoPassingsPeerMinimum = 20;

    public static IReadOnlyList<string> TimingKinds { get; } =
        [AgentOffline, AgentIdle, LoopState, LoopNoPassings, EnrollmentPending, EnrollmentExpiring];

    public static IReadOnlyList<AttentionItem> Evaluate(LoopHealthOverview? timing, FacilityAttentionDTO? statistics,
        int? displays, bool? displaysOn, DateTimeOffset now)
    {
        var items = new List<AttentionItem>();
        var riding = statistics?.LastPassingAt is { } last && now - last <= RidingWindow;
        foreach (var installation in timing?.Installations ?? [])
        {
            var name = string.IsNullOrWhiteSpace(installation.Description) ? installation.AgentId : installation.Description;
            var href = $"admin/timing/installations/{installation.InstallationId}";
            switch (installation.Health)
            {
                case AgentHealth.Revoked:
                    continue;
                case AgentHealth.Pending:
                    var expiring = installation.EnrollmentCodeExpiresAt is { } expires && expires - now <= EnrollmentWarning;
                    items.Add(new(expiring ? EnrollmentExpiring : EnrollmentPending, expiring ? AttentionSeverity.Warning : AttentionSeverity.Info,
                        name, 1, href));
                    continue;
                case AgentHealth.Offline when riding:
                    items.Add(new(AgentOffline, AttentionSeverity.Error, name, 1, href + "/loop-health"));
                    continue;
                case AgentHealth.Idle when riding:
                    items.Add(new(AgentIdle, AttentionSeverity.Warning, name, 1, href + "/loop-health"));
                    continue;
                case AgentHealth.Online:
                    break;
                default:
                    continue;
            }
            // Loop states only for agents online: an offline or idle agent's loops are all stale, and the agent rule covers it.
            var busiest = installation.Loops.Count == 0 ? 0 : installation.Loops.Max(loop => loop.Passings);
            foreach (var loop in installation.Loops)
            {
                var state = LoopHealthView.State(loop, timing!.ObservedAt);
                var subject = $"{LoopHealthView.Name(loop)} · {name}";
                if (state is not (LoopHealthState.Ok or LoopHealthState.NoStatus))
                    items.Add(new(LoopState, AttentionSeverity.Warning, subject, 1, href + "/loop-health", state.ToString()));
                else if (loop.Passings == 0 && busiest >= NoPassingsPeerMinimum)
                    items.Add(new(LoopNoPassings, AttentionSeverity.Warning, subject, 1, href + "/loop-health"));
            }
        }
        if (statistics is { LowBatteryTransponders.Count: > 0 and var low })
            items.Add(new(LowBattery, AttentionSeverity.Warning, "", low, "admin/timing/transponders-seen"));
        if (displays > 0 && displaysOn == false)
            items.Add(new(DisplaysSubscriptionOff, AttentionSeverity.Warning, "", displays.Value, "admin/displays"));
        if (statistics is { RecomputeRequests: > 0 and var queued })
            items.Add(new(Recompute, AttentionSeverity.Info, "", queued, null));
        return items.OrderBy(item => item.Severity).ToList();
    }
}
