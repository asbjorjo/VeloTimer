using Facilities = VeloTime.Module.Facilities.Interface.Data;
using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public sealed class InfrastructureAdministrationHttpService(HttpClient httpClient) : IInfrastructureAdministrationService
{
    private readonly AdministrationHttpClient client = new(httpClient);
    public async Task<IReadOnlyList<Facilities.FacilityDTO>> GetFacilitiesAsync(CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Facilities.FacilityDTO>>(HttpMethod.Get, "api/admin/lookups/facilities", null, cancellationToken) ?? [];
    public async Task<IReadOnlyList<Facilities.CourseLayoutDTO>> GetLayoutsAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Facilities.CourseLayoutDTO>>(HttpMethod.Get, $"api/admin/lookups/facilities/{facilityId}/layouts", null, cancellationToken) ?? [];
    public async Task<Facilities.FacilityDTO> SaveFacilityAsync(Guid? id, Facilities.SaveFacilityRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.FacilityDTO>(id.HasValue ? HttpMethod.Put : HttpMethod.Post, $"api/admin/facilities{Suffix(id)}", request, cancellationToken) ?? throw new HttpRequestException("Missing facility response.");
    public Task DeleteFacilityAsync(Guid id, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Delete, $"api/admin/facilities/{id}", null, cancellationToken);
    public async Task<Facilities.FacilityVisibilitySnapshot> GetFacilityVisibilityAsync(CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.FacilityVisibilitySnapshot>(HttpMethod.Get, "api/admin/facilities/visibility", null, cancellationToken) ?? new();
    public async Task<Facilities.FacilitySubscriptionDTO> GetFacilitySubscriptionAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.FacilitySubscriptionDTO>(HttpMethod.Get, $"api/admin/facilities/{facilityId}/subscription", null, cancellationToken)
        ?? throw new HttpRequestException("Missing subscription response.");
    public async Task<Facilities.FacilitySubscriptionDTO> SetFacilitySubscriptionAsync(Guid facilityId, string feature, Facilities.SetFacilitySubscriptionRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.FacilitySubscriptionDTO>(HttpMethod.Put, $"api/admin/facilities/{facilityId}/subscription/{Uri.EscapeDataString(feature)}", request, cancellationToken)
        ?? throw new HttpRequestException("Missing subscription response.");
    public async Task<IReadOnlyList<Facilities.FacilitySportAssignmentDTO>> GetFacilitySportsAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Facilities.FacilitySportAssignmentDTO>>(HttpMethod.Get, $"api/admin/facilities/{facilityId}/sports", null, cancellationToken) ?? [];
    public async Task<Facilities.SetFacilitySportResponse> SetFacilitySportAsync(Guid facilityId, Facilities.SetFacilitySportRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.SetFacilitySportResponse>(HttpMethod.Put, $"api/admin/facilities/{facilityId}/sports", request, cancellationToken)
        ?? throw new HttpRequestException("Missing sport response.");
    public async Task<Facilities.CourseLayoutDTO> CreateLayoutAsync(Guid facilityId, Facilities.SaveCourseLayoutRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.CourseLayoutDTO>(HttpMethod.Post, $"api/admin/facilities/{facilityId}/layouts", request, cancellationToken) ?? throw new HttpRequestException("Missing layout response.");
    public async Task<Facilities.CourseLayoutHistoryDTO> GetLayoutHistoryAsync(Guid facilityId, Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.CourseLayoutHistoryDTO>(HttpMethod.Get, $"api/admin/facilities/{facilityId}/layouts/{id}/history", null, cancellationToken)
        ?? throw new HttpRequestException("The layout history is missing.");
    public Task<Facilities.SetCourseLayoutRevisionResponse> SetLayoutRevisionAsync(Guid facilityId, Guid id, Facilities.SetCourseLayoutRevisionRequest request, CancellationToken cancellationToken = default) =>
        client.SendLayoutRevisionAsync($"api/admin/facilities/{facilityId}/layouts/{id}/revision", request, cancellationToken);
    public async Task<Facilities.SetFacilityLayoutAssignmentResponse> SetLayoutAssignmentAsync(Guid facilityId, Guid id, Facilities.SetFacilityLayoutAssignmentRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.SetFacilityLayoutAssignmentResponse>(HttpMethod.Put, $"api/admin/facilities/{facilityId}/layouts/{id}/assignment", request, cancellationToken)
        ?? throw new HttpRequestException("Missing layout assignment response.");
    public Task DeleteLayoutAsync(Guid facilityId, Guid id, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Delete, $"api/admin/facilities/{facilityId}/layouts/{id}", null, cancellationToken);
    public async Task<Facilities.CourseLayoutDTO> SetLayoutOutlineAsync(Guid facilityId, Guid id, Facilities.SetCourseLayoutOutlineRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.CourseLayoutDTO>(HttpMethod.Put, $"api/admin/facilities/{facilityId}/layouts/{id}/outline", request, cancellationToken)
        ?? throw new HttpRequestException("Missing layout response.");
    public async Task<Facilities.FacilityDTO> SetFacilityLocationAsync(Guid facilityId, Facilities.SetFacilityLocationRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Facilities.FacilityDTO>(HttpMethod.Put, $"api/admin/facilities/{facilityId}/location", request, cancellationToken)
        ?? throw new HttpRequestException("Missing facility response.");
    public Task SetTimingLinkAsync(Guid pointId, Guid? timingPointId, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Put, $"api/admin/coursepoints/{pointId}/timing-link", new Facilities.SetCoursePointTimingLinkRequest(timingPointId), cancellationToken);
    public async Task<IReadOnlyList<Facilities.CoursePointTimingAssociationSnapshot>> GetCoursePointTimingAssociationsAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Facilities.CoursePointTimingAssociationSnapshot>>(HttpMethod.Get, $"api/admin/coursepoints/{id}/timing-associations", null, cancellationToken)
        ?? throw new HttpRequestException("The coursepoint timing-association schedule is missing.");
    public Task SetCoursePointTimingAssociationAsync(Guid id, Facilities.SetCoursePointTimingAssociationRequest request, CancellationToken cancellationToken = default) =>
        client.SendTimingAssociationAsync($"api/admin/coursepoints/{id}/timing-association", request, cancellationToken);
    public async Task<IReadOnlyList<Timing.InstallationDTO>> GetInstallationsAsync(CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Timing.InstallationDTO>>(HttpMethod.Get, "api/admin/lookups/installations", null, cancellationToken) ?? [];
    public async Task<IReadOnlyList<Timing.InstallationDTO>> GetManagedInstallationsAsync(Guid? facilityId = null, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Timing.InstallationDTO>>(HttpMethod.Get,
            facilityId is { } id ? $"api/admin/timing/installations?facilityId={id}" : "api/admin/timing/installations", null, cancellationToken) ?? [];
    public async Task<Timing.InstallationDTO> SaveInstallationAsync(Guid? id, Timing.SaveInstallationRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.InstallationDTO>(id.HasValue ? HttpMethod.Put : HttpMethod.Post, $"api/admin/timing/installations{Suffix(id)}", request, cancellationToken) ?? throw new HttpRequestException("Missing installation response.");
    public async Task<IReadOnlyList<Timing.InstallationFacilityAssignmentDTO>> GetInstallationFacilityAssignmentsAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Timing.InstallationFacilityAssignmentDTO>>(HttpMethod.Get, $"api/admin/timing/installations/{id}/facility-assignments", null, cancellationToken) ?? [];
    public Task DeleteInstallationAsync(Guid id, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Delete, $"api/admin/timing/installations/{id}", null, cancellationToken);
    public async Task<Timing.EnrollmentCodeDTO> IssueAgentEnrollmentCodeAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.EnrollmentCodeDTO>(HttpMethod.Post, $"api/admin/timing/installations/{id}/enrollment-code", null, cancellationToken) ?? throw new HttpRequestException("Missing enrollment code response.");
    public async Task<Timing.InstallationDTO> RevokeAgentAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.InstallationDTO>(HttpMethod.Post, $"api/admin/timing/installations/{id}/revoke", null, cancellationToken) ?? throw new HttpRequestException("Missing installation response.");
    public async Task<Timing.EnrollmentCodeDTO> ReactivateAgentAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.EnrollmentCodeDTO>(HttpMethod.Post, $"api/admin/timing/installations/{id}/reactivate", null, cancellationToken) ?? throw new HttpRequestException("Missing enrollment code response.");
    public async Task<Timing.AgentRegistryAccessDTO> GetAgentRegistryAccessAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.AgentRegistryAccessDTO>(HttpMethod.Get, $"api/admin/timing/installations/{id}/registry-access", null, cancellationToken) ?? throw new HttpRequestException("Missing registry access response.");
    public async Task<Timing.AgentRegistryPasswordDTO> IssueAgentRegistryPasswordAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.AgentRegistryPasswordDTO>(HttpMethod.Post, $"api/admin/timing/installations/{id}/registry-access/password", null, cancellationToken) ?? throw new HttpRequestException("Missing registry password response.");
    public Task RevokeAgentRegistryAccessAsync(Guid id, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Delete, $"api/admin/timing/installations/{id}/registry-access", null, cancellationToken);
    public Task RefreshInstallationCapabilitiesAsync(Guid id, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Post, $"api/admin/timing/installations/{id}/capabilities/refresh", null, cancellationToken);
    public async Task<Timing.AgentConfigurationDTO> GetAgentConfigurationAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.AgentConfigurationDTO>(HttpMethod.Get, $"api/admin/timing/installations/{id}/configuration", null, cancellationToken) ?? throw new HttpRequestException("Missing agent configuration response.");
    public async Task<Timing.AgentConfigurationVersionDTO> SaveAgentConfigurationAsync(Guid id, Timing.SaveAgentConfigurationRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.AgentConfigurationVersionDTO>(HttpMethod.Put, $"api/admin/timing/installations/{id}/configuration", request, cancellationToken) ?? throw new HttpRequestException("Missing agent configuration version response.");
    public async Task<IReadOnlyList<Timing.AgentConfigurationVersionDTO>> GetAgentConfigurationVersionsAsync(Guid id, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Timing.AgentConfigurationVersionDTO>>(HttpMethod.Get, $"api/admin/timing/installations/{id}/configuration/versions", null, cancellationToken) ?? [];
    public async Task<IReadOnlyList<string>> GetAgentTypesAsync(CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<string>>(HttpMethod.Get, "api/admin/timing/agent-types", null, cancellationToken) ?? [];
    public async Task<IReadOnlyList<Timing.PassingReplayRequestDTO>> GetPassingReplaysAsync(Guid installationId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Timing.PassingReplayRequestDTO>>(HttpMethod.Get, $"api/admin/timing/installations/{installationId}/passing-replays", null, cancellationToken) ?? [];
    public async Task<Timing.PassingReplayRequestDTO> RequestPassingReplayAsync(Guid installationId, Timing.CreatePassingReplayRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.PassingReplayRequestDTO>(HttpMethod.Post, $"api/admin/timing/installations/{installationId}/passing-replays", request, cancellationToken) ?? throw new HttpRequestException("Missing passing replay response.");
    public async Task<Timing.TimingPointDTO> SaveTimingPointAsync(Guid installationId, Guid? id, Timing.SaveTimingPointRequest request, CancellationToken cancellationToken = default) =>
        await client.SendAsync<Timing.TimingPointDTO>(id.HasValue ? HttpMethod.Put : HttpMethod.Post, $"api/admin/timing/installations/{installationId}/points{Suffix(id)}", request, cancellationToken) ?? throw new HttpRequestException("Missing timing point response.");
    public Task DeleteTimingPointAsync(Guid installationId, Guid id, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Delete, $"api/admin/timing/installations/{installationId}/points/{id}", null, cancellationToken);
    private static string Suffix(Guid? id) => id.HasValue ? $"/{id}" : "";
}