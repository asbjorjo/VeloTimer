namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// One transponder's maximal run of resolved passings at one facility with no gap of
/// <c>Statistics:Recompute:SessionGap</c> or more (plan §3.2). Derived and replaced by the recompute worker in the
/// same transaction as the session's samples and entries. <see cref="Id"/> is deterministic over the first
/// passing, so a session keeps its ID while it grows at the tail, and a late passing that merges or splits
/// sessions replaces exactly the rows it changes.
/// </summary>
public class RidingSession
{
    public Guid Id { get; init; }
    public Guid TransponderId { get; init; }
    public Guid FacilityId { get; set; }
    public Guid StartPassingId { get; init; }
    public Guid EndPassingId { get; set; }
    public DateTime TimeStart { get; set; }
    public DateTime TimeEnd { get; set; }
    /// <summary>Resolved passings in the session, after same-instant duplicates on one timing point are collapsed.</summary>
    public int PassingCount { get; set; }
    /// <summary>Samples derived from the session (pairs with a zero duration or no compatible layout are not counted).</summary>
    public int SampleCount { get; set; }
    /// <summary>Sum of the session's sample distances, in metres.</summary>
    public double DistanceMetres { get; set; }
}
