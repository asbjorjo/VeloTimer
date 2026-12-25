using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using System.Data;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Api;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Service;
using VeloTime.Module.Facilities.Storage;

namespace VeloTime.Module.Facilities.Api.Endpoints;

internal static class FacilityAdministrationEndpoints
{
    internal static void MapFacilityAdministrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Facilities.Admin and CoursePointTimingLink.Write are entry gates (held on any facility); the filters check
        // the facility in the route, or the coursepoint's facility, and answer 403 otherwise.
        var layouts = endpoints.MapGroup("/facility/{facilityId:guid}/layouts")
            .RequireAuthorization(AccessPolicies.Facilities).AddEndpointFilter<AdministrationDependencyFilter>()
            .AddEndpointFilter(FacilityAccess.RequireFacilityManage).ProducesProblem(StatusCodes.Status403Forbidden);
        layouts.MapPost("", CreateLayout).WithName("CreateCourseLayout");
        layouts.MapDelete("/{id:guid}", DeleteLayout).WithName("DeleteCourseLayout");
        layouts.MapGet("/{id:guid}/history", GetLayoutHistory).WithName("GetCourseLayoutHistory")
            .Produces<CourseLayoutHistoryDTO>().Produces(StatusCodes.Status404NotFound);
        layouts.MapPut("/{id:guid}/revision", SetLayoutRevision).WithName("SetCourseLayoutRevision")
            .Produces<SetCourseLayoutRevisionResponse>()
            .Produces<CourseLayoutRevisionConflictPreview>(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithDescription("Replaces the layout's geometry over [ValidFromUtc, ValidToUtc) with a new revision. Overlapping existing revisions need confirmation with the token from the 409 preview. Statistics recompute results from ValidFromUtc.");
        layouts.MapPut("/{id:guid}/assignment", SetLayoutAssignment).WithName("SetFacilityLayoutAssignment")
            .Produces<SetFacilityLayoutAssignmentResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithDescription("Sets whether the facility runs the layout over [ValidFromUtc, ValidToUtc). Statistics recompute results in the interval.");
        layouts.MapPut("/{id:guid}/outline", SetLayoutOutline).WithName("SetCourseLayoutOutline")
            .Produces<CourseLayoutDTO>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .WithDescription("Sets or clears the layout's map outline. The outline is not dated and never changes distances, so no revision, event or recompute follows. The first outline also sets the facility's map pin when it has none.");
        endpoints.MapPut("/facility/{facilityId:guid}/location", SetFacilityLocation).WithName("SetFacilityLocation")
            .RequireAuthorization(AccessPolicies.Facilities)
            .AddEndpointFilter(FacilityAccess.RequireFacilityManage).ProducesProblem(StatusCodes.Status403Forbidden)
            .Produces<FacilityDTO>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .WithDescription("Sets or clears the facility's map pin (WGS84 degrees).");
        var sports = endpoints.MapGroup("/facility/{facilityId:guid}/sports")
            .RequireAuthorization(AccessPolicies.Facilities)
            .AddEndpointFilter(FacilityAccess.RequireFacilityManage).ProducesProblem(StatusCodes.Status403Forbidden);
        sports.MapGet("", GetSports).WithName("GetFacilitySports")
            .Produces<IReadOnlyList<FacilitySportAssignmentDTO>>().Produces(StatusCodes.Status404NotFound)
            .WithDescription("The facility's sport assignments in start order. Time no assignment covers counts as TrackCycling.");
        sports.MapPut("", SetSport).WithName("SetFacilitySport")
            .Produces<SetFacilitySportResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithDescription("Sets the facility's sport over [ValidFromUtc, ValidToUtc), trimming or splitting the assignments around it. One sport per facility at any instant. Statistics recompute results in the interval.");
        endpoints.MapPut("/coursepoint/{id:guid}/timing-link", SetTimingLink)
            .RequireAuthorization(AccessPolicies.TimingLink).AddEndpointFilter<AdministrationDependencyFilter>()
            .AddEndpointFilter(FacilityAccess.RequireCoursePointTimingLink).ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("SetCoursePointTimingLink")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        endpoints.MapPut("/coursepoint/{id:guid}/timing-association", SetTimingAssociation)
            .RequireAuthorization(AccessPolicies.TimingLink).AddEndpointFilter<AdministrationDependencyFilter>()
            .AddEndpointFilter(FacilityAccess.RequireCoursePointTimingLink).ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("SetCoursePointTimingAssociation")
            .Produces<SetCoursePointTimingAssociationResponse>()
            .Produces<TimingAssociationConflictPreview>(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        endpoints.MapGet("/coursepoint/{id:guid}/timing-associations", GetTimingAssociations)
            .RequireAuthorization(AccessPolicies.TimingLink)
            .AddEndpointFilter(FacilityAccess.RequireCoursePointTimingLink).ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetCoursePointTimingAssociations")
            .Produces<IReadOnlyList<CoursePointTimingAssociationSnapshot>>()
            .Produces(StatusCodes.Status404NotFound)
            .WithDescription("Returns effective association history/schedule, not actor audit history. Backdated corrections publish a change event, and Statistics recompute results in the affected interval.");

        var references = endpoints.MapGroup("/references").RequireAuthorization(AccessPolicies.References);
        references.MapGet("/facilities/{id:guid}", async (Guid id, FacilityDbContext storage, CancellationToken cancellationToken) =>
            await storage.Set<Facility>().AnyAsync(facility => facility.Id == id, cancellationToken)
                ? Results.Ok(new EntityReference(id, id)) : Results.NotFound())
            .WithName("GetFacilityReference").Produces<EntityReference>().Produces(StatusCodes.Status404NotFound);
        references.MapGet("/coursepoints/{id:guid}", async (Guid id, FacilityDbContext storage, CancellationToken cancellationToken) =>
        {
            var facilityId = await FacilityAccess.CoursePointFacilityAsync(storage, id, cancellationToken);
            return facilityId.HasValue ? Results.Ok(new EntityReference(id, facilityId.Value)) : Results.NotFound();
        }).WithName("GetCoursePointReference").Produces<EntityReference>().Produces(StatusCodes.Status404NotFound);
        references.MapGet("/timingpoints/{id:guid}/dependencies", async (Guid id, FacilityDbContext storage, CancellationToken cancellationToken) =>
        {
            var count = await storage.Set<CoursePointTimingAssociation>().Where(association => association.TimingPointId == id)
                .Select(association => association.CoursePointId).Distinct().CountAsync(cancellationToken);
            return Results.Ok(new DependencySummary(count,
                $"This timing point has association history for {count} coursepoint(s); historical mappings are retained."));
        }).WithName("GetTimingPointDependencies").Produces<DependencySummary>();
    }

    private static async Task<Results<Created<CourseLayoutDTO>, NotFound, ProblemHttpResult>> CreateLayout(Guid facilityId, SaveCourseLayoutRequest request,
        FacilityDbContext storage, [FromServices] ICourseConfigEventPublisher publisher, HybridCache cache, IOutputCacheStore output,
        ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger,
        CancellationToken cancellationToken)
    {
        if (!await storage.Set<Facility>().AnyAsync(facility => facility.Id == facilityId, cancellationToken)) return TypedResults.NotFound();
        var configuration = new CourseConfigurationService(storage);
        if (await configuration.ValidateGeometryAsync(facilityId, request.Points, request.Segments, cancellationToken) is { } error)
            return Invalid(error);
        var now = DateTimeOffset.UtcNow;
        var layout = await configuration.CreateLayoutAsync(facilityId, request.Points, request.Segments, now, publisher.EnqueueAsync, cancellationToken);
        await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
        return TypedResults.Created($"/api/facilities/layouts/{layout.Id}", await LayoutAtAsync(storage, layout.Id, now, cancellationToken));
    }

    private static async Task<IResult> SetLayoutRevision(Guid facilityId, Guid id, SetCourseLayoutRevisionRequest request,
        FacilityDbContext storage, IAdministrationReferences references, IDataProtectionProvider protectionProvider,
        [FromServices] ICourseConfigEventPublisher publisher, HybridCache cache, IOutputCacheStore output,
        ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger, CancellationToken cancellationToken)
    {
        var configuration = new CourseConfigurationService(storage, protectionProvider);
        if (await configuration.ValidateGeometryAsync(facilityId, request.Points, request.Segments, cancellationToken) is { } error)
            return Invalid(error);
        try
        {
            var edit = await configuration.SetRevisionAsync(facilityId, id, request, DateTimeOffset.UtcNow, publisher.EnqueueAsync,
                cancellationToken, StatisticsDependencyCheck(references));
            if (edit.ConflictPreview is not null)
                return Results.Json(edit.ConflictPreview, statusCode: StatusCodes.Status409Conflict);
            await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
            return Results.Ok(new SetCourseLayoutRevisionResponse(edit.ChangeId, edit.RevisionId));
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (CourseConfigurationValidationException exception)
        {
            return Invalid(exception.Message);
        }
        catch (CourseConfigurationConflictException exception)
        {
            return Conflict(exception.Message);
        }
        catch (Exception exception) when (IsAssociationConstraintFailure(exception))
        {
            return Conflict("The layout's revisions changed concurrently; reload and try again.");
        }
    }

    private static async Task<Results<Ok<SetFacilityLayoutAssignmentResponse>, NotFound, ProblemHttpResult>> SetLayoutAssignment(
        Guid facilityId, Guid id, SetFacilityLayoutAssignmentRequest request, FacilityDbContext storage,
        [FromServices] ICourseConfigEventPublisher publisher, HybridCache cache, IOutputCacheStore output,
        ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger, CancellationToken cancellationToken)
    {
        var configuration = new CourseConfigurationService(storage);
        try
        {
            var edit = await configuration.SetAssignmentAsync(facilityId, id, request, DateTimeOffset.UtcNow, publisher.EnqueueAsync, cancellationToken);
            if (edit.ChangeId.HasValue)
                await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
            return TypedResults.Ok(new SetFacilityLayoutAssignmentResponse(edit.ChangeId, edit.Assignments));
        }
        catch (KeyNotFoundException)
        {
            return TypedResults.NotFound();
        }
        catch (CourseConfigurationValidationException exception)
        {
            return Invalid(exception.Message);
        }
        catch (Exception exception) when (IsAssociationConstraintFailure(exception))
        {
            return Conflict("The layout's assignments changed concurrently; reload and try again.");
        }
    }

    private static async Task<Results<Ok<IReadOnlyList<FacilitySportAssignmentDTO>>, NotFound>> GetSports(Guid facilityId,
        FacilityDbContext storage, CancellationToken cancellationToken)
    {
        if (!await storage.Set<Facility>().AnyAsync(facility => facility.Id == facilityId, cancellationToken)) return TypedResults.NotFound();
        return TypedResults.Ok(await new FacilitySportService(storage).HistoryAsync(facilityId, cancellationToken));
    }

    private static async Task<Results<Ok<SetFacilitySportResponse>, NotFound, ProblemHttpResult>> SetSport(Guid facilityId,
        SetFacilitySportRequest request, FacilityDbContext storage, [FromServices] ICourseConfigEventPublisher publisher,
        HybridCache cache, IOutputCacheStore output, ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger,
        CancellationToken cancellationToken)
    {
        try
        {
            var edit = await new FacilitySportService(storage).SetAsync(facilityId, request, DateTimeOffset.UtcNow, publisher.EnqueueAsync,
                cancellationToken);
            if (edit.ChangeId.HasValue)
                await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
            return TypedResults.Ok(new SetFacilitySportResponse(edit.ChangeId, edit.Assignments));
        }
        catch (KeyNotFoundException)
        {
            return TypedResults.NotFound();
        }
        catch (CourseConfigurationValidationException exception)
        {
            return Invalid(exception.Message);
        }
        catch (Exception exception) when (IsAssociationConstraintFailure(exception))
        {
            return Conflict("The facility's sport changed concurrently; reload and try again.");
        }
    }

    private static async Task<Results<Ok<CourseLayoutDTO>, NotFound, ProblemHttpResult>> SetLayoutOutline(Guid facilityId, Guid id,
        SetCourseLayoutOutlineRequest request, FacilityDbContext storage, HybridCache cache, IOutputCacheStore output,
        ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var layout = await CourseConfigurationService.LayoutsWithHistory(storage)
            .SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.FacilityId == facilityId, cancellationToken);
        if (layout is null) return TypedResults.NotFound();
        var now = clock.GetUtcNow();
        if (request.Outline is null)
        {
            layout.Outline = null;
            layout.OutlineSource = null;
        }
        else
        {
            if (LayoutGeometry.Validate(request.Outline) is { } error) return Invalid(error);
            if (request.Source is { } source && !CourseLayoutOutlineSourceDTO.IsKnownKind(source.Kind))
                return Invalid("The outline source kind must be Oval, Drawn or Imported.");
            if (request.Source is { Kind: CourseLayoutOutlineSourceDTO.OvalKind, Oval: null })
                return Invalid("An oval outline source needs its oval parameters.");
            if (request.Source is { Kind: CourseLayoutOutlineSourceDTO.OvalKind, Oval: { } oval } && !IsValidOval(oval))
                return Invalid("The oval needs a centre within -90 to 90 latitude and -180 to 180 longitude, a positive bend radius "
                    + "and finite heading and lap line offset.");
            // Check the drawn length against the geometry in effect now, or the latest one when none is.
            var history = FacilityCourseHistoryReader.ToHistory(layout).Revisions;
            var revision = history.FirstOrDefault(candidate =>
                    (candidate.ValidFromUtc is null || candidate.ValidFromUtc <= now) && (candidate.ValidToUtc is null || now < candidate.ValidToUtc))
                ?? history.LastOrDefault();
            if (revision is { Segments.Count: > 0 } &&
                LayoutGeometry.ValidateLength(request.Outline, LayoutGeometry.IsClosed(revision.Segments),
                    LayoutGeometry.LapLength(revision.Segments)) is { } lengthError)
                return Invalid(lengthError);
            layout.Outline = LayoutOutlineMapping.ToLineString(request.Outline);
            layout.OutlineSource = LayoutOutlineMapping.FromDto(request.Source);
        }
        await using (var transaction = await storage.Database.BeginTransactionAsync(cancellationToken))
        {
            await storage.SaveChangesAsync(cancellationToken);
            if (request.Outline is not null)
            {
                // Fill an empty pin in the same statement that checks it, so a concurrent explicit pin (or another
                // layout's first outline) is never overwritten.
                var (longitude, latitude) = LayoutGeometry.Centre(request.Outline);
                var pin = LayoutOutlineMapping.ToPoint(longitude, latitude);
                await storage.Set<Facility>()
                    .Where(candidate => candidate.Id == facilityId && candidate.Location == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(candidate => candidate.Location, pin), cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
        return TypedResults.Ok(await LayoutAtAsync(storage, layout.Id, now, cancellationToken));
    }

    private static bool IsValidOval(CourseLayoutOvalDTO oval) =>
        double.IsFinite(oval.CentreLatitude) && oval.CentreLatitude is >= -90 and <= 90
        && double.IsFinite(oval.CentreLongitude) && oval.CentreLongitude is >= -180 and <= 180
        && double.IsFinite(oval.BendRadiusMetres) && oval.BendRadiusMetres > 0
        && double.IsFinite(oval.HeadingDegrees) && double.IsFinite(oval.LapLineOffsetMetres);

    private static async Task<Results<Ok<FacilityDTO>, NotFound, ProblemHttpResult>> SetFacilityLocation(Guid facilityId,
        SetFacilityLocationRequest request, FacilityDbContext storage, HybridCache cache, IOutputCacheStore output,
        ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var facility = await storage.Set<Facility>().Include(candidate => candidate.Layouts)
            .SingleOrDefaultAsync(candidate => candidate.Id == facilityId, cancellationToken);
        if (facility is null) return TypedResults.NotFound();
        if (!FacilityAtmosphere.IsValidElevation(request.Elevation))
            return Invalid($"Elevation must be between {FacilityAtmosphere.MinimumElevation} and {FacilityAtmosphere.MaximumElevation} metres.");
        if (request is { Latitude: null, Longitude: null }) facility.Location = null;
        else if (request is { Latitude: { } latitude, Longitude: { } longitude }
            && double.IsFinite(latitude) && latitude is >= -90 and <= 90
            && double.IsFinite(longitude) && longitude is >= -180 and <= 180)
            facility.Location = LayoutOutlineMapping.ToPoint(longitude, latitude);
        else return Invalid("Give both latitude (-90 to 90) and longitude (-180 to 180), or neither to clear the location.");
        // Elevation belongs to the pin: clearing the pin clears it.
        facility.Elevation = facility.Location is null ? null : request.Elevation;
        await storage.SaveChangesAsync(cancellationToken);
        await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
        return TypedResults.Ok(await FacilityEndpoints.ToDtoAsync(storage, clock, facility, cancellationToken));
    }

    private static async Task<Results<Ok<CourseLayoutHistoryDTO>, NotFound>> GetLayoutHistory(Guid facilityId, Guid id,
        FacilityDbContext storage, CancellationToken cancellationToken)
    {
        var layout = await CourseConfigurationService.LayoutsWithHistory(storage).AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.FacilityId == facilityId, cancellationToken);
        return layout is null ? TypedResults.NotFound() : TypedResults.Ok(FacilityCourseHistoryReader.ToHistory(layout));
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteLayout(Guid facilityId, Guid id, FacilityDbContext storage,
        IAdministrationReferences references, [FromServices] ICourseConfigEventPublisher publisher, HybridCache cache, IOutputCacheStore output,
        ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger, CancellationToken cancellationToken)
    {
        try
        {
            if (!await new CourseConfigurationService(storage).DeleteLayoutAsync(facilityId, id, DateTimeOffset.UtcNow, publisher.EnqueueAsync,
                    cancellationToken, StatisticsDependencyCheck(references)))
                return TypedResults.NotFound();
        }
        catch (CourseConfigurationConflictException exception)
        {
            return Conflict(exception.Message);
        }
        await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
        return TypedResults.NoContent();
    }

    /// <summary>A course point a statistics definition refers to must not be deleted with the last layout using it.</summary>
    private static PointDeletionCheck StatisticsDependencyCheck(IAdministrationReferences references) => async (pointId, cancellationToken) =>
    {
        var dependencies = await references.GetDependenciesAsync("statistics", "coursepoints", pointId, cancellationToken);
        return dependencies.Count > 0 ? dependencies.Description : null;
    };

    private static async Task<Results<Ok<CoursePointDTO>, NotFound, ProblemHttpResult>> SetTimingLink(Guid id, SetCoursePointTimingLinkRequest request,
        FacilityDbContext storage, IAdministrationReferences references,
        IDataProtectionProvider protectionProvider, [FromServices] ICourseConfigEventPublisher publisher,
        HybridCache cache, IOutputCacheStore output,
        ICacheInvalidationOperations invalidation, ILogger<FacilityDbContext> logger, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var associations = new TimingAssociationService(storage, protectionProvider);
        try
        {
            var edit = await associations.SetIntervalAsync(id,
                new SetCoursePointTimingAssociationRequest
                {
                    TimingPointId = request.TimingPointId,
                    ValidFromUtc = TimingAssociationService.StartOfMinute(now),
                    ValidToUtc = null
                }, now, references, publisher.EnqueueAsync, cancellationToken);
            if (edit.ConflictPreview is not null)
                return Conflict("The timing point is already linked to another coursepoint during the requested interval.");
            if (edit.ChangeId.HasValue)
                await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
            var point = await storage.Set<CoursePoint>().AsNoTracking()
                .SingleAsync(candidate => candidate.Id == id, cancellationToken);
            var timingPointId = await associations.ResolveTimingPointIdAsync(id, now, cancellationToken);
            return TypedResults.Ok(new CoursePointDTO
            {
                Id = point.Id,
                Name = point.Name ?? string.Empty,
                TimingPointId = timingPointId
            });
        }
        catch (KeyNotFoundException)
        {
            return TypedResults.NotFound();
        }
        catch (TimingAssociationValidationException exception)
        {
            return Invalid(exception.Message);
        }
        catch (Exception exception) when (IsAssociationConstraintFailure(exception))
        {
            return Conflict("The requested association conflicts with a mapping that changed concurrently.");
        }
    }

    private static async Task<IResult> SetTimingAssociation(Guid id,
        SetCoursePointTimingAssociationRequest request, FacilityDbContext storage,
        IAdministrationReferences references, IDataProtectionProvider protectionProvider,
        [FromServices] ICourseConfigEventPublisher publisher,
        HybridCache cache, IOutputCacheStore output, ICacheInvalidationOperations invalidation,
        ILogger<FacilityDbContext> logger, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var associations = new TimingAssociationService(storage, protectionProvider);
        try
        {
            var edit = await associations.SetIntervalAsync(id, request, now, references, publisher.EnqueueAsync, cancellationToken);
            if (edit.ConflictPreview is not null)
                return Results.Json(edit.ConflictPreview, statusCode: StatusCodes.Status409Conflict);
            if (edit.ChangeId.HasValue)
                await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
            return Results.Ok(new SetCoursePointTimingAssociationResponse(edit.ChangeId, edit.Changes));
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (TimingAssociationValidationException exception)
        {
            return Invalid(exception.Message);
        }
        catch (Exception exception) when (IsAssociationConstraintFailure(exception))
        {
            // SetIntervalAsync has disposed (and rolled back) its transaction before recovery.
            // Never retry a write: the existing 409 contract requires a fresh state-bound preview.
            try
            {
                var edit = await associations.GetConcurrencyPreviewAsync(id, request, references, cancellationToken);
                return Results.Json(edit.ConflictPreview, statusCode: StatusCodes.Status409Conflict);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (TimingAssociationValidationException validation)
            {
                return Invalid(validation.Message);
            }
        }
    }

    private static async Task<IResult> GetTimingAssociations(Guid id, FacilityDbContext storage,
        CancellationToken cancellationToken)
    {
        var isolation = storage.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable;
        await using var transaction = await storage.Database.BeginTransactionAsync(isolation, cancellationToken);
        if (!await storage.Set<CoursePoint>().AnyAsync(point => point.Id == id, cancellationToken))
            return Results.NotFound();
        var associations = new TimingAssociationService(storage);
        var history = await associations.GetHistoryAsync(id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(history);
    }

    private static async Task<CourseLayoutDTO> LayoutAtAsync(FacilityDbContext storage, Guid layoutId, DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var layout = await CourseConfigurationService.LayoutsWithHistory(storage).AsNoTracking()
            .SingleAsync(candidate => candidate.Id == layoutId, cancellationToken);
        return (await CourseLayoutProjection.ToDtosAsync(storage, [layout], at, cancellationToken)).Single();
    }

    private static ProblemHttpResult Invalid(string message) => TypedResults.Problem(detail: message, statusCode: 400);
    private static ProblemHttpResult Conflict(string message) => TypedResults.Problem(detail: message, statusCode: 409);

    private static bool IsAssociationConstraintFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is Npgsql.PostgresException postgres &&
                postgres.SqlState is Npgsql.PostgresErrorCodes.ExclusionViolation or
                    Npgsql.PostgresErrorCodes.CheckViolation or Npgsql.PostgresErrorCodes.ForeignKeyViolation or
                    Npgsql.PostgresErrorCodes.RestrictViolation or
                    Npgsql.PostgresErrorCodes.DeadlockDetected or Npgsql.PostgresErrorCodes.SerializationFailure)
                return true;
        }
        return false;
    }
}