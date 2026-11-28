using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Model;

namespace VeloTime.Agent.Replay;

/// <summary>
/// A half-open range [<paramref name="FromUtc"/>, <paramref name="ToUtc"/>) of passing time to read again, optionally
/// limited to <paramref name="LoopIds"/> (only passed when the source advertised <c>SupportsLoopFilter</c>).
/// </summary>
public sealed record PassingReplayRange(DateTime FromUtc, DateTime ToUtc, IReadOnlyList<string>? LoopIds);

/// <summary>
/// Implemented by hardware agents that can read passing history from the decoder or timing server behind them, so an
/// admin can run a <c>Source</c> replay (see <c>docs/passing-replay-plan.md</c>). Optional: register at most one
/// implementation as a singleton (<c>services.AddSingleton&lt;IPassingReplaySource, MySource&gt;()</c>). The shared
/// library then advertises the <c>Source</c> mode from <see cref="Describe"/>, checks requests against it, and runs
/// them: every passing read is stored in <c>agent.passing</c> if absent and published with the replay's
/// <c>ReplayRequestId</c>, in chunks behind live passings.
/// </summary>
/// <remarks>
/// <para>
/// The library does not call <see cref="ReadAsync"/> for a request while the agent is paused (it rejects it as
/// <c>Paused</c>), and stops pulling between chunks when a pause arrives during a replay, so the source needs no pause
/// handling of its own. An enumeration may therefore sit idle for as long as the pause lasts.
/// </para>
/// A passing read here must get the same <see cref="Passing.Id"/> it got when it was read live: derive it with
/// <see cref="Identity.PassingId"/> from fields the source returns identically on live and replay reads. Otherwise every
/// replayed passing becomes a <c>DuplicateObservation</c> conflict in Timing.
/// </remarks>
public interface IPassingReplaySource
{
    /// <summary>
    /// The current limits of the source, with <see cref="PassingReplayCapability.Mode"/> set to
    /// <c>PassingReplayModes.Source</c>, or <c>null</c> while the source cannot replay (for example the decoder is
    /// disconnected). Called for every capability report, so keep it cheap.
    /// </summary>
    PassingReplayCapability? Describe();

    /// <summary>
    /// Reads every record in <paramref name="range"/> from the source: a passing, or with
    /// <see cref="PassingReplayItem.Reject"/> a record the agent cannot map, so the replay counts it as rejected instead of
    /// dropping it silently. Passings outside the range or its loop filter are dropped. The order is free unless
    /// <see cref="ReadsInTimeOrder"/> is true. Read lazily: the replay pulls one chunk at a time, so a long range never
    /// needs to fit in memory.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Ending.</b> The source must end the enumeration itself once the range is covered. A decoder or server with no
    /// end-of-replay signal needs its own idle timeout (for example: no record for 30 seconds after the last one).
    /// As a safety net the replay cancels <paramref name="cancellationToken"/> after <c>Agent:Replay:SourceMaxDuration</c>
    /// (see <see cref="ReplayOptions.SourceMaxDuration"/>), publishes what was read and fails with reason
    /// <c>Timeout</c>. The same token is cancelled at shutdown. Honour it; a source that does not is abandoned.
    /// </para>
    /// <para>
    /// <b>Failures.</b> Throw <see cref="PassingReplaySourceUnavailableException"/>, before or during enumeration, when
    /// the source is not reachable; the replay fails with reason <c>SourceUnavailable</c>. Any other exception fails it
    /// with the exception message as the reason. In both cases every passing yielded before the exception is published
    /// (publishing is idempotent), and the replay is not resumed: an admin starts a new one.
    /// </para>
    /// </remarks>
    IAsyncEnumerable<PassingReplayItem> ReadAsync(PassingReplayRange range, CancellationToken cancellationToken);

    /// <summary>
    /// True when <see cref="ReadAsync"/> returns passings in ascending <see cref="Passing.Time"/> (ties in any order).
    /// The replay then saves a checkpoint with every chunk, and a replay interrupted by a restart continues after the
    /// last complete passing time instead of from the start. Database-backed sources with a long history should say
    /// yes (keyset paging by time and a unique key is enough). If a source says yes and then goes back in time, the
    /// checkpoint is dropped for that run and a restart begins again from the start.
    /// </summary>
    bool ReadsInTimeOrder => false;

    /// <summary>Raised when <see cref="Describe"/> would return something different, so a new report is sent.</summary>
    event EventHandler? CapabilityChanged;
}
