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
    /// <summary>Metres above sea level at the track; needed to turn sea-level pressure into the pressure riders meet.</summary>
    public double? Elevation { get; set; }
    /// <summary>Indoor halls take only pressure from the weather; their temperature and humidity are the hall's.</summary>
    public VeloTime.Module.Facilities.Interface.FacilityEnvironment Environment { get; set; } = VeloTime.Module.Facilities.Interface.FacilityEnvironment.Indoor;
    /// <summary>Whether riders see atmospheric conditions for this facility; a facility admin can switch them off.</summary>
    public bool AtmosphericConditions { get; set; } = true;
    /// <summary>The hall's typical temperature in kelvin, used for air density until a sensor reports; null when unknown.</summary>
    public double? IndoorTemperature { get; set; }
    /// <summary>The hall's typical relative humidity (0 to 1), used with <see cref="IndoorTemperature"/>.</summary>
    public double? IndoorRelativeHumidity { get; set; }
    public ICollection<CourseLayout> Layouts { get; set; } = new List<CourseLayout>();
}
