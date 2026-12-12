namespace VeloTime.Agent.Legacy;

/// <summary>One v1 <c>velotimer.passing</c> row with its transponder and loop.</summary>
/// <param name="Id">v1 <c>passing.id</c>; the keyset tie-breaker and the hardware passing ID.</param>
/// <param name="TimeUtc">v1 <c>passing.time</c> (timestamptz, so UTC).</param>
/// <param name="TimingSystem">v1 <c>transponder.timing_system</c>, for example <c>Mylaps_X2</c>.</param>
/// <param name="TransponderSystemId">v1 <c>transponder.system_id</c>: the numeric MYLAPS chip ID as text.</param>
/// <param name="LoopId">v1 <c>timing_loop.loop_id</c>: the decoder loop number.</param>
internal sealed record LegacyPassingRow(long Id, DateTime TimeUtc, string TimingSystem, string TransponderSystemId, int LoopId);

/// <summary>One v1 <c>velotimer.timing_loop</c> of the replayed track.</summary>
internal sealed record LegacyLoop(int LoopId, string? Description, double Distance);

/// <summary>Where the previous page ended, in (<c>time</c>, <c>id</c>) order.</summary>
internal readonly record struct LegacyKeyset(DateTime TimeUtc, long Id);

/// <summary>The legacy track and the time span its passings cover.</summary>
internal sealed record LegacyTrack(string Slug, string Name, IReadOnlyList<LegacyLoop> Loops, DateTime? OldestPassingUtc);
