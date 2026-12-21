using Facilities = VeloTime.Module.Facilities.Interface.Data;
using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public interface IInfrastructureAdministrationService
{
    Task<IReadOnlyList<Facilities.FacilityDTO>> GetFacilitiesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Facilities.CourseLayoutDTO>> GetLayoutsAsync(Guid facilityId, CancellationToken cancellationToken = default);
    Task<Facilities.FacilityDTO> SaveFacilityAsync(Guid? id, Facilities.SaveFacilityRequest request, CancellationToken cancellationToken = default);
    Task DeleteFacilityAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Which facilities have Website and Info screens in effect now (docs/facility-subscription-plan.md).</summary>
    Task<Facilities.FacilityVisibilitySnapshot> GetFacilityVisibilityAsync(CancellationToken cancellationToken = default);
    Task<Facilities.FacilitySubscriptionDTO> GetFacilitySubscriptionAsync(Guid facilityId, CancellationToken cancellationToken = default);
    /// <summary>Platform admins only. A refused change throws an HttpRequestException carrying the reason.</summary>
    Task<Facilities.FacilitySubscriptionDTO> SetFacilitySubscriptionAsync(Guid facilityId, string feature, Facilities.SetFacilitySubscriptionRequest request, CancellationToken cancellationToken = default);
    /// <summary>The facility's dated sports in start order (docs/multi-sport-plan.md).</summary>
    Task<IReadOnlyList<Facilities.FacilitySportAssignmentDTO>> GetFacilitySportsAsync(Guid facilityId, CancellationToken cancellationToken = default);
    /// <summary>Sets the facility's sport over an interval; Statistics recomputes that interval.</summary>
    Task<Facilities.SetFacilitySportResponse> SetFacilitySportAsync(Guid facilityId, Facilities.SetFacilitySportRequest request, CancellationToken cancellationToken = default);
    Task<Facilities.CourseLayoutDTO> CreateLayoutAsync(Guid facilityId, Facilities.SaveCourseLayoutRequest request, CancellationToken cancellationToken = default);
    Task<Facilities.CourseLayoutHistoryDTO> GetLayoutHistoryAsync(Guid facilityId, Guid id, CancellationToken cancellationToken = default);
    /// <summary>Throws <see cref="CourseLayoutRevisionConflictException"/> when the interval overlaps revisions that need confirmation.</summary>
    Task<Facilities.SetCourseLayoutRevisionResponse> SetLayoutRevisionAsync(Guid facilityId, Guid id, Facilities.SetCourseLayoutRevisionRequest request, CancellationToken cancellationToken = default);
    Task<Facilities.SetFacilityLayoutAssignmentResponse> SetLayoutAssignmentAsync(Guid facilityId, Guid id, Facilities.SetFacilityLayoutAssignmentRequest request, CancellationToken cancellationToken = default);
    Task DeleteLayoutAsync(Guid facilityId, Guid id, CancellationToken cancellationToken = default);
    /// <summary>Sets or clears the layout's map outline (docs/track-map-plan.md); a null outline clears it.</summary>
    Task<Facilities.CourseLayoutDTO> SetLayoutOutlineAsync(Guid facilityId, Guid id, Facilities.SetCourseLayoutOutlineRequest request, CancellationToken cancellationToken = default);
    /// <summary>Sets or clears the facility's map pin; both coordinates null clears it.</summary>
    Task<Facilities.FacilityDTO> SetFacilityLocationAsync(Guid facilityId, Facilities.SetFacilityLocationRequest request, CancellationToken cancellationToken = default);
    Task SetTimingLinkAsync(Guid pointId, Guid? timingPointId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Facilities.CoursePointTimingAssociationSnapshot>> GetCoursePointTimingAssociationsAsync(Guid id, CancellationToken cancellationToken = default);
    Task SetCoursePointTimingAssociationAsync(Guid id, Facilities.SetCoursePointTimingAssociationRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Timing.InstallationDTO>> GetInstallationsAsync(CancellationToken cancellationToken = default);
    /// <summary>Installations at facilities where the user views or manages timing (every one for platform callers).</summary>
    Task<IReadOnlyList<Timing.InstallationDTO>> GetManagedInstallationsAsync(Guid? facilityId = null, CancellationToken cancellationToken = default);
    Task<Timing.InstallationDTO> SaveInstallationAsync(Guid? id, Timing.SaveInstallationRequest request, CancellationToken cancellationToken = default);
    /// <summary>The installation's dated facility assignments, oldest first.</summary>
    Task<IReadOnlyList<Timing.InstallationFacilityAssignmentDTO>> GetInstallationFacilityAssignmentsAsync(Guid id, CancellationToken cancellationToken = default);
    Task DeleteInstallationAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>A one-time enrollment code for the installation's agent, replacing any earlier one (docs/agent-onboarding-plan.md).</summary>
    Task<Timing.EnrollmentCodeDTO> IssueAgentEnrollmentCodeAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Revokes the installation's agent: Timing refuses its messages and its credentials stop working.</summary>
    Task<Timing.InstallationDTO> RevokeAgentAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Brings a revoked agent back as pending, with a fresh enrollment code.</summary>
    Task<Timing.EnrollmentCodeDTO> ReactivateAgentAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>The installation's pull-only agent registry login, without passwords (docs/agent-registry-access-plan.md).</summary>
    Task<Timing.AgentRegistryAccessDTO> GetAgentRegistryAccessAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Creates the login if needed and generates a password, shown once. Throws status 503 when no registry is configured or it cannot be reached.</summary>
    Task<Timing.AgentRegistryPasswordDTO> IssueAgentRegistryPasswordAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Deletes the installation's registry login; all its passwords stop working.</summary>
    Task RevokeAgentRegistryAccessAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Asks the installation's agent for a fresh capability report; it arrives asynchronously.</summary>
    Task RefreshInstallationCapabilitiesAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>The installation's remote agent configuration and the agent's status (platform admins only; secrets are never included).</summary>
    Task<Timing.AgentConfigurationDTO> GetAgentConfigurationAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>
    /// Saves the next configuration version. A version that does not fit the schema throws an HttpRequestException with
    /// status 422 whose message holds one problem per line; a newer saved version throws 409.
    /// </summary>
    Task<Timing.AgentConfigurationVersionDTO> SaveAgentConfigurationAsync(Guid id, Timing.SaveAgentConfigurationRequest request, CancellationToken cancellationToken = default);
    /// <summary>Saved configuration versions, newest first (secret values are never included).</summary>
    Task<IReadOnlyList<Timing.AgentConfigurationVersionDTO>> GetAgentConfigurationVersionsAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Agent types that have reported settings, offered when an installation is registered.</summary>
    Task<IReadOnlyList<string>> GetAgentTypesAsync(CancellationToken cancellationToken = default);
    /// <summary>The installation's passing replays, newest first.</summary>
    Task<IReadOnlyList<Timing.PassingReplayRequestDTO>> GetPassingReplaysAsync(Guid installationId, CancellationToken cancellationToken = default);
    /// <summary>Asks the installation's agent to send passings again. A refused request throws an HttpRequestException whose message is the reason code.</summary>
    Task<Timing.PassingReplayRequestDTO> RequestPassingReplayAsync(Guid installationId, Timing.CreatePassingReplayRequest request, CancellationToken cancellationToken = default);
    Task<Timing.TimingPointDTO> SaveTimingPointAsync(Guid installationId, Guid? id, Timing.SaveTimingPointRequest request, CancellationToken cancellationToken = default);
    Task DeleteTimingPointAsync(Guid installationId, Guid id, CancellationToken cancellationToken = default);
}

public sealed class TimingAssociationConflictException(
    Facilities.TimingAssociationConflictPreview preview,
    Exception? innerException = null)
    : HttpRequestException("The timing-point association conflicts with an existing schedule.", innerException,
        System.Net.HttpStatusCode.Conflict)
{
    public Facilities.TimingAssociationConflictPreview Preview { get; } = preview;
}

public sealed class CourseLayoutRevisionConflictException(
    Facilities.CourseLayoutRevisionConflictPreview preview,
    Exception? innerException = null)
    : HttpRequestException("The layout revision replaces existing revisions and needs confirmation.", innerException,
        System.Net.HttpStatusCode.Conflict)
{
    public Facilities.CourseLayoutRevisionConflictPreview Preview { get; } = preview;
}
