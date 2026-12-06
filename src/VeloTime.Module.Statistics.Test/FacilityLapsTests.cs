using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Test;

public class FacilityLapsTests
{
    private static readonly Guid Finish = Guid.NewGuid();
    private static readonly Guid Pursuit = Guid.NewGuid();
    private static readonly Guid Oval = Guid.NewGuid();

    [Fact]
    public void LapLines_AreTheFirstSegmentStartOfEveryRevisionOfLayoutsThatWereInUse()
    {
        var history = new FacilityCourseHistory
        {
            FacilityId = Guid.NewGuid(),
            Layouts =
            [
                new CourseLayoutVersion
                {
                    LayoutId = Guid.NewGuid(),
                    Assignments = [new() { ValidToUtc = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc) }],
                    Revisions =
                    [
                        // Segment order decides, not list order.
                        new() { RevisionId = Guid.NewGuid(), Segments = [Segment(1, Pursuit, Finish), Segment(0, Finish, Pursuit)] }
                    ]
                },
                new CourseLayoutVersion
                {
                    LayoutId = Guid.NewGuid(),
                    Assignments = [new() { ValidFromUtc = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc) }],
                    Revisions = [new() { RevisionId = Guid.NewGuid(), Segments = [Segment(0, Oval, Finish), Segment(1, Finish, Oval)] }]
                },
                // Never assigned to the facility: its lap line does not count.
                new CourseLayoutVersion
                {
                    LayoutId = Guid.NewGuid(),
                    Revisions = [new() { RevisionId = Guid.NewGuid(), Segments = [Segment(0, Pursuit, Finish)] }]
                }
            ]
        };

        Assert.Equal(new HashSet<Guid> { Finish, Oval }, FacilityLaps.LapLines(history));
    }

    [Fact]
    public void LapLines_AreEmptyWithoutLayouts() =>
        Assert.Empty(FacilityLaps.LapLines(new FacilityCourseHistory { FacilityId = Guid.NewGuid() }));

    private static CourseSegmentVersion Segment(int order, Guid start, Guid end) =>
        new() { Order = order, StartPointId = start, EndPointId = end, Length = 125 };
}
