namespace VeloTime.WebUI.Mud.Client.Services;

public class FacilityHttpService(HttpClient httpClient) : IFacilityService
{
    public async Task<IEnumerable<FacilityView>> GetFacilitiesAsync(CancellationToken cancellationToken)
    {
        var url = "api/facilities";

        return await httpClient.GetFromJsonAsync<IEnumerable<FacilityView>>(url, cancellationToken) ?? Enumerable.Empty<FacilityView>();
    }

    public async Task<IEnumerable<FacilityView>> GetVisibleFacilitiesAsync(CancellationToken cancellationToken) =>
        await httpClient.GetFromJsonAsync<IEnumerable<FacilityView>>("api/facilities/visible", cancellationToken) ?? [];

    public async Task<IEnumerable<InstallationView>> GetInstallationsAsync(Guid id, CancellationToken cancellationToken)
    {
        var url = $"api/facilities/{id}/installations";

        return await httpClient.GetFromJsonAsync<IEnumerable<InstallationView>>(url, cancellationToken: cancellationToken) ?? Enumerable.Empty<InstallationView>();
    }

    public async Task<IEnumerable<CourseLayoutView>> GetFacilityLayoutsAsync(Guid id, CancellationToken tokenToken)
    {
        var url = $"api/facilities/{id}/layouts";

        return await httpClient.GetFromJsonAsync<IEnumerable<CourseLayoutView>>(url, cancellationToken: tokenToken) ?? Enumerable.Empty<CourseLayoutView>();
    }

    public async Task<CourseLayoutDetailView> GetCourseLayoutDetailAsync(Guid layoutId, CancellationToken cancellationToken = default)
    {
        var url = $"api/layouts/{layoutId}";

        return await httpClient.GetFromJsonAsync<CourseLayoutDetailView>(url, cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Layout not found.");
    }

    public async Task<IReadOnlyList<SessionLapPointView>> GetLapPointsAsync(Guid facilityId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<SessionLapPointView>>(SessionLapPoints.Url(facilityId, at), cancellationToken) ?? [];
}
