namespace VeloTime.Module.Profiles.Model;

/// <summary>
/// The facility the admin Overview opened last, so it follows the user to every device. A reference into Facilities,
/// not a foreign key; access is checked by the pages that use it, not here.
/// </summary>
public sealed class AdminFacilityPreference
{
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public Guid FacilityId { get; set; }
}
