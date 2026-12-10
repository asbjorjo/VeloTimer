namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>
/// The order in which the recompute worker claims transponder requests (production cluster plan, Part 3): live
/// passings first, then configuration and admin work, then replays. The database stores it as
/// <c>recompute_request.claim_priority</c> so the claim reads the first row of an index instead of sorting the queue.
/// </summary>
public static class RecomputeClaimOrder
{
    /// <summary>The generated column's expression over the stored reason name.</summary>
    public const string PrioritySql = "CASE reason WHEN 'Passing' THEN 0 WHEN 'Replay' THEN 2 ELSE 1 END";

    /// <summary>Priority of live passings; everything above it is background work.</summary>
    public const int Live = 0;

    /// <summary>Lowest priority (replayed passings).</summary>
    public const int Lowest = 2;

    /// <summary>The claim_priority the database derives from <paramref name="reason"/> (<see cref="PrioritySql"/>).</summary>
    public static int Priority(Model.RecomputeReason reason) => reason switch
    {
        Model.RecomputeReason.Passing => Live,
        Model.RecomputeReason.Replay => Lowest,
        _ => Live + 1
    };

    /// <summary>The inclusive claim_priority range a worker with this scope claims.</summary>
    public static (int Min, int Max) Range(RecomputeClaimScope scope) => scope switch
    {
        RecomputeClaimScope.Live => (Live, Live),
        RecomputeClaimScope.Background => (Live + 1, Lowest),
        _ => (Live, Lowest)
    };
}

/// <summary>
/// Which recompute requests a worker claims (docs/production-cluster-plan.md Part 3). Production keeps long
/// configuration, admin, migration and replay recomputes off the live processor so they never delay live riders.
/// </summary>
public enum RecomputeClaimScope
{
    /// <summary>Every request, live passings first. For a host that runs without a background lane.</summary>
    All,

    /// <summary>Only requests caused by live passings.</summary>
    Live,

    /// <summary>Everything except live passings: configuration, definition, manual (jobs, migrations) and replays.</summary>
    Background
}
