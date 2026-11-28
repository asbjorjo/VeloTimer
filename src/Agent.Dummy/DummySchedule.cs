using System.Globalization;
using VeloTime.Agent.Identity;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Model;

namespace VeloTime.Agent.Dummy;

/// <summary>
/// The dummy "decoder": a fixed, deterministic timetable of passings. Each rider laps at a steady pace over the three
/// loops and rides 40 minutes of every hour. Times, signal values and IDs are a pure function of the clock, so the live
/// worker and the fake replay source produce exactly the same passings, and a <c>Source</c> replay of a period the
/// dummy was running is all duplicates in Timing while a period it was down is recorded.
/// </summary>
internal static class DummySchedule
{
    public static readonly string[] Loops = ["dummy-loop-1", "dummy-loop-2", "dummy-loop-3"];
    // Valid ProChip IDs (106187718 is printed HT-24422).
    public static readonly string[] Transponders = ["106187718", "106187719", "106187720", "106187721", "106187722"];

    private static readonly DateTime Origin = DateTime.UnixEpoch;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private static readonly TimeSpan RidingPerHour = TimeSpan.FromMinutes(40);

    private const double WeakReadProbability = 0.08;
    private const double NominalStrength = 120;
    private const double LowStrengthThreshold = 70;
    private const int NominalHits = 40;
    private const int LowHitsThreshold = 12;

    /// <summary>Lap time of rider <paramref name="rider"/>: 20 s for the first, 2 s slower for each next one.</summary>
    private static long LapTicks(int rider) => TimeSpan.FromSeconds(20 + 2 * rider).Ticks;

    /// <summary>Every passing with a time in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), in time order.</summary>
    public static IEnumerable<Passing> Between(DateTime fromUtc, DateTime toUtc)
    {
        for (var start = fromUtc; start < toUtc; start += Window)
        {
            var end = start + Window < toUtc ? start + Window : toUtc;
            var window = new List<Passing>();
            for (var rider = 0; rider < Transponders.Length; rider++) window.AddRange(ForRider(rider, start, end));
            foreach (var passing in window.OrderBy(p => p.Time).ThenBy(p => p.TransponderId)) yield return passing;
        }
    }

    private static IEnumerable<Passing> ForRider(int rider, DateTime fromUtc, DateTime toUtc)
    {
        var lap = LapTicks(rider);
        // One lap of margin each side covers the per-loop offsets and the jitter.
        var first = Math.Max(0, (fromUtc - Origin).Ticks / lap - 1);
        var last = (toUtc - Origin).Ticks / lap + 1;
        for (var n = first; n <= last; n++)
        {
            var lapStart = Origin.AddTicks(n * lap);
            if (!Riding(rider, lapStart)) continue;
            for (var loop = 0; loop < Loops.Length; loop++)
            {
                var random = new Random(Seed(rider, n, loop));
                // Up to ±0.3 s of jitter, far less than the third of a lap between loops, so a rider's order holds.
                var jitter = (long)((random.NextDouble() - 0.5) * TimeSpan.FromSeconds(0.6).Ticks);
                // Millisecond resolution, like a decoder, so the time round-trips through every store unchanged.
                var ticks = n * lap + loop * lap / Loops.Length + jitter;
                var time = Origin.AddTicks(ticks - ticks % TimeSpan.TicksPerMillisecond);
                if (time < fromUtc || time >= toUtc) continue;
                yield return Create(Transponders[rider], Loops[loop], DateTime.SpecifyKind(time, DateTimeKind.Utc), random);
            }
        }
    }

    private static bool Riding(int rider, DateTime lapStart)
    {
        // Riders start their hour 12 minutes apart, so some are always out.
        var minute = (lapStart - Origin + TimeSpan.FromMinutes(12 * rider)).Ticks % TimeSpan.TicksPerHour;
        return minute < RidingPerHour.Ticks;
    }

    // Not HashCode.Combine: that is randomized per process, and the seed must be the same in every run.
    private static int Seed(int rider, long lap, int loop) =>
        unchecked((int)(lap * 2654435761L ^ rider * 40503L ^ loop * 97L));

    private static Passing Create(string transponder, string loop, DateTime time, Random random)
    {
        var weak = random.NextDouble() < WeakReadProbability;
        var strength = weak
            ? LowStrengthThreshold * (0.6 + 0.4 * random.NextDouble())
            : NominalStrength + 20 * (random.NextDouble() - 0.5);
        var hits = weak && random.NextDouble() < 0.5
            ? random.Next(4, LowHitsThreshold)
            : NominalHits + random.Next(-8, 9);
        return new Passing
        {
            Id = PassingId.Create("Dummy", transponder, loop, time.ToString("O", CultureInfo.InvariantCulture)),
            Time = time,
            TransponderType = TransponderTypes.MylapsProChip,
            TransponderId = transponder,
            LoopId = loop,
            Strength = Math.Round(strength, 1),
            Hits = hits,
            LowStrength = strength < LowStrengthThreshold,
            LowHits = hits < LowHitsThreshold,
            LowBattery = random.NextDouble() < 0.01
        };
    }
}
