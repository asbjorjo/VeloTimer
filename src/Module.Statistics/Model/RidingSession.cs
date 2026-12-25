using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// One transponder's maximal run of resolved passings at one facility, in one sport, with no gap of the sport's
/// session gap or more (plan §3.2, docs/multi-sport-plan.md). Derived and replaced by the recompute worker in the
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
    /// <summary>Sum of the session's sample durations, leaving out samples of
    /// <see cref="Service.Recompute.SessionBuilder.MovingPause"/> or longer (stops on the infield).</summary>
    public TimeSpan MovingTime { get; set; }
    /// <summary>Fastest sample speed in metres per second; 0 when the session has no samples.</summary>
    public double MaxSpeed { get; set; }
    /// <summary>Valid Simple and Multi entries derived in the session. Riders only see sessions with at least one.</summary>
    public int ValidEntryCount { get; set; }
    /// <summary>The facility's sport during the session; a change of sport ends a session.</summary>
    public SportType SportType { get; set; } = SportProfiles.DefaultSport;
    /// <summary>The session gap at the session's last passing: the session stays open (live) until this long after <see cref="TimeEnd"/>.</summary>
    public TimeSpan SessionGap { get; set; } = SportProfiles.DefaultSessionGap;
    /// <summary>The transponder's owner at <see cref="TimeStart"/>; null when the transponder had none.</summary>
    public Guid? StatsProfileUserId { get; set; }
    /// <summary>
    /// When the transponder stopped being the owner's, if that was before <see cref="TimeEnd"/>; otherwise null. Passings
    /// after it are someone else's, though the session stays with the earlier owner. The totals here are of the whole
    /// session; reads for the owner work out their part.
    /// </summary>
    public DateTime? OwnedUntil { get; set; }
}
