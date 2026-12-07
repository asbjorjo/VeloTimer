using VeloTime.TestSupport;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Test;

/// <summary>Fixed items longer than a lap on a closed loop: distance windows (docs/multi-sport-plan.md, phase 4d).</summary>
public sealed partial class StatisticsServiceTests
{
    private static readonly DateTime OvalStart = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>A skater lapping a 400 m oval with loops 100 m apart, 7.5 s a segment, starting at the finish.</summary>
    private static (List<Sample> Samples, Guid[] Points) OvalSession(int segments, Guid? rider = null, Guid? facility = null)
    {
        Guid[] points = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var who = rider ?? Guid.NewGuid();
        var where = facility ?? Guid.NewGuid();
        var layout = Guid.NewGuid();
        var samples = new List<Sample>();
        var passing = Guid.NewGuid();
        for (var i = 0; i < segments; i++)
        {
            var next = Guid.NewGuid();
            var start = OvalStart.AddSeconds(7.5 * i);
            samples.Add(new Sample
            {
                Id = DeterministicId.Sample(passing, next),
                StartPassingId = passing,
                EndPassingId = next,
                TransponderId = who,
                CoursePointStartId = points[i % 4],
                CoursePointEndId = points[(i + 1) % 4],
                TimeStart = start,
                TimeEnd = start.AddSeconds(7.5),
                Duration = TimeSpan.FromSeconds(7.5),
                Distance = 100,
                Speed = 100 / 7.5,
                CourseLayoutId = layout,
                ClosedLoopDistanceMetres = 400,
                FacilityKey = StatisticsTestKeys.FacilityKey(where)
            });
            passing = next;
        }
        return (samples, points);
    }

    [Theory]
    [InlineData(500, 3)]   // 100 m + 1 lap
    [InlineData(1000, 2)]  // 200 m + 2 laps
    [InlineData(1500, 1)]  // 300 m + 3 laps
    public void DistanceWindow_AddsWholeLapsBeforeTheShortestPath(int metres, int startPoint)
    {
        // Five laps: finishes at 30, 60, 90, 120 and 150 s.
        var (samples, points) = OvalSession(20);
        var config = CreateSimpleConfig(Guid.NewGuid(), points[startPoint], points[0], $"{metres}m", metres);

        var entries = Derive(config, samples);

        // Only finishes with the whole distance skated before them in the session count.
        var expectedDuration = TimeSpan.FromSeconds(7.5 * metres / 100);
        Assert.All(entries, e => Assert.Equal(expectedDuration, e.Duration));
        Assert.Equal(OvalStart.AddSeconds(150), entries[^1].TimeEnd);
        Assert.Equal(Enumerable.Range(1, 5).Count(lap => lap * 400 >= metres), entries.Count);
    }

    [Fact]
    public void DistanceWindow_ShorterThanTheSessionSoFar_GivesNoEntry()
    {
        // One lap and a bit: not 500 m before the first finish.
        var (samples, points) = OvalSession(4);
        var config = CreateSimpleConfig(Guid.NewGuid(), points[3], points[0], "500m", 500);

        Assert.Empty(Derive(config, samples));
    }

    [Fact]
    public void DistanceWindow_WithAGapInTheSamples_GivesNoEntryAcrossIt()
    {
        var (samples, points) = OvalSession(12);
        // Drop the second lap's 100 m sample: the run back from the third finish breaks.
        samples.RemoveAt(5);
        var config = CreateSimpleConfig(Guid.NewGuid(), points[3], points[0], "500m", 500);

        var entry = Assert.Single(Derive(config, samples));
        Assert.Equal(OvalStart.AddSeconds(90), entry.TimeEnd);
        Assert.Equal(TimeSpan.FromSeconds(37.5), entry.Duration);
    }

    [Theory]
    [InlineData(300, 1)]  // the path itself: as before
    [InlineData(250, 1)]  // not the path plus whole laps: as before, newest departure
    public void DistanceWindow_OtherDistancesKeepTheNewestDeparture(int metres, int startPoint)
    {
        var (samples, points) = OvalSession(8);
        var config = CreateSimpleConfig(Guid.NewGuid(), points[startPoint], points[0], $"{metres}m", metres);

        var entries = Derive(config, samples);

        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal(TimeSpan.FromSeconds(22.5), e.Duration));
    }
}
