namespace VeloTime.Module.Profiles.Model;

/// <summary>The facility a rider calls home; Today shows it by default. A reference into Facilities, not a foreign key.</summary>
public sealed class HomeFacilityPreference
{
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public Guid FacilityId { get; set; }
}
