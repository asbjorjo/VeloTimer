using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Interface.Sports;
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

        facilities.MapGet("", ListFacilities).WithName("ListFacilities");
        facilities.MapGet("{id}", GetFacilityById).WithName("GetFacility");
        facilities.MapGet("{facilityId}/layouts", GetLayoutsForFacility).WithName("ListFacilityLayouts");
        // Effective-time consumers resolve each instant locally from this whole history, so it is never
        // output-cached; consumers cache it per facility and evict on change events.
        facilities.MapGet("{id:guid}/course-history", GetFacilityCourseHistory).WithName("GetFacilityCourseHistory");
        // Facilities.Admin opens these for facility.manage anywhere; creating and deleting need it on the platform,
        // updating on the facility itself.
        facilities.MapPost("", CreateFacility).WithName("CreateFacility").RequireAuthorization(AccessPolicies.Facilities);
        facilities.MapPut("{id:guid}", UpdateFacility).WithName("UpdateFacility").RequireAuthorization(AccessPolicies.Facilities);
        facilities.MapDelete("{id:guid}", DeleteFacility).WithName("DeleteFacility").RequireAuthorization(AccessPolicies.Facilities)
            .AddEndpointFilter<AdministrationDependencyFilter>();
    }

    private static async Task<Results<Ok<FacilityCourseHistoryDTO>, NotFound>> GetFacilityCourseHistory(
        Guid id, FacilityDbContext storage, CancellationToken cancellationToken) =>
        await new FacilityCourseHistoryReader(storage).ReadAsync(id, cancellationToken) is { } history
            ? TypedResults.Ok(history)
            : TypedResults.NotFound();

    private static async Task<Results<Ok<List<CourseLayoutDTO>>, NotFound>> GetLayoutsForFacility(
        Guid facilityId, [FromQuery] DateTimeOffset? at, FacilityDbContext storage,
        CancellationToken cancellationToken)
    {
        if (!await storage.Set<Facility>().AnyAsync(facility => facility.Id == facilityId, cancellationToken))
        {
            return TypedResults.NotFound();
        }
        var records = await CourseConfigurationService.LayoutsWithHistory(storage).AsNoTracking()
            .Where(layout => layout.FacilityId == facilityId).OrderBy(layout => layout.Id).ToListAsync(cancellationToken);
        var instant = at.HasValue ? TimingAssociationService.Normalize(at.Value) : DateTimeOffset.UtcNow;
        return TypedResults.Ok(await CourseLayoutProjection.ToDtosAsync(storage, records, instant, cancellationToken));
    }

    /// <summary>
    /// Every facility, or with <paramref name="feature"/> only those that have it in effect. Apps list
    /// <c>?feature=website</c>, the facilities the website shows; services that resolve facility names read them all.
    /// </summary>
    async static Task<Results<Ok<List<FacilityDTO>>, ProblemHttpResult>> ListFacilities([FromQuery] string? feature,
        FacilityDbContext storage, FacilitySubscriptionService subscriptions, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var query = storage.Set<Facility>().AsQueryable();
        if (feature is not null)
        {
            if (!FacilityFeatures.IsKnown(feature))
                return TypedResults.Problem(detail: "The feature must be website or displays.", statusCode: 400,
                    extensions: new Dictionary<string, object?> { ["code"] = "unknown_feature" });
            var visible = (await subscriptions.VisibilityAsync(cancellationToken)).VisibleFacilities(feature, clock.GetUtcNow());
            query = query.Where(facility => visible.Contains(facility.Id));
        }
        var rows = await query.OrderBy(f => f.Name).ThenBy(f => f.Id)
                        .Select(f => new {
                            Facility = new FacilityDTO {
                                Id = f.Id,
                                Name = f.Name,
                                TimeZone = f.TimeZone,
                                LiveTiming = f.LiveTiming,
                                OpeningDate = f.OpeningDate,
                                Elevation = f.Elevation,
                                Environment = f.Environment,
                                AtmosphericConditions = f.AtmosphericConditions,
                                IndoorTemperature = f.IndoorTemperature,
                                IndoorRelativeHumidity = f.IndoorRelativeHumidity,
                                Layouts = f.Layouts.Select(l => l.Id).ToList()
                            },
                            f.Location
                        }).ToListAsync(cancellationToken);
        var facilities = rows.Select(row =>
        {
            row.Facility.Latitude = row.Location?.Y;
            row.Facility.Longitude = row.Location?.X;
            return row.Facility;
        }).ToList();
        await WithCurrentSportAsync(storage, clock, facilities, cancellationToken);
        return TypedResults.Ok(facilities);
    }

    async static Task<Results<Ok<FacilityDTO>, NotFound>> GetFacilityById(Guid id, FacilityDbContext storage, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var facility = await storage.Set<Facility>()
            .Include(f => f.Layouts)
            .FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (facility == null)
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok(await ToDtoAsync(storage, clock, facility, cancellationToken));
    }

    private static async Task<Results<Created<FacilityDTO>, ProblemHttpResult>> CreateFacility(SaveFacilityRequest request, FacilityDbContext storage,
        HybridCache cache, ILogger<FacilityDbContext> logger, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        if (!await FacilityAccess.ManagesAsync(user, access, null, cancellationToken))
            return FacilityAccess.Forbidden("Creating a facility needs facility.manage on the platform.");
        if (Invalid(request) is { } problem) return problem;
        var facility = new Facility { Id = Guid.NewGuid(), Name = request.Name.Trim(), TimeZone = request.TimeZone.Trim(), LiveTiming = request.LiveTiming ?? true,
            OpeningDate = request.OpeningDate, Environment = request.Environment ?? FacilityEnvironment.Indoor,
            AtmosphericConditions = request.AtmosphericConditions ?? true, IndoorTemperature = request.IndoorTemperature,
            IndoorRelativeHumidity = request.IndoorRelativeHumidity };
        storage.Add(facility);
        // A new facility starts as track cycling for all time; admins date other sports with the sport endpoint.
        var sport = FacilitySportService.Initial(facility.Id);
        storage.Add(sport);
        await storage.SaveChangesAsync(cancellationToken);
        if (!facility.LiveTiming || facility.OpeningDate is not null) await FacilityVisibilityCache.EvictAsync(cache, logger);
        return TypedResults.Created($"/api/facilities/facility/{facility.Id}", ToDto(facility, sport.Sport));
    }

    private static async Task<Results<Ok<FacilityDTO>, NotFound, ProblemHttpResult>> UpdateFacility(Guid id, SaveFacilityRequest request,
        FacilityDbContext storage, HybridCache cache, IOutputCacheStore output, ICacheInvalidationOperations invalidation,
        ILogger<FacilityDbContext> logger, ClaimsPrincipal user, IAccessSnapshotResolver access, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!await FacilityAccess.ManagesAsync(user, access, id, cancellationToken))
            return FacilityAccess.Forbidden("Updating a facility needs facility.manage on it.");
        var facility = await storage.Set<Facility>().Include(facility => facility.Layouts).SingleOrDefaultAsync(facility => facility.Id == id, cancellationToken);
        if (facility is null) return TypedResults.NotFound();
        if (Invalid(request) is { } problem) return problem;
        facility.Name = request.Name.Trim();
        // The official start follows the opening date and the zone it is read in; the snapshot also carries the zone itself.
        var daysChanged = facility.OpeningDate != request.OpeningDate || facility.TimeZone != request.TimeZone.Trim();
        facility.TimeZone = request.TimeZone.Trim();
        facility.OpeningDate = request.OpeningDate;
        var liveTiming = request.LiveTiming ?? facility.LiveTiming;
        var liveTimingChanged = facility.LiveTiming != liveTiming;
        facility.LiveTiming = liveTiming;
        facility.Environment = request.Environment ?? facility.Environment;
        facility.AtmosphericConditions = request.AtmosphericConditions ?? facility.AtmosphericConditions;
        facility.IndoorTemperature = request.IndoorTemperature;
        facility.IndoorRelativeHumidity = request.IndoorRelativeHumidity;
        await storage.SaveChangesAsync(cancellationToken);
        await FacilitiesOutputCache.InvalidateRelationshipsWithOperationsAsync(cache, output, logger, invalidation);
        // Live streams read the switch, and public statistics the official start, from the visibility snapshot.
        if (liveTimingChanged || daysChanged) await FacilityVisibilityCache.EvictAsync(cache, logger);
        return TypedResults.Ok(await ToDtoAsync(storage, clock, facility, cancellationToken));
    }

    internal static FacilityDTO ToDto(Facility facility, SportType currentSport) => new()
    {
        Id = facility.Id,
        Name = facility.Name,
        TimeZone = facility.TimeZone,
        LiveTiming = facility.LiveTiming,
        OpeningDate = facility.OpeningDate,
        CurrentSport = currentSport,
        Layouts = facility.Layouts.Select(layout => layout.Id).ToList(),
        Latitude = facility.Location?.Y,
        Longitude = facility.Location?.X,
        Elevation = facility.Elevation,
        Environment = facility.Environment,
        AtmosphericConditions = facility.AtmosphericConditions,
        IndoorTemperature = facility.IndoorTemperature,
        IndoorRelativeHumidity = facility.IndoorRelativeHumidity
    };

    internal static async Task<FacilityDTO> ToDtoAsync(FacilityDbContext storage, TimeProvider clock, Facility facility,
        CancellationToken cancellationToken) =>
        ToDto(facility, await new FacilitySportService(storage).SportAtAsync(facility.Id, clock.GetUtcNow(), cancellationToken));

    private static async Task WithCurrentSportAsync(FacilityDbContext storage, TimeProvider clock, IReadOnlyCollection<FacilityDTO> facilities,
        CancellationToken cancellationToken)
    {
        var sports = await new FacilitySportService(storage).SportsAtAsync(facilities.Select(facility => facility.Id).ToList(),
            clock.GetUtcNow(), cancellationToken);
        foreach (var facility in facilities) facility.CurrentSport = sports[facility.Id];
    }

    private static ProblemHttpResult? Invalid(SaveFacilityRequest request) =>
        string.IsNullOrWhiteSpace(request.Name) ? TypedResults.Problem(detail: "Facility name is required.", statusCode: 400)
        : string.IsNullOrWhiteSpace(request.TimeZone) ? TypedResults.Problem(detail: "Facility time zone is required.", statusCode: 400)
        : !FacilityTimeZone.IsValid(request.TimeZone.Trim()) ? TypedResults.Problem(detail: "Facility time zone must be an IANA time zone id, for example Europe/Oslo.", statusCode: 400)
        : !FacilityOpening.IsValid(request.OpeningDate) ? TypedResults.Problem(detail: "Facility opening date must be between 2000-01-01 and 2100-12-31.", statusCode: 400)
        : request.Environment is { } environment && !Enum.IsDefined(environment) ? TypedResults.Problem(detail: "Facility environment must be Indoor or Outdoor.", statusCode: 400)
        : !FacilityAtmosphere.IsValidIndoorTemperature(request.IndoorTemperature) ? TypedResults.Problem(detail: "Indoor temperature must be between 253.15 and 323.15 kelvin.", statusCode: 400)
        : !FacilityAtmosphere.IsValidRelativeHumidity(request.IndoorRelativeHumidity) ? TypedResults.Problem(detail: "Indoor relative humidity must be between 0 and 1.", statusCode: 400)
        : null;

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteFacility(Guid id, FacilityDbContext storage, IAdministrationReferences references,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        if (!await FacilityAccess.ManagesAsync(user, access, null, cancellationToken))
            return FacilityAccess.Forbidden("Deleting a facility needs facility.manage on the platform.");
        var facility = await storage.Set<Facility>().FindAsync([id], cancellationToken);
        if (facility is null) return TypedResults.NotFound();
        var layouts = await storage.Set<CourseLayout>().CountAsync(layout => layout.FacilityId == id, cancellationToken);
        if (layouts > 0) return TypedResults.Problem(detail: $"This facility still has {layouts} course layout(s).", statusCode: 409);
        foreach (var module in new[] { "timing", "statistics", "displays", "notifications" })
        {
            var dependencies = await references.GetDependenciesAsync(module, "facilities", id, cancellationToken);
            if (dependencies.Count > 0) return TypedResults.Problem(detail: dependencies.Description, statusCode: 409);
        }
        // The facility's subscription, its history and its sport assignments go with it.
        storage.RemoveRange(await storage.Set<FacilitySportAssignment>().Where(row => row.FacilityId == id).ToListAsync(cancellationToken));
        storage.RemoveRange(await storage.Set<FacilitySubscription>().Where(row => row.FacilityId == id).ToListAsync(cancellationToken));
        storage.RemoveRange(await storage.Set<FacilitySubscriptionChange>().Where(row => row.FacilityId == id).ToListAsync(cancellationToken));
        storage.Remove(facility);
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
        }
        // A layout or association added after the checks above blocks the delete through ON DELETE RESTRICT:
        // PostgreSQL 18 reports it as 23001 restrict_violation, older versions as 23503 foreign_key_violation.
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException
                   { SqlState: Npgsql.PostgresErrorCodes.RestrictViolation or Npgsql.PostgresErrorCodes.ForeignKeyViolation })
        {
            return TypedResults.Problem(detail: "This facility gained course layouts or timing associations while deleting; reload and try again.",
                statusCode: 409);
        }
        return TypedResults.NoContent();
    }
}
