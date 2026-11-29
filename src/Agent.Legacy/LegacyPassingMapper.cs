using System.Globalization;
using VeloTime.Agent.Identity;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Model;
using VeloTime.Agent.Replay;

namespace VeloTime.Agent.Legacy;

/// <summary>Turns v1 rows into agent passings. Pure, so the mapping and the IDs are easy to pin in tests.</summary>
internal static class LegacyPassingMapper
{
    /// <summary>
    /// The agent type passed to <see cref="PassingId"/> and reported in capabilities. Never rename it: every passing ID
    /// depends on it, and a changed ID turns a re-run into Timing conflicts.
    /// </summary>
    public const string AgentType = "VeloTimerV1";

    /// <summary>The only v1 timing system; its chips are MYLAPS ProChips.</summary>
    public const string MylapsX2 = "Mylaps_X2";

    /// <summary>The v1 loop number as the v2 timing point system ID.</summary>
    public static string LoopId(int loopId) => loopId.ToString(CultureInfo.InvariantCulture);

    public static PassingReplayItem Map(LegacyPassingRow row, string trackSlug)
    {
        if (!string.Equals(row.TimingSystem, MylapsX2, StringComparison.Ordinal))
            return PassingReplayItem.Reject($"Unsupported v1 timing system {row.TimingSystem}");

        var loopId = LoopId(row.LoopId);
        return new Passing
        {
            Id = CreateId(trackSlug, loopId, row.TransponderSystemId, row.TimeUtc),
            Time = row.TimeUtc,
            TransponderType = TransponderTypes.MylapsProChip,
            TransponderId = row.TransponderSystemId,
            LoopId = loopId,
            HardwarePassingId = row.Id.ToString(CultureInfo.InvariantCulture)
        };
    }

    /// <summary>
    /// The passing ID from the fields v1's unique key (<c>time</c>, <c>transponder_id</c>, <c>loop_id</c>) covers, never
    /// from row IDs, so the IDs survive a dump and restore of the v1 database. The encoding is fixed.
    /// </summary>
    public static Guid CreateId(string trackSlug, string loopId, string transponderSystemId, DateTime timeUtc) =>
        PassingId.Create(AgentType, trackSlug, loopId, transponderSystemId,
            timeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
}
