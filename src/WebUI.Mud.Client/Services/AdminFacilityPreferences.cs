using System.Net.Http.Json;
using VeloTime.Module.Profiles.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>The facility the admin Overview opened last, saved on the account (docs/facility-admin-overview-plan.md).</summary>
public interface IAdminFacilityService
{
    Task<Guid?> GetAsync(CancellationToken cancellationToken = default);
    Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default);
}

/// <summary>Authenticated, antiforgery-protected BFF transport for the admin facility preference.</summary>
public sealed class AdminFacilityHttpService(HttpClient client) : IAdminFacilityService
{
    public const string Route = "api/profile/preferences/admin-facility";

    public async Task<Guid?> GetAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.CacheControl = new() { NoStore = true };
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AdminFacilityPreferenceDTO>(cancellationToken)
            ?? throw new HttpRequestException("Missing admin facility snapshot.")).FacilityId;
    }

    public async Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync(Route, new UpdateAdminFacilityPreferenceRequest(facilityId), cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AdminFacilityPreferenceDTO>(cancellationToken)
            ?? throw new HttpRequestException("Missing saved admin facility snapshot.")).FacilityId;
    }
}
