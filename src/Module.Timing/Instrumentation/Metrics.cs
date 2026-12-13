using System.Diagnostics;
using System.Diagnostics.Metrics;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing;

public class Metrics
{
    private readonly Counter<int> _passingProcessed;
    private readonly Histogram<double> _passingProcessingTime;
    private readonly UpDownCounter<int> _timingPointCacheHits;
    private readonly Counter<long> _agentMessagesRejected;
    private readonly Counter<long> _agentEnrollments;
    private readonly Counter<long> _agentCredentialsRefused;
    private readonly Counter<long> _agentTokensIssued;
    private LoopHealthObservation? _loopHealth;

    private sealed record LoopHealthObservation(IReadOnlyList<LoopHealthSnapshot> Loops, DateTime ObservedAtUtc);

    public Metrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create("VeloTime.Module.Timing");
        _passingProcessed = meter.CreateCounter<int>("velotime.module.timing.passing_processed", description: "Number of passing events processed");
        _passingProcessingTime = meter.CreateHistogram<double>("velotime.module.timing.passing_processing_time", description: "Processing time for passing events in seconds");
        _agentMessagesRejected = meter.CreateCounter<long>("velotime.module.timing.agent.rejected_messages", unit: "{message}",
            description: "Agent messages dead-lettered because the agent is unknown or revoked, by reason");
        _agentEnrollments = meter.CreateCounter<long>("velotime.module.timing.agent.enrollments", unit: "{enrollment}",
            description: "Agents that traded an enrollment code for an agent secret");
        _agentCredentialsRefused = meter.CreateCounter<long>("velotime.module.timing.agent.refused_credentials", unit: "{request}",
            description: "Enrollment codes and agent secrets refused, by endpoint and reason");
        _agentTokensIssued = meter.CreateCounter<long>("velotime.module.timing.agent.tokens_issued", unit: "{request}",
            description: "Service Bus token sets issued to agents");
        _timingPointCacheHits = meter.CreateUpDownCounter<int>("velotime.module.timing.timing_point_cache_hits", description: "Number of timing point cache hits");

        // Loop health gauges (docs/loop-health-plan.md Phase 3) report the processor's latest sample; nothing before the first.
        // Every replica samples the same database, so aggregate them with max.
        meter.CreateObservableGauge("velotime.module.timing.loop.status_age", () => Loops(o => o.Loops
                .Where(l => l.LastStatusAt is not null)
                .Select(l => new Measurement<double>(Math.Max(0, (o.ObservedAtUtc - l.LastStatusAt!.Value).TotalSeconds), Tags(l)))),
            unit: "s", description: "Time since the loop's latest status sample");
        meter.CreateObservableGauge("velotime.module.timing.loop.noise", () => Loops(o => o.Loops
                .Where(l => l.RecentNoise is not null)
                .Select(l => new Measurement<double>(l.RecentNoise!.Value, Tags(l)))),
            description: "Mean loop noise over the last 5 minutes, in the decoder's own units");
        meter.CreateObservableGauge("velotime.module.timing.loop.passings", () => Loops(o => o.Loops
                .Select(l => new Measurement<double>(l.RecentPassings, Tags(l)))),
            unit: "{passing}", description: "Passings at the loop in the last 15 minutes");
        meter.CreateObservableGauge("velotime.module.timing.loop.low_signal_ratio", () => Loops(o => o.Loops
                .Where(l => l.RecentPassings > 0)
                .SelectMany(l => new[]
                {
                    new Measurement<double>((double)l.RecentLowStrength / l.RecentPassings, Tags(l, "strength")),
                    new Measurement<double>((double)l.RecentLowHits / l.RecentPassings, Tags(l, "hits")),
                    new Measurement<double>((double)l.RecentLowBattery / l.RecentPassings, Tags(l, "battery"))
                })),
            description: "Share of the loop's passings in the last 15 minutes that the decoder flagged low (strength, hits or battery)");
        meter.CreateObservableGauge("velotime.module.timing.loop.unsynchronised", () => Loops(o => o.Loops
                .Where(l => l.TimeSynchronised is not null)
                .Select(l => new Measurement<double>(l.TimeSynchronised == false ? 1 : 0, Tags(l)))),
            description: "1 when the loop's latest status sample reports no decoder time sync");
    }

    /// <summary>Counts an agent message dead-lettered by the agent gate (docs/agent-onboarding-plan.md).</summary>
    public void AgentMessageRejected(AgentRejection reason) =>
        _agentMessagesRejected.Add(1, new KeyValuePair<string, object?>("reason", reason.ToString()));

    public void AgentEnrolled() => _agentEnrollments.Add(1);

    public void AgentCredentialRefused(string endpoint, AgentCredentialRejection reason) =>
        _agentCredentialsRefused.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint),
            new KeyValuePair<string, object?>("reason", reason.ToString()));

    public void AgentTokensIssued() => _agentTokensIssued.Add(1);

    /// <summary>Records the latest loop health sample for the loop gauges.</summary>
    public void ObserveLoopHealth(IReadOnlyList<LoopHealthSnapshot> loops, DateTime observedAtUtc) =>
        Volatile.Write(ref _loopHealth, new LoopHealthObservation(loops, observedAtUtc));

    private IEnumerable<Measurement<double>> Loops(Func<LoopHealthObservation, IEnumerable<Measurement<double>>> measure) =>
        Volatile.Read(ref _loopHealth) is { } observation ? measure(observation).ToList() : [];

    private static KeyValuePair<string, object?>[] Tags(LoopHealthSnapshot loop, string? kind = null) => kind is null
        ? [new("installation", loop.AgentId), new("loop", loop.LoopId)]
        : [new("installation", loop.AgentId), new("loop", loop.LoopId), new("kind", kind)];

    public void TimingLoopCacheHit(bool hit = true)
    {
        _timingPointCacheHits.Add(hit ? 1 : -1);
    }

    public void PassingProcessed(string Agent, Activity? activity, string outcome, string? reason = null)
    {
        _passingProcessed.Add(1,
            new KeyValuePair<string, object?>("agent", Agent),
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("duplicate", outcome is "duplicate" or "conflict"),
            new KeyValuePair<string, object?>("reason", reason));
        if (activity == null) return;
        _passingProcessingTime.Record((DateTime.UtcNow - activity.StartTimeUtc).TotalMilliseconds);
    }
}