using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>
/// A sprint's power from the rider's device, next to its breakdown (docs/power-analysis-plan.md, sprint detail): the peak
/// from the start of the lead-in lap (without one the entry, or the result) to the finish, as the jump comes before the timed part,
/// with the cadence there, the average
/// over each part, and the power lost from the first to the final part. Values the device did not record are null.
/// </summary>
public sealed record SprintPower(double? Peak, int? CadenceAtPeak, int? MaxCadence, double? LeadIn, double? Entry, double? FirstPart, double? FinalPart)
{
    /// <summary>1 - final / first, as the speed's drop-off; negative when the final part was harder.</summary>
    public double? Fade => FirstPart is > 0 and var first && FinalPart is { } final ? 1 - final / first : null;

    /// <summary>The power of <paramref name="entry"/>'s sprint, or null when the device recorded none of it.</summary>
    public static SprintPower? For(RiderSessionEntryDTO entry, StatisticsSprintBreakdownDTO breakdown, DevicePower power)
    {
        // The parts join end to start: lead-in, entry, then the result, whose own parts split at the drop-off point.
        var entryStart = entry.TimeStart - (breakdown.Entry?.Duration ?? TimeSpan.Zero);
        var leadInStart = entryStart - (breakdown.Entry is null ? TimeSpan.Zero : breakdown.LeadIn?.Duration ?? TimeSpan.Zero);
        var peak = power.Peak(leadInStart, entry.TimeEnd);
        var result = new SprintPower(peak?.Watts, peak?.Cadence, peak is null ? null : power.MaxCadence(leadInStart, entry.TimeEnd),
            leadInStart < entryStart ? power.Average(leadInStart, entryStart) : null,
            entryStart < entry.TimeStart ? power.Average(entryStart, entry.TimeStart) : null,
            breakdown.FirstPart is { } first ? power.Average(entry.TimeStart, entry.TimeStart + first.Duration) : null,
            breakdown.FinalPart is { } final ? power.Average(entry.TimeEnd - final.Duration, entry.TimeEnd) : null);
        return result is { Peak: null, FirstPart: null, FinalPart: null } ? null : result;
    }
}
