using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.Module.Facilities.Interface.Data;

public class FacilityDTO
{
    public Guid Id { get; init; }
    public string Name { get; set; } = string.Empty;
    /// <summary>IANA time zone id, for example Europe/Oslo. Local days at the facility start at midnight in this zone.</summary>
    public string TimeZone { get; set; } = FacilityTimeZone.Default;
    /// <summary>Whether live times from this facility may be streamed to riders and coaches; true unless a facility admin switched it off.</summary>
    public bool LiveTiming { get; set; } = true;
    /// <summary>The sport the facility runs now; time no sport assignment covers counts as track cycling.</summary>
    public SportType CurrentSport { get; set; } = SportProfiles.DefaultSport;
    public ICollection<Guid> Layouts { get; set; } = new List<Guid>();
}
