using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Mapping;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Api.Endpoints;

internal static class TimingAdministrationEndpoints
{
    internal static void MapTimingAdministrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Installation administration is facility-scoped (api/access-contract.md "Facility scope (phase 2)"): the group
        // opens for timing.manage on any facility and each route checks the installation's current facility.
        var admin = endpoints.MapGroup("/admin/installations").RequireAuthorization(AccessPolicies.Installations)
            .AddEndpointFilter<AdministrationDependencyFilter>();
        admin.MapPost("", CreateInstallation).WithName("CreateManagedInstallation").Produces<InstallationDTO>(201)
            .Produces(StatusCodes.Status403Forbidden);
        admin.MapPut("/{id:guid}", UpdateInstallation).WithName("UpdateManagedInstallation").Produces<InstallationDTO>()
            .Produces(StatusCodes.Status403Forbidden);
        admin.MapDelete("/{id:guid}", DeleteInstallation).WithName("DeleteManagedInstallation").Produces(StatusCodes.Status204NoContent)
            .RequireInstallationManage();
        admin.MapPost("/{id:guid}/capabilities/refresh", async (Guid id, TimingAdministrationService service, CancellationToken cancellationToken) =>
            Results.Accepted(value: new CapabilityReportRequestedDTO { RequestId = await service.RequestCapabilityReportAsync(id, cancellationToken) }))
            .WithName("RefreshInstallationCapabilities").Produces<CapabilityReportRequestedDTO>(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status404NotFound).RequireInstallationManage();
        // Agent onboarding (docs/agent-onboarding-plan.md): one-time enrollment codes, revoke and reactivate.
        admin.MapPost("/{id:guid}/enrollment-code", async (Guid id, AgentRegistrationService registrations, CancellationToken cancellationToken) =>
                Results.Ok((await registrations.IssueEnrollmentCodeAsync(id, cancellationToken)).ToDto()))
            .WithName("IssueAgentEnrollmentCode").WithSummary("Issues a one-time enrollment code for the installation's agent, replacing any earlier one")
            .Produces<EnrollmentCodeDTO>().Produces(StatusCodes.Status404NotFound).Produces(StatusCodes.Status409Conflict)
            .RequireInstallationManage();
        admin.MapPost("/{id:guid}/revoke", async (Guid id, AgentRegistrationService registrations, CancellationToken cancellationToken) =>
                Results.Ok((await registrations.RevokeAsync(id, cancellationToken)).ToDto()))
            .WithName("RevokeAgent").WithSummary("Revokes the installation's agent: its messages are dead-lettered and its credentials stop working")
            .Produces<InstallationDTO>().Produces(StatusCodes.Status404NotFound).RequireInstallationManage();
        admin.MapPost("/{id:guid}/reactivate", async (Guid id, AgentRegistrationService registrations, CancellationToken cancellationToken) =>
                Results.Ok((await registrations.ReactivateAsync(id, cancellationToken)).ToDto()))
            .WithName("ReactivateAgent").WithSummary("Brings a revoked agent back as pending with a fresh enrollment code")
            .Produces<EnrollmentCodeDTO>().Produces(StatusCodes.Status404NotFound).Produces(StatusCodes.Status409Conflict)
            .RequireInstallationManage();
        // Pull-only login to the agent container registry for the installation's operator (docs/agent-registry-access-plan.md).
        admin.MapGet("/{id:guid}/registry-access", (Guid id, AgentRegistryAccessService registry, CancellationToken cancellationToken) =>
                RegistryAsync(async () => Results.Ok(await registry.GetAsync(id, cancellationToken))))
            .WithName("GetAgentRegistryAccess").WithSummary("The installation's agent registry login and its password expiry dates; never the passwords")
            .Produces<AgentRegistryAccessDTO>().Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireInstallationManage();
        admin.MapPost("/{id:guid}/registry-access/password", (Guid id, AgentRegistryAccessService registry, CancellationToken cancellationToken) =>
                RegistryAsync(async () => Results.Ok(await registry.IssuePasswordAsync(id, cancellationToken))))
            .WithName("IssueAgentRegistryPassword")
            .WithSummary("Creates the installation's pull-only registry login if needed and generates a password, shown once; an older password keeps working until it expires")
            .Produces<AgentRegistryPasswordDTO>().Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireInstallationManage();
        admin.MapDelete("/{id:guid}/registry-access", (Guid id, AgentRegistryAccessService registry, CancellationToken cancellationToken) =>
                RegistryAsync(async () =>
                {
                    await registry.RevokeAsync(id, cancellationToken);
                    return Results.NoContent();
                }))
            .WithName("RevokeAgentRegistryAccess").WithSummary("Deletes the installation's registry login: all its passwords stop working")
            .Produces(StatusCodes.Status204NoContent).Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireInstallationManage();
        admin.MapPost("/{id:guid}/passing-replays", CreatePassingReplay)
            .WithName("CreatePassingReplay").Produces<PassingReplayRequestDTO>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).Produces(StatusCodes.Status404NotFound).RequireInstallationManage();
        admin.MapGet("/{id:guid}/passing-replays", async (Guid id, PassingReplayRequestService replays, CancellationToken cancellationToken, int limit = 50) =>
                Results.Ok((await replays.ListAsync(id, limit, cancellationToken)).Select(replay => replay.ToDto()).ToList()))
            .WithName("ListPassingReplays").Produces<List<PassingReplayRequestDTO>>().Produces(StatusCodes.Status404NotFound)
            .RequireInstallationManage();
        admin.MapGet("/{id:guid}/passing-replays/{requestId:guid}", async (Guid id, Guid requestId, PassingReplayRequestService replays, CancellationToken cancellationToken) =>
                Results.Ok((await replays.GetAsync(id, requestId, cancellationToken)).ToDto()))
            .WithName("GetPassingReplay").Produces<PassingReplayRequestDTO>().Produces(StatusCodes.Status404NotFound)
            .RequireInstallationManage();
        admin.MapPost("/{installationId:guid}/points", async (Guid installationId, SaveTimingPointRequest request, TimingAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.SavePointAsync(installationId, null, request, cancellationToken)).ToDto())).WithName("CreateTimingPoint").Produces<TimingPointDTO>()
            .RequireInstallationManage("installationId");
        admin.MapPut("/{installationId:guid}/points/{id:guid}", async (Guid installationId, Guid id, SaveTimingPointRequest request, TimingAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.SavePointAsync(installationId, id, request, cancellationToken)).ToDto())).WithName("UpdateTimingPoint").Produces<TimingPointDTO>()
            .RequireInstallationManage("installationId");
        admin.MapDelete("/{installationId:guid}/points/{id:guid}", async (Guid installationId, Guid id, TimingAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.DeletePointAsync(installationId, id, cancellationToken);
            return Results.NoContent();
        }).WithName("DeleteTimingPoint").Produces(StatusCodes.Status204NoContent).RequireInstallationManage("installationId");

        // Remote agent configuration (docs/agent-remote-configuration-plan.md, section 7): platform administrators only,
        // since settings include connection strings and decoder credentials (owner decision 2026-12-12).
        var configuration = endpoints.MapGroup("/admin/installations/{id:guid}/configuration").RequireAuthorization(AccessPolicies.Timing)
            .WithTags(["Agent configuration"]);
        configuration.MapGet("", async (Guid id, AgentConfigurationService configurations, CancellationToken cancellationToken) =>
                await FoundAsync(() => configurations.GetAsync(id, cancellationToken)))
            .WithName("GetAgentConfigurationForAdmin").WithSummary("The installation's agent settings schema, current version and the agent's status; secret values are never included")
            .Produces<AgentConfigurationDTO>().Produces(StatusCodes.Status404NotFound);
        configuration.MapPut("", SaveAgentConfiguration).WithName("SaveAgentConfiguration")
            .WithSummary("Saves the next configuration version after checking it against the schema, and tells the agent")
            .Produces<AgentConfigurationVersionDTO>().Produces(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        configuration.MapGet("/versions", async (Guid id, AgentConfigurationService configurations, CancellationToken cancellationToken, int limit = 50) =>
                await FoundAsync(() => configurations.ListVersionsAsync(id, limit, cancellationToken)))
            .WithName("ListAgentConfigurationVersions").WithSummary("Saved configuration versions, newest first")
            .Produces<List<AgentConfigurationVersionDTO>>().Produces(StatusCodes.Status404NotFound);

        // Agent types with reported settings, offered when an installation is registered before its agent first starts.
        endpoints.MapGet("/admin/agent-types", async (AgentConfigurationService configurations, CancellationToken cancellationToken) =>
                Results.Ok(await configurations.ListAgentTypesAsync(cancellationToken)))
            .RequireAuthorization(AccessPolicies.Installations)
            .WithName("ListAgentTypes").WithTags(["Agent configuration"])
            .WithSummary("Agent types that have reported their settings, by name").Produces<List<string>>();

        // The admin pages' installation list, limited to facilities where the caller may view or manage timing.
        endpoints.MapGet("/admin/installations", ListManagedInstallations)
            .RequireAuthorization(AccessPolicies.TimingView)
            .WithName("ListManagedInstallations")
            .WithSummary("Installations at facilities where the caller holds timing.view or timing.manage; unassigned ones need the platform");

        var references = endpoints.MapGroup("/references").RequireAuthorization(AccessPolicies.References);
        references.MapGet("/timingpoints/{id:guid}", async (Guid id, TimingDbContext storage, CancellationToken cancellationToken) =>
        {
            var point = await storage.Set<TimingPoint>().Where(point => point.Id == id).Select(point => new EntityReference(point.Id, point.Installation.Facility)).SingleOrDefaultAsync(cancellationToken);
            return point is null ? Results.NotFound() : Results.Ok(point);
        }).Produces<EntityReference>();
        references.MapGet("/facilities/{id:guid}/dependencies", async (Guid id, TimingDbContext storage, CancellationToken cancellationToken) =>
        {
            var count = await storage.Set<Installation>().CountAsync(installation => installation.Facility == id, cancellationToken);
            return Results.Ok(new DependencySummary(count, $"This facility is assigned to {count} timing installation(s)."));
        }).Produces<DependencySummary>();
    }

    /// <summary>Creating an installation needs timing.manage on the platform (api/access-contract.md).</summary>
    private static async Task<IResult> CreateInstallation(SaveInstallationRequest request, ClaimsPrincipal user, IAccessSnapshotResolver access,
        TimingAdministrationService service, CancellationToken cancellationToken)
    {
        if (!(await access.GetAsync(user, cancellationToken)).Has(AccessPermissions.TimingManage, AccessScope.Platform))
            return Results.Forbid();
        var installation = await service.SaveInstallationAsync(null, request, cancellationToken);
        return Results.Created($"/api/timing/installations/{installation.Id}", installation.ToDto());
    }

    /// <summary>
    /// Deletes the installation, then its registry login, so no login outlives its installation. A registry that cannot
    /// be reached does not undo the delete: the login is logged for removal by hand.
    /// </summary>
    private static async Task<IResult> DeleteInstallation(Guid id, TimingAdministrationService service, AgentRegistryAccessService registry,
        ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        await service.DeleteInstallationAsync(id, cancellationToken);
        if (!registry.IsConfigured) return Results.NoContent();
        try
        {
            await registry.DeleteLoginAsync(id, cancellationToken);
        }
        catch (AgentRegistryUnavailableException exception)
        {
            loggers.CreateLogger("VeloTime.Module.Timing.AgentRegistry").LogWarning(exception,
                "Installation {InstallationId} was deleted but its registry login {TokenName} could not be; delete it by hand.",
                id, AgentRegistryAccessService.TokenName(id));
        }
        return Results.NoContent();
    }

    private static async Task<IResult> RegistryAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (AgentRegistryUnavailableException exception)
        {
            return Results.Problem(detail: exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>Needs timing.manage on the current and the new facility (unassigned is the platform).</summary>
    private static async Task<IResult> UpdateInstallation(Guid id, SaveInstallationRequest request, ClaimsPrincipal user,
        IAccessSnapshotResolver access, TimingDbContext storage, TimingAdministrationService service, CancellationToken cancellationToken)
    {
        if (!await TimingAccess.CanSaveInstallationAsync(user, access, storage, id, request.FacilityId, request.FacilityValidFromUtc, cancellationToken))
            return Results.Forbid();
        return Results.Ok((await service.SaveInstallationAsync(id, request, cancellationToken)).ToDto());
    }

    private static async Task<Ok<List<InstallationDTO>>> ListManagedInstallations(ClaimsPrincipal user, IAccessSnapshotResolver access,
        TimingDbContext storage, CancellationToken cancellationToken, [FromQuery] Guid? facilityId = null)
    {
        var facilities = TimingAccess.FacilitiesWithAny(await access.GetAsync(user, cancellationToken), TimingAccess.ViewPermissions);
        var installations = storage.Set<Installation>().AsNoTracking();
        if (facilities is not null) installations = installations.Where(i => facilities.Contains(i.Facility));
        if (facilityId is { } facility && facility != Guid.Empty) installations = installations.Where(i => i.Facility == facility);
        var result = await installations.Include(i => i.TimingPoints).OrderBy(i => i.AgentId).ToListAsync(cancellationToken);
        var ids = result.Select(i => i.Id).ToList();
        var now = DateTime.UtcNow;
        var codes = await storage.Set<AgentCredential>().AsNoTracking()
            .Where(c => ids.Contains(c.InstallationId) && c.Kind == AgentCredentialKind.Enrollment
                && c.RevokedAt == null && c.UsedAt == null && c.ExpiresAt > now)
            .GroupBy(c => c.InstallationId)
            .Select(g => new { InstallationId = g.Key, ExpiresAt = g.Max(c => c.ExpiresAt) })
            .ToDictionaryAsync(c => c.InstallationId, c => c.ExpiresAt, cancellationToken);
        var tokens = await storage.Set<AgentCredential>().AsNoTracking()
            .Where(c => ids.Contains(c.InstallationId) && c.Kind == AgentCredentialKind.Agent && c.RevokedAt == null && c.UsedAt != null)
            .GroupBy(c => c.InstallationId)
            .Select(g => new { InstallationId = g.Key, UsedAt = g.Max(c => c.UsedAt) })
            .ToDictionaryAsync(c => c.InstallationId, c => c.UsedAt, cancellationToken);
        return TypedResults.Ok(result.Select(i =>
        {
            var dto = i.ToDto();
            dto.EnrollmentCodeExpiresAtUtc = codes.GetValueOrDefault(i.Id);
            dto.AgentTokenFetchedAtUtc = tokens.GetValueOrDefault(i.Id);
            return dto;
        }).ToList());
    }

    private static async Task<IResult> SaveAgentConfiguration(Guid id, SaveAgentConfigurationRequest request, ClaimsPrincipal user,
        AgentConfigurationService configurations, CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await configurations.SaveAsync(id, request, UserId(user), cancellationToken));
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (AgentConfigurationValidationException exception)
        {
            return AgentEndpoints.Invalid(exception);
        }
        catch (AdministrationConflictException exception)
        {
            return Results.Problem(detail: exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (AgentSecretStorageUnavailableException exception)
        {
            return Results.Problem(detail: exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> FoundAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return Results.Ok(await read());
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
    }

    private static Guid? UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var subject)
        && subject != Guid.Empty ? subject : null;

    private static async Task<IResult> CreatePassingReplay(Guid id, CreatePassingReplayRequest request, ClaimsPrincipal user,
        PassingReplayRequestService replays, CancellationToken cancellationToken)
    {
        try
        {
            var userId = Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var subject)
                && subject != Guid.Empty ? subject : (Guid?)null;
            var replay = await replays.CreateAsync(id, request, userId, cancellationToken);
            return Results.Created($"/api/timing/admin/installations/{id}/passing-replays/{replay.Id}", replay.ToDto());
        }
        catch (PassingReplayValidationException exception)
        {
            // The detail is the reason code, so the UI can explain it in the user's language.
            return Results.Problem(title: "The replay cannot be requested.", detail: exception.Reason,
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }
}
