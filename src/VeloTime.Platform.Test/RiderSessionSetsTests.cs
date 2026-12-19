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
    public void Bests_UseValidResultsWhollyInsideTheSet()
    {
        var samples = new Ride().Laps(3, 20).Off(300).Laps(3, 20).Samples;
        var sets = TestSessionSets.From(samples).Sets;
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
        var sets = TestSessionSets.From(new Ride().Laps(3, 20).Off(300).Laps(3, 20).Samples).Sets;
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
        var three = TestSessionSets.From(ride.Samples).Sets;
        Assert.Equal(["Set 1", "Set 2", "Set 3"], RiderSessionChartView.SpeedBySet(three, display, "Speed", n => $"Set {n}").Select(s => s.Name));
        Assert.Equal("Speed", Assert.Single(RiderSessionChartView.SpeedBySet(three.Take(1).ToList(), display, "Speed", n => $"Set {n}")).Name);
        for (var i = 0; i < 10; i++) ride.Laps(2, 20).Off(300);
        var many = TestSessionSets.From(ride.Samples).Sets;
        var single = Assert.Single(RiderSessionChartView.SpeedBySet(many, display, "Speed", n => $"Set {n}"));
        Assert.Equal(26, single.Data.Count);
    }

    [Fact]
    public void Passings_ComeFromTheSetUnlessTheResultStartedBeforeIt()
    {
        var samples = new Ride().Laps(3, 20).Off(300).Laps(3, 20).Samples;
        var sets = TestSessionSets.From(samples).Sets;
        var inside = Entry(Lap, 380, 40, true);
        var spanning = Entry(Lap, 50, 320, true);

        Assert.Equal((sets[1].Start, sets[1].End), RiderSessionPassings.RangeFor(inside, sets[1]));
        Assert.Equal((spanning.TimeStart, spanning.TimeEnd), RiderSessionPassings.RangeFor(spanning, sets[1]));
        Assert.Equal((inside.TimeStart, inside.TimeEnd), RiderSessionPassings.RangeFor(inside, null));
        // 360-380 s is before the result, 380-400 and 400-420 s are inside it.
        Assert.Equal([Start.AddSeconds(400), Start.AddSeconds(420)], RiderSessionPassings.Inside(samples, inside).Select(s => s.TimeEnd));
    }

    [Fact]
    public void Passings_NameCoursePointsFromTheLayout()
    {
        Guid finish = Guid.NewGuid(), sprint = Guid.NewGuid();
        var layout = new CourseLayoutDetailView
        {
            Id = Guid.NewGuid(),
            Segments =
            [
                new SegmentDetailView { Id = Guid.NewGuid(), Distance = 50, Order = 0, StartPoint = new() { Id = finish, Name = "Finish" }, EndPoint = new() { Id = sprint, Name = "200m" } },
                new SegmentDetailView { Id = Guid.NewGuid(), Distance = 200, Order = 1, StartPoint = new() { Id = sprint, Name = "200m" }, EndPoint = new() { Id = finish, Name = "Finish" } }
            ]
        };
        var names = new Dictionary<Guid, string>();
        RiderSessionPassings.AddPointNames(names, layout);
        Assert.Equal("Finish", names[finish]);
        Assert.Equal("200m", names[sprint]);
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
