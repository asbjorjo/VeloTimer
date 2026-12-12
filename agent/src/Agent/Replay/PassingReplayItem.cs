using VeloTime.Agent.Model;

namespace VeloTime.Agent.Replay;

/// <summary>
/// One record a <see cref="IPassingReplaySource"/> read: either a <see cref="Passing"/> to store and publish, or a
/// record the agent could not map to a passing, with the reason. A <see cref="Passing"/> converts implicitly, so a
/// source can <c>yield return passing;</c>.
/// </summary>
public readonly record struct PassingReplayItem
{
    private PassingReplayItem(Passing? passing, string? rejectReason)
    {
        Passing = passing;
        RejectReason = rejectReason;
    }

    /// <summary>The passing read, or null for a reject.</summary>
    public Passing? Passing { get; }

    /// <summary>Why the agent could not map the record, or null for a passing.</summary>
    public string? RejectReason { get; }

    public bool IsRejected => Passing is null;

    /// <summary>A passing to store and publish.</summary>
    public static PassingReplayItem Of(Passing passing) => new(passing ?? throw new ArgumentNullException(nameof(passing)), null);

    /// <summary>
    /// A record the source read but the agent cannot turn into a passing, such as a P3 passing without a passing number
    /// or an X2 passing on a loop with an unknown setup. It is counted in <c>PassingReplayStatusV1.Rejected</c> and the
    /// reasons are logged, so the replay history shows the replay was incomplete. Keep <paramref name="reason"/> short
    /// and stable (it is grouped by its exact text).
    /// </summary>
    public static PassingReplayItem Reject(string reason) =>
        new(null, string.IsNullOrWhiteSpace(reason) ? throw new ArgumentException("A reject needs a reason.", nameof(reason)) : reason);

    public static implicit operator PassingReplayItem(Passing passing) => Of(passing);
}

/// <summary>
/// Thrown by <see cref="IPassingReplaySource.ReadAsync"/>, before or during enumeration, when the timing source is not
/// reachable (for example the decoder's TCP connection closed). The replay then fails with reason
/// <c>SourceUnavailable</c>, which tells the admin to retry later, instead of a generic failure. Passings yielded before
/// it are published.
/// </summary>
public class PassingReplaySourceUnavailableException : Exception
{
    public PassingReplaySourceUnavailableException() : base("The timing source is not available.") { }
    public PassingReplaySourceUnavailableException(string message) : base(message) { }
    public PassingReplaySourceUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}
