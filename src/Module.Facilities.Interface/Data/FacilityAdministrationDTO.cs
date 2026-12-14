namespace VeloTime.Module.Facilities.Interface.Data;

/// <param name="TimeZone">Required IANA time zone id, for example Europe/Oslo.</param>
/// <param name="LiveTiming">Whether riders and coaches may follow live times from this facility. Left out, a new
/// facility has it on and an update keeps the current setting.</param>
/// <param name="OpeningDate">The official opening as a local date at the facility. Null or left out: no opening date
/// (always open), so an update without it clears it.</param>
public sealed record SaveFacilityRequest(string Name, string TimeZone, bool? LiveTiming = null, DateOnly? OpeningDate = null);
public sealed record SaveCoursePointRequest(Guid Id, string Name);
public sealed record SaveCourseSegmentRequest(Guid Id, Guid StartId, Guid EndId, double Length);
public sealed record SaveCourseLayoutRequest(IReadOnlyList<SaveCoursePointRequest> Points, IReadOnlyList<SaveCourseSegmentRequest> Segments);
public sealed record SetCoursePointTimingLinkRequest(Guid? TimingPointId);
/// <summary>
/// Sets or clears a layout's map outline (docs/track-map-plan.md). Null <paramref name="Outline"/> clears it.
/// </summary>
/// <param name="Outline"><c>[longitude, latitude]</c> pairs (WGS84) along the measurement line in riding direction, first at
/// the lap line; 3 to 2000 vertices. For a closed layout the last vertex joins the first; do not repeat the first.</param>
/// <param name="Source">How the outline was made, so the editor can reopen it.</param>
public sealed record SetCourseLayoutOutlineRequest(IReadOnlyList<double[]>? Outline, CourseLayoutOutlineSourceDTO? Source = null);

/// <summary>Sets or clears the facility's map pin. Both null clears it; otherwise both are required (WGS84 degrees).</summary>
public sealed record SetFacilityLocationRequest(double? Latitude, double? Longitude);

/// <summary>How a layout outline was made.</summary>
/// <param name="Kind"><c>Oval</c>, <c>Drawn</c> or <c>Imported</c>.</param>
/// <param name="Oval">The oval generator's parameters when <paramref name="Kind"/> is <c>Oval</c>.</param>
public sealed record CourseLayoutOutlineSourceDTO(string Kind, CourseLayoutOvalDTO? Oval = null)
{
    public const string OvalKind = "Oval";
    public const string DrawnKind = "Drawn";
    public const string ImportedKind = "Imported";

    public static bool IsKnownKind(string? kind) => kind is OvalKind or DrawnKind or ImportedKind;
}

/// <summary>
/// The oval generator's parameters: two straights joined by half circles, sized so the lap is the layout's length.
/// </summary>
/// <param name="CentreLongitude">Oval centre, WGS84 degrees.</param>
/// <param name="CentreLatitude">Oval centre, WGS84 degrees.</param>
/// <param name="HeadingDegrees">Direction of the straights, degrees clockwise from north.</param>
/// <param name="BendRadiusMetres">Radius of the bends along the measurement line.</param>
/// <param name="LapLineOffsetMetres">Where the lap line sits: metres in riding direction from the middle of the home straight
/// (the straight on the right of <paramref name="HeadingDegrees"/>; the oval is ridden anticlockwise).</param>
public sealed record CourseLayoutOvalDTO(double CentreLongitude, double CentreLatitude, double HeadingDegrees,
    double BendRadiusMetres, double LapLineOffsetMetres);
