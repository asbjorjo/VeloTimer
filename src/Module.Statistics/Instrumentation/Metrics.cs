using System.Diagnostics.Metrics;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics;

public class Metrics
{
    private readonly Counter<long> _passingsRecorded;
    private readonly Counter<long> _recomputes;
    private readonly Histogram<double> _recomputeDuration;
    private readonly Counter<long> _recomputeUnresolved;
    private readonly Counter<long> _recomputeRejections;
    private readonly Counter<long> _recomputeRowsChanged;
    private readonly Counter<long> _recomputeFailures;
    private readonly Counter<long> _manualDecisionReviews;
    private readonly Counter<long> _revalidationBatches;
    private readonly Counter<long> _revalidationEntriesScanned;
    private readonly Counter<long> _revalidationEntriesReclassified;
    private readonly Counter<long> _revalidationDependentItemsScheduled;
    private readonly Counter<long> _revalidationUnprovenLegacyLineage;
    private readonly Counter<long> _revalidationInconsistentLineage;
    private readonly Counter<long> _revalidationFailures;
    private readonly Counter<long> _liveHints;
    private readonly Histogram<double> _liveHintLatency;
    private readonly UpDownCounter<long> _liveStreams;
    private BacklogObservation? _backlog;

    private sealed record BacklogObservation(StatisticsBacklogSnapshot Snapshot, DateTime ObservedAtUtc);

    public Metrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create("VeloTime.Module.Statistics");
        _passingsRecorded = meter.CreateCounter<long>("velotime.module.statistics.passings_recorded", description: "Passing facts received, by whether they were new");
        _recomputes = meter.CreateCounter<long>("velotime.module.statistics.recompute.runs", description: "Committed transponder recomputes");
        _recomputeDuration = meter.CreateHistogram<double>("velotime.module.statistics.recompute.duration", unit: "ms", description: "Duration of committed transponder recomputes");
        _recomputeUnresolved = meter.CreateCounter<long>("velotime.module.statistics.recompute.unresolved_passings", description: "Passing facts without a facility or course point at their time (plan §5.3)");
        _recomputeRejections = meter.CreateCounter<long>("velotime.module.statistics.recompute.rejections", description: "Sample or entry candidates rejected by derivation rules");
        _recomputeRowsChanged = meter.CreateCounter<long>("velotime.module.statistics.recompute.rows_changed", description: "Derived rows inserted, updated or deleted by recomputes");
        _recomputeFailures = meter.CreateCounter<long>("velotime.module.statistics.recompute.failures", description: "Failed (rolled back) recompute attempts");
        _manualDecisionReviews = meter.CreateCounter<long>("velotime.module.statistics.recompute.manual_decision_reviews", description: "Manual invalidations surfaced for review by a recompute");
        _revalidationBatches = meter.CreateCounter<long>("velotime.module.statistics.revalidation.batches", description: "Committed validity revalidation batches");
        _revalidationEntriesScanned = meter.CreateCounter<long>("velotime.module.statistics.revalidation.entries_scanned", description: "Entries scanned by committed revalidation batches");
        _revalidationEntriesReclassified = meter.CreateCounter<long>("velotime.module.statistics.revalidation.entries_reclassified", description: "Entries whose stored validity changed during revalidation");
        _revalidationDependentItemsScheduled = meter.CreateCounter<long>("velotime.module.statistics.revalidation.dependent_items_scheduled", description: "Dependent Multi item jobs scheduled by parent validity changes");
        _revalidationUnprovenLegacyLineage = meter.CreateCounter<long>("velotime.module.statistics.revalidation.unproven_legacy_lineage", description: "Legacy Multi entries classified InvalidContributor because contributors could not be proven");
        _revalidationInconsistentLineage = meter.CreateCounter<long>("velotime.module.statistics.revalidation.inconsistent_lineage", description: "Multi entries classified InvalidContributor because recorded lineage was inconsistent");
        _liveHints = meter.CreateCounter<long>("velotime.module.statistics.live.hints", description: "Live rider hints published by the recompute worker, by whether the publish succeeded");
        _liveHintLatency = meter.CreateHistogram<double>("velotime.module.statistics.live.hint_latency", unit: "s", description: "Time from the latest passing in a recompute to its live hint being published");
        _liveStreams = meter.CreateUpDownCounter<long>("velotime.module.statistics.live.streams", unit: "{stream}", description: "Open live streams, by kind (rider or facility)");
        _revalidationFailures = meter.CreateCounter<long>("velotime.module.statistics.revalidation.failures", description: "Failed (rolled back) revalidation attempts, by transient flag");

        // Backlog gauges (plan Phase 5) report the processor's latest sample (see ObserveBacklog); nothing before the first.
        meter.CreateObservableGauge("velotime.module.statistics.recompute.backlog", () => Backlog(s =>
        [
            new Measurement<long>(s.TransponderRequests, new KeyValuePair<string, object?>("kind", "transponder")),
            new Measurement<long>(s.RangeRequests, new KeyValuePair<string, object?>("kind", "range"))
        ]), unit: "{request}", description: "Pending recompute requests (dirty backlog); range requests are split into transponder requests before they run");
        meter.CreateObservableGauge("velotime.module.statistics.recompute.failing_requests", () => Backlog(s =>
            [new Measurement<long>(s.FailingRequests)]), unit: "{request}", description: "Pending recompute requests retrying after a failure");
        meter.CreateObservableGauge("velotime.module.statistics.recompute.oldest_request_age", () => Age(o => o.Snapshot.OldestRequestCreatedAtUtc),
            unit: "s", description: "Age of the oldest pending recompute request (oldest dirty age); 0 when the backlog is empty");
        meter.CreateObservableGauge("velotime.module.statistics.unresolved_passings.backlog", () => Backlog(s =>
            [new Measurement<long>(s.UnresolvedPassings)]), unit: "{passing}", description: "Passing facts without a facility or course point at their time (plan §5.3)");
        meter.CreateObservableGauge("velotime.module.statistics.manual_decision_reviews.backlog", () => Backlog(s =>
            [new Measurement<long>(s.ManualDecisionReviews)]), unit: "{review}", description: "Manual invalidations a recompute could not keep, awaiting review");
        meter.CreateObservableGauge("velotime.module.statistics.manual_decision_reviews.oldest_age", () => Age(o => o.Snapshot.OldestManualDecisionReviewAtUtc),
            unit: "s", description: "Age of the oldest manual decision review; 0 when there is none");
    }

    /// <summary>Records the latest backlog sample for the backlog gauges.</summary>
    public void ObserveBacklog(StatisticsBacklogSnapshot snapshot, DateTime observedAtUtc) =>
        Volatile.Write(ref _backlog, new BacklogObservation(snapshot, observedAtUtc));

    private IEnumerable<Measurement<long>> Backlog(Func<StatisticsBacklogSnapshot, Measurement<long>[]> measure) =>
        Volatile.Read(ref _backlog) is { } observation ? measure(observation.Snapshot) : [];

    private IEnumerable<Measurement<double>> Age(Func<BacklogObservation, DateTime?> oldest)
    {
        if (Volatile.Read(ref _backlog) is not { } observation) return [];
        var age = oldest(observation) is { } at ? Math.Max(0, (observation.ObservedAtUtc - at).TotalSeconds) : 0;
        return [new Measurement<double>(age)];
    }

    public void RevalidationBatchCommitted(int scanned, int reclassified, int dependentItemsScheduled, int unprovenLegacy, int inconsistentLineage)
    {
        _revalidationBatches.Add(1);
        _revalidationEntriesScanned.Add(scanned);
        _revalidationEntriesReclassified.Add(reclassified);
        _revalidationDependentItemsScheduled.Add(dependentItemsScheduled);
        _revalidationUnprovenLegacyLineage.Add(unprovenLegacy);
        _revalidationInconsistentLineage.Add(inconsistentLineage);
    }

    public void RevalidationFailed(bool transient) =>
        _revalidationFailures.Add(1, new KeyValuePair<string, object?>("transient", transient));

    public void PassingRecorded(bool inserted) =>
        _passingsRecorded.Add(1, new KeyValuePair<string, object?>("inserted", inserted));

    public void RecomputeCommitted(double milliseconds, int unresolved, int rejections, int rowsChanged, int reviews)
    {
        _recomputes.Add(1);
        _recomputeDuration.Record(milliseconds);
        _recomputeUnresolved.Add(unresolved);
        _recomputeRejections.Add(rejections);
        _recomputeRowsChanged.Add(rowsChanged);
        _manualDecisionReviews.Add(reviews);
    }

    public void RecomputeFailed() => _recomputeFailures.Add(1);

    public void LiveHintPublished(bool published, double? latencySeconds)
    {
        _liveHints.Add(1, new KeyValuePair<string, object?>("published", published));
        if (latencySeconds is { } latency) _liveHintLatency.Record(Math.Max(0, latency));
    }

    /// <summary>The <c>kind</c> tag of rider, coach and squad streams.</summary>
    public const string RiderStream = "rider";
    /// <summary>The <c>kind</c> tag of public facility streams.</summary>
    public const string FacilityStream = "facility";

    public void LiveStreamOpened(string kind = RiderStream) => _liveStreams.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void LiveStreamClosed(string kind = RiderStream) => _liveStreams.Add(-1, new KeyValuePair<string, object?>("kind", kind));
}
