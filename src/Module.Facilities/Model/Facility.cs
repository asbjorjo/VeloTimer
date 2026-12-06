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
    public ICollection<CourseLayout> Layouts { get; set; } = new List<CourseLayout>();
}
