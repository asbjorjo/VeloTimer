using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Stands in for the Facilities course histories the API resolves laps from: by default every facility runs one layout
/// whose first segment starts at <see cref="LapLine"/>, so a lap configuration is one from <see cref="LapLine"/> to itself.
/// </summary>
public sealed class TestFacilityCourses : IFacilityCourseHistoryReader
{
    public static readonly Guid LapLine = Guid.Parse("20000000-0000-0000-0000-0000000000aa");
    private static readonly Guid Other = Guid.Parse("20000000-0000-0000-0000-0000000000bb");

    /// <summary>Per-facility lap lines; facilities not listed use <see cref="LapLine"/>. Empty means no layout.</summary>
    public Dictionary<Guid, Guid[]> Lines { get; } = [];

    /// <summary>Per-facility sports; facilities not listed run track cycling (no sport history).</summary>
    public Dictionary<Guid, SportType> Sports { get; } = [];

    /// <summary>When set, every read throws it (Facilities unreachable).</summary>
    public Exception? Failure { get; set; }

    /// <summary>Every read hangs until it is cancelled (Facilities accepts the request and says nothing).</summary>
    public bool NeverAnswers { get; set; }

    public int Reads { get; private set; }

    public async ValueTask<FacilityCourseHistory> GetFacilityCourseAsync(Guid facilityId, CancellationToken cancellationToken)
    {
        Reads++;
        if (NeverAnswers) await Task.Delay(Timeout.Infinite, cancellationToken);
        if (Failure is { } failure) throw failure;
        var lines = Lines.TryGetValue(facilityId, out var configured) ? configured : [LapLine];
        return new FacilityCourseHistory
        {
            FacilityId = facilityId,
            Sports = Sports.TryGetValue(facilityId, out var sport) ? [new SportVersion { Sport = sport }] : [],
            Layouts = lines.Select(line => CourseLayoutVersion.Unbounded(Guid.NewGuid(),
            [
                new() { Order = 0, StartPointId = line, EndPointId = Other, Length = 100 },
                new() { Order = 1, StartPointId = Other, EndPointId = line, Length = 150 }
            ])).ToList()
        };
    }
}
