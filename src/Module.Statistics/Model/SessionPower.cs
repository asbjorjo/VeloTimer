namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// The power bests of one riding session, worked out from the device recordings of its rider when a recording or the
/// session changes (api/device-recording-contract.md "Power bests"), so a rider's bests are read without their device
/// records. Every session overlapping a recording has a row, with empty arrays when there is no power inside it; that tells
/// "nothing to show" from "not worked out yet". Written only by <see cref="Service.DeviceData.SessionPowerBests"/>, and
/// safe to delete: the processor's sweep works missing rows out again.
/// </summary>
public class SessionPower
{
    /// <summary>The <see cref="RidingSession"/>; no foreign key, as for samples and entries.</summary>
    public Guid SessionId { get; init; }
    /// <summary>The session's rider when this was worked out. Read only for that rider.</summary>
    public Guid UserId { get; init; }
    /// <summary>The session's window when this was worked out (UTC); a different window now makes the row stale.</summary>
    public DateTime TimeStart { get; init; }
    public DateTime TimeEnd { get; init; }
    public DateTime ComputedAt { get; init; }
    /// <summary>Seconds, ascending. <see cref="Watts"/> and <see cref="Starts"/> have one value for each.</summary>
    public int[] Durations { get; init; } = [];
    /// <summary>The best average power over each duration.</summary>
    public double[] Watts { get; init; } = [];
    /// <summary>When each best began, on the device's clock (UTC).</summary>
    public DateTime[] Starts { get; init; } = [];
}
