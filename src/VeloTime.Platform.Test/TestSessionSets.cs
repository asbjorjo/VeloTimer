using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

/// <summary>
/// Sets for fake session services, split as Statistics does (a sample or gap of 2 minutes or more ends a set), with one
/// speed point per moving sample. Statistics' own rules (invalid efforts, averaging) are tested in Statistics.Api.Test.
/// </summary>
internal static class TestSessionSets
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);

    /// <param name="invalid">Samples Statistics would leave out of top speed and the speed line (invalid efforts).</param>
    public static RiderSessionSetsDTO From(IEnumerable<RiderSessionSampleDTO> samples, IReadOnlyList<RiderFlyingEffortDTO>? flying = null,
        Func<RiderSessionSampleDTO, bool>? invalid = null)
    {
        invalid ??= _ => false;
        var sets = new List<RiderSessionSetDTO>();
        var current = new List<RiderSessionSampleDTO>();
        TimeSpan? breakBefore = null;
        DateTimeOffset? previousEnd = null;
        void Close()
        {
            if (current.Count == 0) return;
            sets.Add(new(sets.Count + 1, current[0].TimeStart, current[^1].TimeEnd, current.Sum(s => s.DistanceMetres),
                current.Where(s => !invalid(s)).Select(s => (double?)s.Speed).Max(), breakBefore, current.Count, current.Where(s => !invalid(s)).Select(s => new RiderSessionSpeedPointDTO(s.TimeEnd, s.Speed)).ToList()));
            current.Clear();
        }
        foreach (var sample in samples.OrderBy(s => s.TimeStart))
        {
            var gap = previousEnd is { } end && sample.TimeStart > end ? sample.TimeStart - end : TimeSpan.Zero;
            previousEnd = sample.TimeEnd;
            if (sample.Duration >= Pause) { Close(); breakBefore = gap + sample.Duration; continue; }
            if (gap >= Pause) { Close(); breakBefore = gap; }
            current.Add(sample);
        }
        Close();
        return new(sets, flying ?? [], false);
    }

    /// <summary>The samples wholly inside the range, as the ranged sample read returns them.</summary>
    public static RiderSessionSamplesDTO Inside(IEnumerable<RiderSessionSampleDTO> samples, DateTimeOffset from, DateTimeOffset to) =>
        new(samples.Where(s => s.TimeStart >= from && s.TimeEnd <= to).OrderBy(s => s.TimeStart).ToList(), false);
}
