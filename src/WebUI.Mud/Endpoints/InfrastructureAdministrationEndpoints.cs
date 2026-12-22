using VeloTime.Module.Access.Interface;
using VeloTime.WebUI.Mud.Client.Services;
using Facilities = VeloTime.Module.Facilities.Interface.Data;
using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class InfrastructureAdministrationEndpoints
{
    internal static void MapInfrastructureAdministrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var lookups = endpoints.MapGroup("/admin/lookups").RequireAuthorization(AccessPolicies.References);
        lookups.MapGet("/facilities", async (IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetFacilitiesAsync(cancellationToken)));
        lookups.MapGet("/facilities/{facilityId:guid}/layouts", async (Guid facilityId, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetLayoutsAsync(facilityId, cancellationToken)));
        lookups.MapGet("/installations", async (IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetInstallationsAsync(cancellationToken)));

        var facilities = endpoints.MapGroup("/admin/facilities").RequireAuthorization(AccessPolicies.Facilities);
        facilities.MapPost("", async (Facilities.SaveFacilityRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SaveFacilityAsync(null, request, cancellationToken)));
        facilities.MapPut("/{id:guid}", async (Guid id, Facilities.SaveFacilityRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SaveFacilityAsync(id, request, cancellationToken)));
        facilities.MapDelete("/{id:guid}", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => { await service.DeleteFacilityAsync(id, cancellationToken); return Results.NoContent(); });
        facilities.MapGet("/visibility", async (IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetFacilityVisibilityAsync(cancellationToken)));
        facilities.MapGet("/{id:guid}/subscription", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetFacilitySubscriptionAsync(id, cancellationToken)));
        endpoints.MapPut("/admin/facilities/{id:guid}/subscription/{feature}", async (Guid id, string feature, Facilities.SetFacilitySubscriptionRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.SetFacilitySubscriptionAsync(id, feature, request, cancellationToken)))
            .RequireAuthorization(AccessPolicies.FacilitySubscriptions);
        facilities.MapGet("/{facilityId:guid}/sports", async (Guid facilityId, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetFacilitySportsAsync(facilityId, cancellationToken)));
        facilities.MapPut("/{facilityId:guid}/sports", async (Guid facilityId, Facilities.SetFacilitySportRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SetFacilitySportAsync(facilityId, request, cancellationToken)));
        facilities.MapPost("/{facilityId:guid}/layouts", async (Guid facilityId, Facilities.SaveCourseLayoutRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.CreateLayoutAsync(facilityId, request, cancellationToken)));
        facilities.MapGet("/{facilityId:guid}/layouts/{id:guid}/history", async (Guid facilityId, Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetLayoutHistoryAsync(facilityId, id, cancellationToken)));
        facilities.MapPut("/{facilityId:guid}/layouts/{id:guid}/revision", async (Guid facilityId, Guid id, Facilities.SetCourseLayoutRevisionRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SetLayoutRevisionAsync(facilityId, id, request, cancellationToken)));
        facilities.MapPut("/{facilityId:guid}/layouts/{id:guid}/assignment", async (Guid facilityId, Guid id, Facilities.SetFacilityLayoutAssignmentRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SetLayoutAssignmentAsync(facilityId, id, request, cancellationToken)));
        facilities.MapPut("/{facilityId:guid}/layouts/{id:guid}/outline", async (Guid facilityId, Guid id, Facilities.SetCourseLayoutOutlineRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SetLayoutOutlineAsync(facilityId, id, request, cancellationToken)));
        facilities.MapPut("/{facilityId:guid}/location", async (Guid facilityId, Facilities.SetFacilityLocationRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SetFacilityLocationAsync(facilityId, request, cancellationToken)));
        facilities.MapDelete("/{facilityId:guid}/layouts/{id:guid}", async (Guid facilityId, Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => { await service.DeleteLayoutAsync(facilityId, id, cancellationToken); return Results.NoContent(); });
        endpoints.MapPut("/admin/coursepoints/{id:guid}/timing-link", async (Guid id, Facilities.SetCoursePointTimingLinkRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) =>
        { await service.SetTimingLinkAsync(id, request.TimingPointId, cancellationToken); return Results.NoContent(); }).RequireAuthorization(AccessPolicies.TimingLink);
        endpoints.MapGet("/admin/coursepoints/{id:guid}/timing-associations", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetCoursePointTimingAssociationsAsync(id, cancellationToken)))
            .RequireAuthorization(AccessPolicies.TimingLink);
        endpoints.MapPut("/admin/coursepoints/{id:guid}/timing-association", async (Guid id, Facilities.SetCoursePointTimingAssociationRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.SetCoursePointTimingAssociationAsync(id, request, cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.TimingLink);

        // The admin installation list: installations at facilities where the caller views or manages timing.
        endpoints.MapGet("/admin/timing/installations", async (Guid? facilityId, IInfrastructureAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetManagedInstallationsAsync(facilityId, cancellationToken)))
            .RequireAuthorization(AccessPolicies.TimingView);
        // Entry gate: Timing checks timing.manage on each installation's facility (creating one needs the platform).
        var installations = endpoints.MapGroup("/admin/timing/installations").RequireAuthorization(AccessPolicies.Installations);
        installations.MapPost("", async (Timing.SaveInstallationRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SaveInstallationAsync(null, request, cancellationToken)));
        installations.MapPut("/{id:guid}", async (Guid id, Timing.SaveInstallationRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SaveInstallationAsync(id, request, cancellationToken)));
        installations.MapDelete("/{id:guid}", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => { await service.DeleteInstallationAsync(id, cancellationToken); return Results.NoContent(); });
        installations.MapGet("/{id:guid}/facility-assignments", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetInstallationFacilityAssignmentsAsync(id, cancellationToken)));
        installations.MapPost("/{id:guid}/enrollment-code", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.IssueAgentEnrollmentCodeAsync(id, cancellationToken)));
        installations.MapPost("/{id:guid}/revoke", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.RevokeAgentAsync(id, cancellationToken)));
        installations.MapPost("/{id:guid}/reactivate", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.ReactivateAgentAsync(id, cancellationToken)));
        installations.MapGet("/{id:guid}/registry-access", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetAgentRegistryAccessAsync(id, cancellationToken)));
        installations.MapPost("/{id:guid}/registry-access/password", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.IssueAgentRegistryPasswordAsync(id, cancellationToken)));
        installations.MapDelete("/{id:guid}/registry-access", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => { await service.RevokeAgentRegistryAccessAsync(id, cancellationToken); return Results.NoContent(); });
        installations.MapPost("/{id:guid}/capabilities/refresh", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => { await service.RefreshInstallationCapabilitiesAsync(id, cancellationToken); return Results.Accepted(); });
        // Remote agent configuration: platform administrators only (docs/agent-remote-configuration-plan.md, section 7).
        installations.MapGet("/{id:guid}/configuration", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetAgentConfigurationAsync(id, cancellationToken)))
            .RequireAuthorization(AccessPolicies.Timing);
        installations.MapPut("/{id:guid}/configuration", async (Guid id, Timing.SaveAgentConfigurationRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SaveAgentConfigurationAsync(id, request, cancellationToken)))
            .RequireAuthorization(AccessPolicies.Timing);
        installations.MapGet("/{id:guid}/configuration/versions", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetAgentConfigurationVersionsAsync(id, cancellationToken)))
            .RequireAuthorization(AccessPolicies.Timing);
        endpoints.MapGet("/admin/timing/agent-types", async (IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetAgentTypesAsync(cancellationToken)))
            .RequireAuthorization(AccessPolicies.Installations);
        installations.MapGet("/{id:guid}/passing-replays", async (Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.GetPassingReplaysAsync(id, cancellationToken)));
        installations.MapPost("/{id:guid}/passing-replays", async (Guid id, Timing.CreatePassingReplayRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.RequestPassingReplayAsync(id, request, cancellationToken)));
        installations.MapPost("/{installationId:guid}/points", async (Guid installationId, Timing.SaveTimingPointRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SaveTimingPointAsync(installationId, null, request, cancellationToken)));
        installations.MapPut("/{installationId:guid}/points/{id:guid}", async (Guid installationId, Guid id, Timing.SaveTimingPointRequest request, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => Results.Ok(await service.SaveTimingPointAsync(installationId, id, request, cancellationToken)));
        installations.MapDelete("/{installationId:guid}/points/{id:guid}", async (Guid installationId, Guid id, IInfrastructureAdministrationService service, CancellationToken cancellationToken) => { await service.DeleteTimingPointAsync(installationId, id, cancellationToken); return Results.NoContent(); });
    }
}