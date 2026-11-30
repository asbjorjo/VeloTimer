namespace VeloTime.Module.Facilities.Model;

public class Facility
{
    public Guid Id { get; init; }
    public string Name { get; set; } = string.Empty;
    /// <summary>IANA time zone id; see <see cref="VeloTime.Module.Facilities.Interface.FacilityTimeZone"/>.</summary>
    public string TimeZone { get; set; } = VeloTime.Module.Facilities.Interface.FacilityTimeZone.Default;
    public ICollection<CourseLayout> Layouts { get; set; } = new List<CourseLayout>();
}
