namespace VeloTime.WebUI.Mud.Client.ViewModel;

public class CourseLayoutView
{
    public required Guid Id { get; init; }
    public required IEnumerable<SegmentView> Segments { get; set; } = Enumerable.Empty<SegmentView>();
    public bool IsSelected { get; set; } = false;
}

public class SegmentView
{
    public required Guid Id { get; init; }
    public required string Name { get; set; }
    public string StartName { get; set; } = string.Empty;
    public string EndName { get; set; } = string.Empty;
    public required double Distance { get; set; }
    public required int Order { get; set; }
}

public class CourseLayoutDetailView
{
    public required Guid Id { get; init; }
    public required IEnumerable<SegmentDetailView> Segments { get; set; } = Enumerable.Empty<SegmentDetailView>();
}

public class SegmentDetailView
{
    public required Guid Id { get; init; }
    public required double Distance { get; set; }
    public required int Order { get; set; }
    public required CoursePointView StartPoint { get; set; }
    public required CoursePointView EndPoint { get; set; }
}

public class  CoursePointView
{
    public required Guid Id { get; init; }
    public required string Name { get; set; }
    public Guid TimingPoint { get; set; } = Guid.Empty;
}

/// <summary>Names a course layout by its route of course points, since layouts have no name of their own.</summary>
public static class CourseLayoutNames
{
    /// <summary>The ordered points of the route, e.g. "Start → Pursuit → Finish"; long routes keep the first three and the last point.</summary>
    /// <param name="segments">The segments as (order, start name, end name).</param>
    /// <param name="unnamed">The text for a point without a name.</param>
    /// <returns>The route, or null when the layout has no segments.</returns>
    public static string? Route(IEnumerable<(int Order, string? Start, string? End)> segments, string unnamed)
    {
        var ordered = segments.OrderBy(segment => segment.Order).ToList();
        if (ordered.Count == 0) return null;
        var points = new List<string> { Name(ordered[0].Start) };
        points.AddRange(ordered.Select(segment => Name(segment.End)));
        if (points.Count > 5) points = [.. points.Take(3), "…", points[^1]];
        return string.Join(" → ", points);

        string Name(string? name) => string.IsNullOrWhiteSpace(name) ? unnamed : name;
    }
}
