namespace VeloTime.Module.Profiles.Interface.Data;

/// <summary>
/// The facility the admin Overview opened last (docs/facility-admin-overview-plan.md), or null when none is saved and the
/// page starts from the home facility.
/// </summary>
public sealed record AdminFacilityPreferenceDTO(Guid? FacilityId);

/// <summary>Saves the admin Overview facility; null clears it. The empty UUID is rejected.</summary>
public sealed record UpdateAdminFacilityPreferenceRequest(Guid? FacilityId);
