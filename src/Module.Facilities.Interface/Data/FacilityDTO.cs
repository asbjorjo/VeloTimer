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
    /// <summary>
    /// The official opening as a local date at the facility (null: always open). Times ridden before local midnight that
    /// day still count for the rider but are left out of public and official views.
    /// </summary>
    public DateOnly? OpeningDate { get; set; }
    /// <summary>The sport the facility runs now; time no sport assignment covers counts as track cycling.</summary>
    public SportType CurrentSport { get; set; } = SportProfiles.DefaultSport;
    public ICollection<Guid> Layouts { get; set; } = new List<Guid>();
    /// <summary>The facility's map pin (WGS84 degrees); null when no location is set.</summary>
    public double? Latitude { get; set; }
    /// <summary>The facility's map pin (WGS84 degrees); null when no location is set.</summary>
    public double? Longitude { get; set; }
}
