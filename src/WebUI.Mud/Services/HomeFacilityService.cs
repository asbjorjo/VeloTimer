using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using Generated = VeloTime.Module.Profiles.Client;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Reads and writes the rider's home facility through the delegated Profiles client.</summary>
public sealed class HomeFacilityService(Generated.IProfilesClient profiles, WebUiCache cache) : IHomeFacilityService
{
    private const string Kind = "home-facility";

    public async Task<Guid?> GetAsync(CancellationToken cancellationToken = default) =>
        (await cache.GetPreferenceAsync(
            Kind,
            async (Generated.IProfilesClient factoryClient, CancellationToken token) =>
                Map(await factoryClient.GetHomeFacilityPreferenceAsync(token)),
            cancellationToken)).FacilityId;

    public async Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default)
    {
        if (facilityId == Guid.Empty) throw new ArgumentException("Home facility must be a non-empty ID.", nameof(facilityId));
        var tag = await cache.PreferenceTagAsync(Kind, cancellationToken);
        var response = await cache.WriteAndInvalidateAsync(() => profiles.UpdateHomeFacilityPreferenceAsync(
            new Generated.UpdateHomeFacilityPreferenceRequest { FacilityId = facilityId }, cancellationToken),
            tag, "saving the home facility");
        return Map(response).FacilityId;
    }

    private static HomeFacilityPreferenceDTO Map(Generated.HomeFacilityPreferenceDTO? response) =>
        response is null || response.FacilityId == Guid.Empty
            ? throw new InvalidDataException("The persisted home facility is invalid.")
            : new(response.FacilityId);
}
