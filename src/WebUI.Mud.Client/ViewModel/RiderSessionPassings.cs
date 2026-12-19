using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>
/// The drill-down from a result to its passings on the session page. Samples are read per set when the set is opened and
/// kept for the page's life; a result that started before its set (across a break) reads its own range.
/// </summary>
public static class RiderSessionPassings
{
    /// <summary>The time range whose samples hold the result's passings: its set's, or its own when it started before the set.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) RangeFor(RiderSessionEntryDTO entry, RiderSessionSetDTO? set) =>
        set is not null && set.Contains(entry) ? (set.Start, set.End) : (entry.TimeStart, entry.TimeEnd);

    /// <summary>The samples wholly inside the result, in time order.</summary>
    public static IReadOnlyList<RiderSessionSampleDTO> Inside(IEnumerable<RiderSessionSampleDTO> samples, RiderSessionEntryDTO entry) =>
        samples.Where(s => s.TimeStart >= entry.TimeStart && s.TimeEnd <= entry.TimeEnd).OrderBy(s => s.TimeStart).ThenBy(s => s.TimeEnd).ToList();

    /// <summary>Course point names by id from the layouts' segments (start and end points).</summary>
    public static void AddPointNames(IDictionary<Guid, string> names, CourseLayoutDetailView layout)
    {
        foreach (var segment in layout.Segments)
        {
            names[segment.StartPoint.Id] = segment.StartPoint.Name;
            names[segment.EndPoint.Id] = segment.EndPoint.Name;
        }
    }
}
