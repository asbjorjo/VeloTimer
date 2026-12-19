using VeloTime.Module.Statistics.Api.Endpoints;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Sets, speed lines and flying efforts worked out on the server (docs/rider-sessions-plan.md, phase 5).</summary>
public sealed class RiderSessionSetsTests
{
    private static readonly DateTime Start = new(2026, 11, 28, 17, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Build_StartsANewSetAtEveryTrackExit()
    {
        // 20 min of 20 s laps, 5 min off, 5 min of laps, 5 min off, a flying 200 m (3½ laps), 10 min off, 1 lap.
        var ride = new Ride().Laps(60, 20).Off(300).Laps(15, 20).Off(300).Laps(4, 15).Off(600).Laps(1, 20);

        var sets = RiderSessionSets.Build(ride.Samples, [], false).Sets;

        Assert.Equal([1, 2, 3, 4], sets.Select(s => s.Number));
        Assert.Equal([1200d, 300, 60, 20], sets.Select(s => (s.End - s.Start).TotalSeconds));
        Assert.Equal([null, 300d, 300, 600], sets.Select(s => s.BreakBefore?.TotalSeconds));
        Assert.Equal(15000, sets[0].DistanceMetres);
        Assert.Equal(250 / 15.0, sets[2].MaxSpeed!.Value, 9);
        Assert.Equal(ride.Samples.Count - 3, sets.Sum(s => s.SampleCount)); // the three breaks belong to no set
        Assert.Equal([60, 15, 4, 1], sets.Select(s => s.Speed.Count));
    }

    [Fact]
    public void Build_TreatsAGapWithoutSamplesAsAnExitAndKeepsShortGapsInTheSet()
    {
        var ride = new Ride().Laps(3, 20).Gap(90).Laps(2, 20).Gap(150).Laps(2, 20);
        var sets = RiderSessionSets.Build(ride.Samples, [], false).Sets;
        Assert.Equal(2, sets.Count);
        Assert.Equal(5, sets[0].SampleCount);
        Assert.Equal(TimeSpan.FromSeconds(150), sets[1].BreakBefore);
        Assert.Empty(RiderSessionSets.Build([], [], false).Sets);
    }

    [Fact]
    public void Build_LeavesInvalidEffortsOutOfTopSpeedAndTheSpeedLine()
    {
        // A double read: a 3 s "lap" at 80 m/s inside a valid longer result.
        var ride = new Ride().Laps(1, 20).Add(3, 240).Laps(1, 20);
        var entries = new[]
        {
            new RiderSessionSets.EntryRow(Start.AddSeconds(20), Start.AddSeconds(23), false),
            new RiderSessionSets.EntryRow(Start, Start.AddSeconds(43), true),
        };

        var set = Assert.Single(RiderSessionSets.Build(ride.Samples, entries, false).Sets);

        Assert.Equal(12.5, set.MaxSpeed!.Value, 9);
        Assert.Equal([12.5, 12.5], set.Speed.Select(p => Math.Round(p.Speed, 9)));
        Assert.Equal(3, set.SampleCount); // the sample stays in the set and its passings
    }

    [Fact]
    public void Build_AveragesConsecutiveSamplesInLongSessions()
    {
        var ride = new Ride().Laps(RiderSessionSets.MaxSpeedPoints, 20).Off(300).Laps(RiderSessionSets.MaxSpeedPoints, 25);

        var sets = RiderSessionSets.Build(ride.Samples, [], false).Sets;

        Assert.Equal(RiderSessionSets.MaxSpeedPoints, sets.Sum(s => s.Speed.Count));
        Assert.All(sets[0].Speed, p => Assert.Equal(12.5, p.Speed, 9));
        Assert.All(sets[1].Speed, p => Assert.Equal(10, p.Speed, 9));
        Assert.Equal(sets[0].End, sets[0].Speed[^1].Time);
    }

    [Fact]
    public void FastestFlying_FindsTheFastestRunWithoutCrossingPauses()
    {
        // 250 m laps: two slow, a pause, then three fast ones.
        var ride = new Ride().Add(25, 250).Add(25, 250).Add(300, 10).Add(20, 250).Add(16, 250).Add(18, 250);

        var flying = RiderSessionSets.Build(ride.Samples, [], false).Flying;
        var half = Assert.Single(flying); // no 1 km run without the pause
        Assert.Equal(500, half.TargetMetres);
        Assert.Equal(500 / 34.0, half.SpeedMetresPerSecond, 9); // 16 s + 18 s
        Assert.Equal(TimeSpan.FromSeconds(34), half.Time);

        ride.Add(18, 250);
        var kilometre = RiderSessionSets.Build(ride.Samples, [], false).Flying.Single(f => f.TargetMetres == 1000);
        Assert.Equal(TimeSpan.FromSeconds(72), kilometre.Time); // 4 laps, 72 s
    }

    [Fact]
    public void FastestFlying_ProratesRunsThatOvershootTheDistance()
    {
        var ride = new Ride().Add(30, 333.33).Add(30, 333.33);
        var effort = RiderSessionSets.Build(ride.Samples, [], false).Flying.Single(f => f.TargetMetres == 500);
        Assert.Equal(45, effort.Time.TotalSeconds, 2);
    }

    [Fact]
    public void FastestFlying_LeavesOutInvalidEfforts()
    {
        // 20 s laps with a double read (a 3 s "lap") inside an invalid result between them.
        var ride = new Ride().Laps(2, 20).Add(3, 250).Laps(2, 20);
        var invalid = new[] { new RiderSessionSets.EntryRow(Start.AddSeconds(40), Start.AddSeconds(43), false) };

        var half = RiderSessionSets.Build(ride.Samples, invalid, false).Flying.Single(f => f.TargetMetres == 500);
        Assert.Equal(TimeSpan.FromSeconds(40), half.Time); // two real laps, not the 23 s with the double read
        Assert.DoesNotContain(RiderSessionSets.Build(ride.Samples, invalid, false).Flying, f => f.TargetMetres == 1000);
    }

    [Fact]
    public void InvalidSamples_AValidResultOfTheSameLengthKeepsTheSample()
    {
        var samples = new Ride().Add(20, 250).Samples.ToArray();
        var entries = new[]
        {
            new RiderSessionSets.EntryRow(Start, Start.AddSeconds(20), false),
            new RiderSessionSets.EntryRow(Start, Start.AddSeconds(20), true),
        };
        Assert.Equal([false], RiderSessionSets.InvalidSamples(samples, entries));
    }

    private sealed class Ride
    {
        private DateTime at = Start;
        public List<RiderSessionSets.SampleRow> Samples { get; } = [];

        public Ride Laps(int count, double seconds)
        {
            for (var i = 0; i < count; i++) Add(seconds, 250);
            return this;
        }

        // Off the track: the next passing comes after the break, so one long sample.
        public Ride Off(double seconds) => Add(seconds, 250);

        // Missing samples, for example a passing that was not read.
        public Ride Gap(double seconds) { at = at.AddSeconds(seconds); return this; }

        public Ride Add(double seconds, double metres)
        {
            Samples.Add(new(at, at.AddSeconds(seconds), TimeSpan.FromSeconds(seconds), metres, metres / seconds));
            at = at.AddSeconds(seconds);
            return this;
        }
    }
}
