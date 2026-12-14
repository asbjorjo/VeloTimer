using NetTopologySuite.Geometries;

namespace VeloTime.Module.Facilities.Model;

public class Facility
{
    public Guid Id { get; init; }
    public string Name { get; set; } = string.Empty;
    /// <summary>IANA time zone id; see <see cref="VeloTime.Module.Facilities.Interface.FacilityTimeZone"/>.</summary>
    public string TimeZone { get; set; } = VeloTime.Module.Facilities.Interface.FacilityTimeZone.Default;
    /// <summary>
    /// Whether riders and coaches may follow live times from this facility (the live rider feed). A facility admin can
    /// switch it off, for example during a race; passings are still recorded and statistics still computed.
    /// </summary>
    public bool LiveTiming { get; set; } = true;
    /// <summary>
    /// The facility's official opening, as a local date in <see cref="TimeZone"/>. Times ridden before it still count for
    /// the rider (sessions, personal bests, coach views) but stay out of public and official views. Null: always open.
    /// </summary>
    public DateOnly? OpeningDate { get; set; }
    /// <summary>The facility's map pin, SRID 4326 (X = longitude, Y = latitude); null when not set.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(PointJsonConverter))]
    public Point? Location { get; set; }
    public ICollection<CourseLayout> Layouts { get; set; } = new List<CourseLayout>();
}
