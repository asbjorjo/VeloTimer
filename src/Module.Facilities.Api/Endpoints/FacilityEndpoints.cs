using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Model;
using VeloTime.Module.Facilities.Storage;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Service;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Logging;
using System.Security.Claims;

namespace VeloTime.Module.Facilities.Api.Endpoints;

internal static class FacilityEndpoints
{
    internal static void MapFacilityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var facilities = endpoints.MapGroup("facility");

        facilities.MapGet("", ListFacilities);
        facilities.MapGet("{id}", GetFacilityById);
        facilities.MapGet("{id}/layouts", GetLayoutsForFacility);
        // Effective-time consumers resolve each instant locally from this whole history, so it is never
        // output-cached; consumers cache it per facility and evict on change events.
        facilities.MapGet("{id:guid}/course-history", GetFacilityCourseHistory).WithName("GetFacilityCourseHistory");
        // Facilities.Admin opens these for facility.manage anywhere; creating and deleting need it on the platform,
        // updating on the facility itself.
        facilities.MapPost("", CreateFacility).WithName("CreateFacility").RequireAuthorization(AdministrationAuthorization.FacilitiesPolicy);
        facilities.MapPut("{id:guid}", UpdateFacility).WithName("UpdateFacility").RequireAuthorization(AdministrationAuthorization.FacilitiesPolicy);
        facilities.MapDelete("{id:guid}", DeleteFacility).WithName("DeleteFacility").RequireAuthorization(AdministrationAuthorization.FacilitiesPolicy)
            .AddEndpointFilter<AdministrationDependencyFilter>();
    }

    private static async Task<Results<Ok<FacilityCourseHistoryDTO>, NotFound>> GetFacilityCourseHistory(
        Guid id, FacilityDbContext storage, CancellationToken cancellationToken) =>
        await new FacilityCourseHistoryReader(storage).ReadAsync(id, cancellationToken) is { } history
            ? TypedResults.Ok(history)
            : TypedResults.NotFound();

    private static async Task<Results<Ok<List<CourseLayoutDTO>>, NotFound>> GetLayoutsForFacility(
        Guid id, [FromQuery] DateTimeOffset? at, FacilityDbContext storage,
        CancellationToken cancellationToken)
    {
        if (!await storage.Set<Facility>().AnyAsync(facility => facility.Id == id, cancellationToken))
        {
            return TypedResults.NotFound();
        }
        var records = await CourseConfigurationService.LayoutsWithHistory(storage).AsNoTracking()
            .Where(layout => layout.FacilityId == id).OrderBy(layout => layout.Id).ToListAsync(cancellationToken);
        var instant = at.HasValue ? TimingAssociationService.Normalize(at.Value) : DateTimeOffset.UtcNow;
        return TypedResults.Ok(await CourseLayoutProjection.ToDtosAsync(storage, records, instant, cancellationToken));
    }

    async static Task<Ok<List<FacilityDTO>>> ListFacilities(FacilityDbContext storage)
    {
        return TypedResults.Ok(
            await storage.Set<Facility>()
                        .Select(f => new FacilityDTO {
                            Id = f.Id,
                            Name = f.Name,
                            Layouts = f.Layouts.Select(l => l.Id).ToList()
                        }).ToListAsync());
    }

    async static Task<Results<Ok<FacilityDTO>, NotFound>> GetFacilityById(Guid id, FacilityDbContext storage)
    {
        var facility = await storage.Set<Facility>()
            .Include(f => f.Layouts)
            .FirstOrDefaultAsync(f => f.Id == id);
        if (facility == null)
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok(new FacilityDTO
        {
            Id = facility.Id,
            Name = facility.Name,
            Layouts = facility.Layouts.Select(l => l.Id).ToList()
        });
    }

    private static async Task<Results<Created<FacilityDTO>, ProblemHttpResult>> CreateFacility(SaveFacilityRequest request, FacilityDbContext storage,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        if (!await FacilityAccess.ManagesAsync(user, access, null, cancellationToken))
            return FacilityAccess.Forbidden("Creating a facility needs facility.manage on the platform.");
        if (string.IsNullOrWhiteSpace(request.Name)) return TypedResults.Problem(detail: "Facility name is required.", statusCode: 400);
        var facility = new Facility { Id = Guid.NewGuid(), Name = request.Name.Trim() };
        storage.Add(facility);
        await storage.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/api/facilities/facility/{facility.Id}", new FacilityDTO { Id = facility.Id, Name = facility.Name, Layouts = [] });
    }

    private static async Task<Results<Ok<FacilityDTO>, NotFound, ProblemHttpResult>> UpdateFacility(Guid id, SaveFacilityRequest request,
        FacilityDbContext storage, HybridCache cache, IOutputCacheStore output, ICacheInvalidationOperations invalidation,
        ILogger<FacilityDbContext> logger, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        if (!await FacilityAccess.ManagesAsync(user, access, id, cancellationToken))
            return FacilityAccess.Forbidden("Updating a facility needs facility.manage on it.");
        var facility = await storage.Set<Facility>().Include(facility => facility.Layouts).SingleOrDefaultAsync(facility => facility.Id == id, cancellationToken);
        if (facility is null) return TypedResults.NotFound();
        if (string.IsNullOrWhiteSpace(request.Name)) return TypedResults.Problem(detail: "Facility name is required.", statusCode: 400);
        facility.Name = request.Name.Trim();
        await storage.SaveChangesAsync(cancellationToken);
        await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
        return TypedResults.Ok(new FacilityDTO { Id = facility.Id, Name = facility.Name, Layouts = facility.Layouts.Select(layout => layout.Id).ToList() });
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteFacility(Guid id, FacilityDbContext storage, IAdministrationReferences references,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        if (!await FacilityAccess.ManagesAsync(user, access, null, cancellationToken))
            return FacilityAccess.Forbidden("Deleting a facility needs facility.manage on the platform.");
        var facility = await storage.Set<Facility>().FindAsync([id], cancellationToken);
        if (facility is null) return TypedResults.NotFound();
        var layouts = await storage.Set<CourseLayout>().CountAsync(layout => layout.FacilityId == id, cancellationToken);
        if (layouts > 0) return TypedResults.Problem(detail: $"This facility still has {layouts} course layout(s).", statusCode: 409);
        foreach (var module in new[] { "timing", "statistics", "displays" })
        {
            var dependencies = await references.GetDependenciesAsync(module, "facilities", id, cancellationToken);
            if (dependencies.Count > 0) return TypedResults.Problem(detail: dependencies.Description, statusCode: 409);
        }
        storage.Remove(facility);
        await storage.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
