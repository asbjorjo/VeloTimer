using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>
/// Average power over a result, a part or a passing pair, from the session's device samples
/// (api/device-recording-contract.md). Device samples are about a second apart and never fall on the passings, so the power
/// is interpolated between samples and averaged over time; coasting (0 W) counts.
/// </summary>
public sealed class DevicePower
{
    /// <summary>Power is not interpolated over a longer gap between samples (as for device distance).</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);
    /// <summary>The share of a span that may lack power before it has no average.</summary>
    private const double MaxMissingShare = 0.2;

    public static DevicePower None { get; } = new([]);

    private readonly DateTimeOffset[] _times;
    private readonly int[] _watts;
    private readonly int?[] _cadence;

    public DevicePower(IEnumerable<DeviceSampleDTO> samples)
    {
        var present = samples.Where(s => s.Power.HasValue).OrderBy(s => s.Time).ToList();
        _times = present.Select(s => s.Time).ToArray();
        _watts = present.Select(s => s.Power!.Value).ToArray();
        _cadence = present.Select(s => s.Cadence).ToArray();
    }

    /// <summary>The average power in watts from <paramref name="start"/> to <paramref name="end"/>, or null when the device
    /// recorded none or too little of it (at most a fifth, or one second of a short span, may be missing, and never more than half).</summary>
    public double? Average(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start || _times.Length < 2) return null;
        var found = Array.BinarySearch(_times, start);
        double joules = 0, covered = 0;
        for (var i = Math.Max(0, found >= 0 ? found : ~found - 1); i < _times.Length - 1 && _times[i] < end; i++)
        {
            var gap = _times[i + 1] - _times[i];
            if (gap <= TimeSpan.Zero || gap > MaxGap) continue;
            var from = _times[i] > start ? _times[i] : start;
            var to = _times[i + 1] < end ? _times[i + 1] : end;
            if (to <= from) continue;
            // Power is linear between the two samples, so its mean over the overlap is the value in the middle of it.
            var middle = ((from - _times[i]) + (to - from) / 2) / gap;
            var seconds = (to - from).TotalSeconds;
            joules += (_watts[i] + (_watts[i + 1] - _watts[i]) * middle) * seconds;
            covered += seconds;
        }
        var duration = (end - start).TotalSeconds;
        var enough = covered >= duration / 2 && duration - covered <= Math.Max(1, duration * MaxMissingShare);
        return enough ? joules / covered : null;
    }

    /// <summary>The highest recorded second from <paramref name="start"/> to <paramref name="end"/> with the cadence there, or
    /// null when too little of it has power (as <see cref="Average"/>), since the peak may then be missing.</summary>
    public (int Watts, int? Cadence)? Peak(DateTimeOffset start, DateTimeOffset end)
    {
        if (Average(start, end) is null) return null;
        var inside = Inside(start, end).ToList();
        if (inside.Count == 0) return null;
        var peak = inside.MaxBy(i => _watts[i]);
        return (_watts[peak], _cadence[peak]);
    }

    /// <summary>The highest cadence recorded with the power from <paramref name="start"/> to <paramref name="end"/>.</summary>
    public int? MaxCadence(DateTimeOffset start, DateTimeOffset end) => Inside(start, end).Max(i => _cadence[i]);

    private IEnumerable<int> Inside(DateTimeOffset start, DateTimeOffset end)
    {
        var found = Array.BinarySearch(_times, start);
        for (var i = found >= 0 ? found : ~found; i < _times.Length && _times[i] <= end; i++) yield return i;
    }
}
