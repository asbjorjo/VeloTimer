namespace VeloTime.Module.Facilities.Interface.Data;

public class FacilityDTO
{
    public Guid Id { get; init; }
    public string Name { get; set; } = string.Empty;
    /// <summary>IANA time zone id, for example Europe/Oslo. Local days at the facility start at midnight in this zone.</summary>
    public string TimeZone { get; set; } = FacilityTimeZone.Default;
    public ICollection<Guid> Layouts { get; set; } = new List<Guid>();
}
