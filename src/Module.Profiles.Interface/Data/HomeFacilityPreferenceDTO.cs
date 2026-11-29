namespace VeloTime.Module.Profiles.Interface.Data;

/// <summary>The rider's home facility, or null when none is set and pages show all facilities.</summary>
public sealed record HomeFacilityPreferenceDTO(Guid? FacilityId);

/// <summary>Sets the home facility; null clears it. The empty UUID is rejected.</summary>
public sealed record UpdateHomeFacilityPreferenceRequest(Guid? FacilityId);
