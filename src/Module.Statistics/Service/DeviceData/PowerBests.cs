namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>The highest average power held for <paramref name="Duration"/>, and when that stretch began.</summary>
public readonly record struct PowerBest(TimeSpan Duration, double Watts, DateTime Start);

/// <summary>
/// The best average power per duration in one riding session (api/device-recording-contract.md "Power bests"), from the
/// recorded seconds of the rider's devices on the devices' own clock. Add recordings oldest upload first: the latest upload with
/// power wins for its seconds, as for the session's samples. Coasting counts, short gaps are interpolated and longer ones
/// count as 0 W, so missing data never raises a best. Pure: no storage, no clock.
/// </summary>
public sealed class PowerBests
{
    /// <summary>Peak (one second), 5, 15 and 30 seconds, 1, 5 and 20 minutes.</summary>
    public static readonly IReadOnlyList<TimeSpan> Durations =
    [
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(20)
    ];

    private readonly Dictionary<long, (int Watts, int Order)> seconds = [];

    /// <summary>Adds one recorded second; where two recordings have power for the same second the higher <paramref name="order"/> wins.</summary>
    public void Add(DateTime time, int watts, int order)
    {
        var second = time.Ticks / TimeSpan.TicksPerSecond;
        if (watts < 0 || (seconds.TryGetValue(second, out var present) && present.Order > order)) return;
        seconds[second] = (watts, order);
    }

    /// <summary>One best per duration the recording is long enough for, shortest first; none without power.</summary>
    public IReadOnlyList<PowerBest> Compute()
    {
        if (seconds.Count == 0) return [];
        var times = seconds.Keys.Order().ToArray();
        var first = times[0];
        // Joules up to each second; every value holds for one second.
        var energy = new double[times[^1] - first + 2];
        long previous = first;
        foreach (var time in times)
        {
            double from = seconds[previous].Watts, to = seconds[time].Watts;
            var gap = time - previous;
            for (var t = previous + 1; t < time; t++)
            {
                var watts = gap <= DeviceCalibration.MaxDeviceGapSeconds ? from + (to - from) * (t - previous) / gap : 0;
                energy[t - first + 1] = energy[t - first] + watts;
            }
            energy[time - first + 1] = energy[time - first] + to;
            previous = time;
        }

        var bests = new List<PowerBest>(Durations.Count);
        foreach (var duration in Durations)
        {
            var length = (int)duration.TotalSeconds;
            double best = 0;
            var start = 0;
            for (var i = 0; i + length < energy.Length; i++)
            {
                var joules = energy[i + length] - energy[i];
                if (joules > best) (best, start) = (joules, i);
            }
            if (best > 0)
                bests.Add(new PowerBest(duration, best / length, new DateTime((first + start) * TimeSpan.TicksPerSecond, DateTimeKind.Utc)));
        }
        return bests;
    }
}
