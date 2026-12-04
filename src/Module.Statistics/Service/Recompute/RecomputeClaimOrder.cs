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
}
