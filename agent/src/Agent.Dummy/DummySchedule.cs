using System.Globalization;
using VeloTime.Agent.Identity;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Model;

namespace VeloTime.Agent.Dummy;

/// <summary>Settings for the dummy agent, bound from <c>Dummy</c>.</summary>
internal sealed class DummyOptions
{
    public const string Section = "Dummy";

    /// <summary><c>Cycling</c> (default) or <c>Skating</c>: which <see cref="DummyProfile"/> the dummy sends.</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "Profile", Description = "Cycling sends a velodrome, Skating a 400 m ice oval.")]
    [System.ComponentModel.DataAnnotations.AllowedValues(nameof(DummyProfile.Cycling), nameof(DummyProfile.Skating))]
    [VeloTime.Agent.Configuration.RestartRequired]
    public string Profile { get; set; } = nameof(DummyProfile.Cycling);
}

/// <summary>What the dummy decoder simulates: its loops, transponders and lap pace.</summary>
/// <param name="Loops">Loop IDs in course order, evenly spaced around one lap.</param>
/// <param name="Transponders">One transponder per rider or skater.</param>
/// <param name="FirstLap">Lap time of the fastest one.</param>
/// <param name="LapStep">How much slower each next one laps.</param>
internal sealed record DummyProfile(string Name, string[] Loops, string[] Transponders, TimeSpan FirstLap, TimeSpan LapStep)
{
    /// <summary>The velodrome: three loops, 20 s laps and up (Bootstrap's x2-sola-dev does not map these loops).</summary>
    public static DummyProfile Cycling { get; } = new(nameof(Cycling), ["dummy-loop-1", "dummy-loop-2", "dummy-loop-3"],
        // Valid ProChip IDs (106187718 is printed HT-24422).
        ["106187718", "106187719", "106187720", "106187721", "106187722"], TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(2));

    /// <summary>
    /// The 400 m ice oval Bootstrap seeds as p3-oval-dev at "Dev Ice Oval": four loops 100 m apart (oval-0 is the
    /// finish), skaters lapping in 30 s and up. Other transponders than the cyclists, so nobody is in two places.
    /// </summary>
    public static DummyProfile Skating { get; } = new(nameof(Skating), ["oval-0", "oval-1", "oval-2", "oval-3"],
        ["106187730", "106187731", "106187732", "106187733", "106187734"], TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1.5));

    /// <summary>The named profile, case-insensitive; anything else is a startup error.</summary>
    public static DummyProfile For(string? name) =>
        string.IsNullOrEmpty(name) || name.Equals(nameof(Cycling), StringComparison.OrdinalIgnoreCase) ? Cycling
        : name.Equals(nameof(Skating), StringComparison.OrdinalIgnoreCase) ? Skating
        : throw new InvalidOperationException($"Unknown Dummy:Profile '{name}'; use Cycling or Skating.");
}

/// <summary>
/// The dummy "decoder": a fixed, deterministic timetable of passings. Each rider laps at a steady pace over the
/// profile's loops and rides 40 minutes of every hour. Times, signal values and IDs are a pure function of the clock, so the live
/// worker and the fake replay source produce exactly the same passings, and a <c>Source</c> replay of a period the
/// dummy was running is all duplicates in Timing while a period it was down is recorded.
/// </summary>
internal static class DummySchedule
{
    public static readonly string[] Loops = DummyProfile.Cycling.Loops;
    public static readonly string[] Transponders = DummyProfile.Cycling.Transponders;

    private static readonly DateTime Origin = DateTime.UnixEpoch;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private static readonly TimeSpan RidingPerHour = TimeSpan.FromMinutes(40);

    private const double WeakReadProbability = 0.08;
    private const double NominalStrength = 120;
    private const double LowStrengthThreshold = 70;
    private const int NominalHits = 40;
    private const int LowHitsThreshold = 12;

    /// <summary>Lap time of rider <paramref name="rider"/>: the profile's first lap, one step slower for each next one.</summary>
    private static long LapTicks(DummyProfile profile, int rider) => (profile.FirstLap + profile.LapStep * rider).Ticks;

    /// <summary>
    /// Every passing with a time in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), in time order, for
    /// <paramref name="profile"/> (cycling when null).
    /// </summary>
    public static IEnumerable<Passing> Between(DateTime fromUtc, DateTime toUtc, DummyProfile? profile = null)
    {
        profile ??= DummyProfile.Cycling;
        for (var start = fromUtc; start < toUtc; start += Window)
        {
            var end = start + Window < toUtc ? start + Window : toUtc;
            var window = new List<Passing>();
            for (var rider = 0; rider < profile.Transponders.Length; rider++) window.AddRange(ForRider(profile, rider, start, end));
            foreach (var passing in window.OrderBy(p => p.Time).ThenBy(p => p.TransponderId)) yield return passing;
        }
    }

    private static IEnumerable<Passing> ForRider(DummyProfile profile, int rider, DateTime fromUtc, DateTime toUtc)
    {
        var loops = profile.Loops;
        var lap = LapTicks(profile, rider);
        // One lap of margin each side covers the per-loop offsets and the jitter.
        var first = Math.Max(0, (fromUtc - Origin).Ticks / lap - 1);
        var last = (toUtc - Origin).Ticks / lap + 1;
        for (var n = first; n <= last; n++)
        {
            var lapStart = Origin.AddTicks(n * lap);
            if (!Riding(rider, lapStart)) continue;
            for (var loop = 0; loop < loops.Length; loop++)
            {
                var random = new Random(Seed(rider, n, loop));
                // Up to ±0.3 s of jitter, far less than the third of a lap between loops, so a rider's order holds.
                var jitter = (long)((random.NextDouble() - 0.5) * TimeSpan.FromSeconds(0.6).Ticks);
                // Millisecond resolution, like a decoder, so the time round-trips through every store unchanged.
                var ticks = n * lap + loop * lap / loops.Length + jitter;
                var time = Origin.AddTicks(ticks - ticks % TimeSpan.TicksPerMillisecond);
                if (time < fromUtc || time >= toUtc) continue;
                yield return Create(profile.Transponders[rider], loops[loop], DateTime.SpecifyKind(time, DateTimeKind.Utc), random);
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
