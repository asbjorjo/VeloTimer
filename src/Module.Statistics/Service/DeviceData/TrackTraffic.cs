namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>
/// The other transponders' passings around a rider: tells whether somebody was just ahead at a timing loop and how many
/// were on the track. A rider without a transponder is invisible here. Never says who: only the count and the flag leave it.
/// </summary>
public sealed class TrackTraffic
{
    private readonly Dictionary<Guid, DateTime[]> byPoint;
    private readonly (DateTime Time, Guid Transponder)[] all;

    public TrackTraffic(IEnumerable<(Guid Point, DateTime Time, Guid Transponder)> others)
    {
        var ordered = others.OrderBy(o => o.Time).ToList();
        byPoint = ordered.GroupBy(o => o.Point).ToDictionary(g => g.Key, g => g.Select(o => o.Time).ToArray());
        all = ordered.Select(o => (o.Time, o.Transponder)).ToArray();
    }

    /// <summary>Somebody passed the loop at most <see cref="SteadyEfforts.ShelterSeconds"/> before <paramref name="time"/>.</summary>
    public bool JustAhead(Guid point, DateTime time)
    {
        if (!byPoint.TryGetValue(point, out var times)) return false;
        var i = Array.BinarySearch(times, time);
        if (i < 0) i = ~i;
        while (i > 0 && times[i - 1] == time) i--; // side by side is not ahead
        return i > 0 && (time - times[i - 1]).TotalSeconds <= SteadyEfforts.ShelterSeconds;
    }

    /// <summary>Other transponders timed between two times.</summary>
    public int Riders(DateTime start, DateTime end) =>
        all.Where(o => o.Time >= start && o.Time <= end).Select(o => o.Transponder).Distinct().Count();
}
