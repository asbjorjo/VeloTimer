namespace VeloTime.Module.Notifications.Service;

/// <summary>
/// A signed-in reader, built only from a validated Keycloak token. <paramref name="Roles"/> are the catalogue roles the
/// reader holds anywhere; <paramref name="FacilityRoles"/> the facility roles held on each facility, which a facility
/// notice addressed to a role checks.
/// </summary>
public sealed record NotificationReader(string Issuer, string Subject, IReadOnlyCollection<string> Roles,
    IReadOnlyCollection<(string Role, Guid FacilityId)>? FacilityRoles = null)
{
    public bool HoldsOn(string role, Guid facilityId) => FacilityRoles?.Contains((role, facilityId)) == true;
}
