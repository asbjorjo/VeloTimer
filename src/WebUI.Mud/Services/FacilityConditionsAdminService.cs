using VeloTime.Module.Access.Interface;
using VeloTime.Module.Conditions.Client;
using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Facility conditions for admins through the Conditions API, with the user's token. Facilities.Admin is the entry gate;
/// Conditions checks <c>facility.manage</c> on the facility (403 otherwise).
/// </summary>
public sealed class FacilityConditionsAdminService(IConditionsClient client, WebUiCache cache) : IFacilityConditionsAdminService
{
    public Task<FacilityConditionsStatusDTO> GetStatusAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
            return await client.GetFacilityConditionsStatusAsync(facilityId, cancellationToken)
                   ?? throw new InvalidDataException("The conditions status response is missing.");
        });

    public Task<FacilityConditionsHistoryDTO> GetHistoryAsync(Guid facilityId, string bucket, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
            return await client.GetFacilityConditionsAdminHistoryAsync(facilityId, bucket, from, to, cancellationToken)
                   ?? throw new InvalidDataException("The conditions history response is missing.");
        });

    public Task StartObservationsAsync(Guid facilityId, DateTimeOffset from, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
            await client.StartFacilityObservationsAsync(facilityId, new ObservationBackfillRequest { From = from }, cancellationToken);
            return true;
        });
}
