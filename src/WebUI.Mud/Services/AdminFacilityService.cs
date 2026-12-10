using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using Generated = VeloTime.Module.Profiles.Client;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Reads and writes the facility the admin Overview opened last through the delegated Profiles client.</summary>
public sealed class AdminFacilityService(Generated.IProfilesClient profiles, WebUiCache cache) : IAdminFacilityService
{
    private const string Kind = "admin-facility";

    public async Task<Guid?> GetAsync(CancellationToken cancellationToken = default) =>
        (await cache.GetPreferenceAsync(
            Kind,
            async (Generated.IProfilesClient factoryClient, CancellationToken token) =>
                Map(await factoryClient.GetAdminFacilityPreferenceAsync(token)),
            cancellationToken)).FacilityId;

    public async Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default)
    {
        if (facilityId == Guid.Empty) throw new ArgumentException("Admin facility must be a non-empty ID.", nameof(facilityId));
        var tag = await cache.PreferenceTagAsync(Kind, cancellationToken);
        var response = await cache.WriteAndInvalidateAsync(() => profiles.UpdateAdminFacilityPreferenceAsync(
            new Generated.UpdateAdminFacilityPreferenceRequest { FacilityId = facilityId }, cancellationToken),
            tag, "saving the admin facility");
        return Map(response).FacilityId;
    }

    private static AdminFacilityPreferenceDTO Map(Generated.AdminFacilityPreferenceDTO? response) =>
        response is null || response.FacilityId == Guid.Empty
            ? throw new InvalidDataException("The persisted admin facility is invalid.")
            : new(response.FacilityId);
}
