using System.Globalization;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.Platform.Test;

public sealed class RiderSessionSetsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid Lap = Guid.NewGuid();

    [Fact]
    public void Split_StartsANewSetAtEveryTrackExit()
    {
        // 20 min of 20 s laps, 5 min off, 5 min of laps, 5 min off, a flying 200 m (3½ laps), 10 min off, 1 lap.
        var samples = new Ride().Laps(60, 20).Off(300).Laps(15, 20).Off(300).Laps(4, 15).Off(600).Laps(1, 20).Samples;

        var sets = RiderSessionSets.Split(samples);

        Assert.Equal([1, 2, 3, 4], sets.Select(s => s.Number));
        Assert.Equal([1200d, 300, 60, 20], sets.Select(s => s.Duration.TotalSeconds));
        Assert.Equal([null, 300d, 300, 600], sets.Select(s => s.BreakBefore?.TotalSeconds));
        Assert.Equal(15000, sets[0].DistanceMetres);
        Assert.Equal(12.5, sets[0].AverageSpeed!.Value, 9);
        Assert.Equal(250 / 15.0, sets[2].MaxSpeed, 9);
        Assert.Equal(samples.Count - 3, sets.Sum(s => s.Samples.Count)); // the three breaks belong to no set
    }

    [Fact]
    public void Split_TreatsAGapWithoutSamplesAsAnExitAndKeepsShortGapsInTheSet()
    {
        var samples = new Ride().Laps(3, 20).Gap(90).Laps(2, 20).Gap(150).Laps(2, 20).Samples;
        var sets = RiderSessionSets.Split(samples);
        Assert.Equal(2, sets.Count);
        Assert.Equal(5, sets[0].Samples.Count);
        Assert.Equal(TimeSpan.FromSeconds(150), sets[1].BreakBefore);
        Assert.Empty(RiderSessionSets.Split([]));
    }

    [Fact]
    public void Bests_UseValidResultsWhollyInsideTheSet()
    {
        var samples = new Ride().Laps(3, 20).Off(300).Laps(3, 20).Samples;
        var sets = RiderSessionSets.Split(samples);
        var other = Guid.NewGuid();
        var entries = new[]
        {
            Entry(Lap, 0, 20, true), Entry(Lap, 20, 19, true), Entry(Lap, 40, 15, false),
            Entry(Lap, 50, 320, true), // spans the break
            Entry(Lap, 360, 21, true), Entry(other, 360, 50, true)
        };

        Assert.Equal([19d], RiderSessionSets.Bests(sets[0], entries, [Lap, other]).Select(e => e.Duration.TotalSeconds));
        Assert.Equal([other, Lap], RiderSessionSets.Bests(sets[1], entries, [other, Lap]).Select(e => e.StatisticsItemId));
        Assert.Empty(RiderSessionSets.Bests(sets[1], entries, []));
    }

    [Fact]
    public void EntriesBySet_PutsEveryResultInTheSetItFinishedIn()
    {
        // Set 1: 0-60 s, break 60-360 s, set 2: 360-420 s.
        var sets = RiderSessionSets.Split(new Ride().Laps(3, 20).Off(300).Laps(3, 20).Samples);
        var first = Entry(Lap, 0, 20, true);
        var invalid = Entry(Lap, 40, 15, false);
        var spanning = Entry(Lap, 50, 320, true); // started before the break, finished in set 2
        var second = Entry(Lap, 380, 20, true);

        var bySet = RiderSessionSets.EntriesBySet(sets, [second, spanning, invalid, first]);

        Assert.Equal([first, invalid], bySet[0]);
        Assert.Equal([spanning, second], bySet[1]);
        Assert.Empty(RiderSessionSets.EntriesBySet([], [first]));
    }

    [Fact]
    public void SpeedBySet_GivesEachSetItsOwnSeriesUpToTheLimit()
    {
        var display = EffectiveDisplaySettings.Create(new("m", "km/h", "utc", null), "UTC", "en-GB", CultureInfo.GetCultureInfo("en"));
        var ride = new Ride();
        for (var i = 0; i < 3; i++) ride.Laps(2, 20).Off(300);
        var three = RiderSessionSets.Split(ride.Samples);
        Assert.Equal(["Set 1", "Set 2", "Set 3"], RiderSessionChartView.SpeedBySet(three, display, "Speed", n => $"Set {n}").Select(s => s.Name));
        Assert.Equal("Speed", Assert.Single(RiderSessionChartView.SpeedBySet(three.Take(1).ToList(), display, "Speed", n => $"Set {n}")).Name);
        for (var i = 0; i < 10; i++) ride.Laps(2, 20).Off(300);
        var many = RiderSessionSets.Split(ride.Samples);
        var single = Assert.Single(RiderSessionChartView.SpeedBySet(many, display, "Speed", n => $"Set {n}"));
        Assert.Equal(26, single.Data.Count);
    }

    private static RiderSessionEntryDTO Entry(Guid item, int startSecond, double seconds, bool valid) => new(
        Guid.NewGuid(), item, Start.AddSeconds(startSecond), Start.AddSeconds(startSecond + seconds), TimeSpan.FromSeconds(seconds),
        250 / seconds, 250, valid, null);

    private sealed class Ride
    {
        private DateTimeOffset at = Start;
        public List<RiderSessionSampleDTO> Samples { get; } = [];

        public Ride Laps(int count, double seconds)
        {
            for (var i = 0; i < count; i++) Add(seconds, 250);
            return this;
        }

        // Off the track: the next passing comes after the break, so one long sample.
        public Ride Off(double seconds) { Add(seconds, 250); return this; }

        // Missing samples, for example a passing that was not read.
        public Ride Gap(double seconds) { at = at.AddSeconds(seconds); return this; }

        private void Add(double seconds, double metres)
        {
            Samples.Add(new(at, at.AddSeconds(seconds), TimeSpan.FromSeconds(seconds), metres, metres / seconds));
            at = at.AddSeconds(seconds);
        }
    }
}
