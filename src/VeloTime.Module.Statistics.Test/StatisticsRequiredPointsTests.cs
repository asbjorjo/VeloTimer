using VeloTime.TestSupport;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Test;

public sealed partial class StatisticsServiceTests
{
    [Theory]
    [InlineData("ordered", true)]
    [InlineData("unbounded", true)]
    [InlineData("lap", true)]
    [InlineData("duplicateEdges", true)]
    [InlineData("extraPoint", true)]
    [InlineData("missing", false)]
    [InlineData("reversed", false)]
    [InlineData("gap", false)]
    [InlineData("overlap", false)]
    [InlineData("disconnected", false)]
    [InlineData("otherFacility", false)]
    [InlineData("otherRider", false)]
    [InlineData("equalInstants", false)]
    [InlineData("conflictingEqualInstant", false)]
    [InlineData("conflictingStartBoundary", false)]
    [InlineData("conflictingFinishBoundary", false)]
    [InlineData("repeatedRequired", false)]
    [InlineData("previousFinish", false)]
    [InlineData("latestStartArrival", false)]
    [InlineData("latePriorLap", false)]
    public void RequiredPointsUseOneContinuousAttempt(string scenario, bool expected)
    {
        var rider = Guid.NewGuid();
        var facility = Guid.NewGuid();
        var start = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var end = scenario == "lap" ? start : Guid.NewGuid();
        var other = Guid.NewGuid();
        var time = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);
        var config = CreateSimpleConfig(Guid.NewGuid(), start, end, "Required", 100);
        config.RequiredCourseLayoutId = Guid.NewGuid();
        config.RequiredCoursePointIds = [a, b];
        // Both duration bounds and checkpoints fail in invalid scenarios: checkpoints take precedence.
        config.MinDuration = scenario == "unbounded" ? null : TimeSpan.FromSeconds(60);
        var edges = new List<Sample>
        {
            CreateSample(rider, start, a, time, time.AddSeconds(10), facility),
            CreateSample(rider, a, b, time.AddSeconds(10), time.AddSeconds(20), facility),
            CreateSample(rider, b, end, time.AddSeconds(20), time.AddSeconds(30), facility)
        };
        Sample Edge(Guid from, Guid to, int fromSeconds, int toSeconds, Guid? person = null, Guid? place = null) =>
            CreateSample(person ?? rider, from, to, time.AddSeconds(fromSeconds), time.AddSeconds(toSeconds), place ?? facility);
        switch (scenario)
        {
            case "duplicateEdges": edges.AddRange(edges.ToList().Select(Duplicate)); break;
            case "extraPoint": edges.RemoveAt(1); edges.AddRange([Edge(a, other, 10, 15), Edge(other, b, 15, 20)]); break;
            case "missing": edges = [Edge(start, b, 0, 20), edges[2]]; break;
            case "reversed": edges = [Edge(start, b, 0, 5), Edge(b, a, 5, 10), Edge(a, b, 10, 20), edges[2]]; break;
            case "gap": edges.RemoveAt(1); break;
            case "overlap": edges.Add(Edge(start, b, 0, 20)); break;
            case "disconnected": edges[1] = Edge(other, b, 10, 20); break;
            case "otherFacility": edges[1] = Edge(a, b, 10, 20, place: Guid.NewGuid()); break;
            case "otherRider": edges[1] = Edge(a, b, 10, 20, person: Guid.NewGuid()); break;
            case "equalInstants": edges = [Edge(start, a, 0, 10), Edge(a, b, 10, 10), Edge(b, b, 10, 20), edges[2]]; break;
            case "conflictingEqualInstant": edges.Add(Edge(a, other, 10, 10)); break;
            case "conflictingStartBoundary": edges.Add(Edge(b, other, -10, 0)); break;
            case "conflictingFinishBoundary": edges.Add(Edge(other, a, 30, 40)); break;
            case "repeatedRequired": edges = [edges[0], Edge(a, a, 10, 15), Edge(a, b, 15, 20), edges[2]]; break;
            case "previousFinish": edges = [edges[0], Edge(a, end, 10, 12), Edge(end, b, 12, 20), edges[2]]; break;
            case "latestStartArrival": edges.Add(Edge(other, start, 10, 15)); break;
            case "latePriorLap":
                edges.RemoveAt(1);
                edges.AddRange([Edge(start, a, -30, -20), Edge(a, b, -20, -10), Edge(b, end, -10, -1)]);
                break;
        }
        // Deliberately reverse input order; timestamps/chain, never row/message order, decide.
        var entry = Assert.Single(Derive(config, edges.AsEnumerable().Reverse()),
            e => e.TimeEnd == time.AddSeconds(30) && e.TransponderId == rider && e.FacilityKey == StatisticsTestKeys.FacilityKey(facility));
        Assert.Equal(expected, entry.RequiredCoursePointsSatisfied);
        Assert.Equal(scenario == "unbounded", entry.IsValid);
        Assert.Equal(scenario == "unbounded" ? null : expected ? StatisticsEntryInvalidReason.BelowMinimumDuration
            : StatisticsEntryInvalidReason.RequiredCoursePointsNotSatisfied, entry.InvalidReason);
        Assert.Equal(scenario == "latestStartArrival" ? time.AddSeconds(15) : time, entry.TimeStart);
    }

    [Theory]
    [InlineData("both", StatisticsRequiredPointsMatch.All, true)]
    [InlineData("onlyA", StatisticsRequiredPointsMatch.All, false)]
    [InlineData("onlyB", StatisticsRequiredPointsMatch.All, false)]
    [InlineData("none", StatisticsRequiredPointsMatch.All, false)]
    [InlineData("both", StatisticsRequiredPointsMatch.Any, true)]
    [InlineData("onlyA", StatisticsRequiredPointsMatch.Any, true)]
    [InlineData("onlyB", StatisticsRequiredPointsMatch.Any, true)]
    [InlineData("onlyOther", StatisticsRequiredPointsMatch.Any, false)]
    [InlineData("none", StatisticsRequiredPointsMatch.Any, false)]
    [InlineData("gap", StatisticsRequiredPointsMatch.Any, false)]
    [InlineData("otherRider", StatisticsRequiredPointsMatch.Any, false)]
    public void RequiredPointsMatchAllOrAny(string scenario, StatisticsRequiredPointsMatch match, bool expected)
    {
        var rider = Guid.NewGuid();
        var facility = Guid.NewGuid();
        var start = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var end = Guid.NewGuid();
        var other = Guid.NewGuid();
        var time = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        var config = CreateSimpleConfig(Guid.NewGuid(), start, end, "Required", 100);
        config.RequiredCourseLayoutId = Guid.NewGuid();
        config.RequiredCoursePointIds = [a, b];
        config.RequiredCoursePointsMatch = match;
        Sample Edge(Guid from, Guid to, int fromSeconds, int toSeconds, Guid? person = null) =>
            CreateSample(person ?? rider, from, to, time.AddSeconds(fromSeconds), time.AddSeconds(toSeconds), facility);
        List<Sample> edges = scenario switch
        {
            "both" => [Edge(start, a, 0, 10), Edge(a, b, 10, 20), Edge(b, end, 20, 30)],
            // A missed read joins the points either side of the unread loop into one sample.
            "onlyA" => [Edge(start, a, 0, 10), Edge(a, end, 10, 30)],
            "onlyB" => [Edge(start, b, 0, 20), Edge(b, end, 20, 30)],
            "onlyOther" => [Edge(start, other, 0, 20), Edge(other, end, 20, 30)],
            "none" => [Edge(start, end, 0, 30)],
            "gap" => [Edge(start, a, 0, 10), Edge(b, end, 20, 30)],
            "otherRider" => [Edge(start, a, 0, 10, Guid.NewGuid()), Edge(a, end, 10, 30, Guid.NewGuid()), Edge(start, end, 0, 30)],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        if (scenario == "otherRider") edges.RemoveAt(0);

        var entry = Assert.Single(Derive(config, edges),
            e => e.TimeEnd == time.AddSeconds(30) && e.TransponderId == rider);
        Assert.Equal(expected, entry.RequiredCoursePointsSatisfied);
        Assert.Equal(expected, entry.IsValid);
        Assert.Equal(expected ? null : StatisticsEntryInvalidReason.RequiredCoursePointsNotSatisfied, entry.InvalidReason);
    }

    [Fact]
    public void LateEvidenceRepairsTheRequiredPointEntryAndItsMultiUnderTheSameIds()
    {
        var rider = Guid.NewGuid();
        var facility = Guid.NewGuid();
        var start = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var end = Guid.NewGuid();
        var time = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);
        var config = CreateSimpleConfig(Guid.NewGuid(), start, end, "Required", 100);
        config.RequiredCoursePointIds = [a, b];
        config.RequiredCourseLayoutId = Guid.NewGuid();
        var multi = CreateMultiConfig(config, 1, "Derived", 100);
        var first = CreateSample(rider, start, a, time, time.AddSeconds(10), facility);
        var last = CreateSample(rider, b, end, time.AddSeconds(20), time.AddSeconds(30), facility);

        var entry = Assert.Single(Derive(config, first, last));
        Assert.False(entry.RequiredCoursePointsSatisfied);
        Assert.Equal(StatisticsEntryInvalidReason.RequiredCoursePointsNotSatisfied, entry.InvalidReason);
        var derived = Assert.Single(EntryDerivation.Multi(multi, StatisticsDurationBounds.Unbounded, [entry]));
        Assert.Equal(StatisticsEntryInvalidReason.InvalidContributor, derived.InvalidReason);
        Assert.True(derived.RequiredCoursePointsSatisfied); // Multi uses contributors, not own checkpoints.

        // The missing edge arrives late: the recompute re-evaluates the attempt instead of replaying it.
        var repaired = Assert.Single(Derive(config, first, CreateSample(rider, a, b, time.AddSeconds(10), time.AddSeconds(20), facility), last));
        Assert.Equal(entry.Id, repaired.Id);
        Assert.True(repaired.RequiredCoursePointsSatisfied);
        Assert.True(repaired.IsValid);
        var derivedRepaired = Assert.Single(EntryDerivation.Multi(multi, StatisticsDurationBounds.Unbounded, [repaired]));
        Assert.Equal(derived.Id, derivedRepaired.Id);
        Assert.True(derivedRepaired.IsValid);
    }

    [Fact]
    public void MissingCompletionEvidenceDerivesNothing()
    {
        var config = CreateSimpleConfig(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Required", 100);
        config.RequiredCoursePointIds = [Guid.NewGuid()];
        var time = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);

        Assert.Empty(Derive(config, CreateSample(Guid.NewGuid(), config.CoursePointStart, Guid.NewGuid(),
            time, time.AddSeconds(10), Guid.NewGuid())));
    }

    [Fact]
    public void CompletionsAtTwoFacilitiesAreSeparateAttempts()
    {
        var config = CreateSimpleConfig(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Required", 100);
        config.RequiredCoursePointIds = [Guid.NewGuid()];
        var rider = Guid.NewGuid();
        var time = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);
        var facilities = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var entries = Derive(config, facilities.Select(facility => CreateSample(rider, config.CoursePointStart,
            config.CoursePointEnd, time, time.AddSeconds(10), facility)));

        Assert.Equal(facilities.Select(StatisticsTestKeys.FacilityKey).Order(), entries.Select(e => e.FacilityKey).Order());
        Assert.All(entries, e => Assert.Equal(StatisticsEntryInvalidReason.RequiredCoursePointsNotSatisfied, e.InvalidReason));
    }

    private static Sample Duplicate(Sample sample) => new()
    {
        Id = sample.Id, StartPassingId = sample.StartPassingId, EndPassingId = sample.EndPassingId,
        TransponderId = sample.TransponderId, FacilityKey = sample.FacilityKey,
        CoursePointStartId = sample.CoursePointStartId, CoursePointEndId = sample.CoursePointEndId,
        TimeStart = sample.TimeStart, TimeEnd = sample.TimeEnd, Duration = sample.Duration,
        Distance = sample.Distance, Speed = sample.Speed
    };
}
