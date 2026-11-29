using System.Net.Http.Json;
using VeloTime.Module.Profiles.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>The signed-in rider's home facility, used as the default Today filter.</summary>
public interface IHomeFacilityService
{
    Task<Guid?> GetAsync(CancellationToken cancellationToken = default);
    Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default);
}

/// <summary>Authenticated, antiforgery-protected BFF transport for the home facility preference.</summary>
public sealed class HomeFacilityHttpService(HttpClient client) : IHomeFacilityService
{
    public const string Route = "api/profile/preferences/home-facility";

    public async Task<Guid?> GetAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.CacheControl = new() { NoStore = true };
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<HomeFacilityPreferenceDTO>(cancellationToken)
            ?? throw new HttpRequestException("Missing home facility snapshot.")).FacilityId;
    }

    public async Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync(Route, new UpdateHomeFacilityPreferenceRequest(facilityId), cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<HomeFacilityPreferenceDTO>(cancellationToken)
            ?? throw new HttpRequestException("Missing saved home facility snapshot.")).FacilityId;
    }
}
