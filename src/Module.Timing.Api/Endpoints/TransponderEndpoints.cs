using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Mapping;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Common;
using Microsoft.Extensions.Logging;

namespace VeloTime.Module.Timing.Api.Endpoints;

internal static class TransponderEndpoints
{
    internal static void MapTransponderEdnpoints(this IEndpointRouteBuilder builder)
    {
        var installations = builder.MapGroup("/transponders").RequireAuthorization(AccessPolicies.Timing)
            .AddEndpointFilter<AdministrationDependencyFilter>();

        installations.MapGet("", ListTransponders).WithName("ListTransponders");
        installations.MapPost("/query", QueryTransponders).WithName("QueryTransponders");
        installations.MapGet("{id}", GetTransponderById).WithName("GetTransponder");
        installations.MapPost("", RegisterTransponder).WithName("RegisterTransponder");
        installations.MapPost("{id}/owners", AddTransponderOwner).WithName("AddTransponderOwner");
        installations.MapPut("{id:guid}", UpdateTransponder).WithName("UpdateTransponder");
        installations.MapDelete("{id:guid}", DeleteTransponder).WithName("DeleteTransponder");

        // Name lookups for any administrator's pickers; they expose only labels, codes and owner IDs.
        var lookups = builder.MapGroup("/transponders").RequireAuthorization(AccessPolicies.References)
            .AddEndpointFilter<AdministrationDependencyFilter>();
        lookups.MapGet("/lookup", LookupTransponders).WithName("LookupTransponders");
        lookups.MapPost("/resolve", ResolveTransponders).WithName("ResolveTransponders");
    }

    private static async Task<Results<Ok<Guid>, UnprocessableEntity<List<string>>>> RegisterTransponder(
        InstallationService installationService,
        [FromQuery] string? SystemId,
        [FromQuery] string? SystemLabel,
        [FromQuery] string Type,
        CancellationToken cancellationToken)
    {
        List<string> errors = new List<string>();

        if (string.IsNullOrWhiteSpace(Type))
        {
            errors.Add("Type is required.");
        }
        if (string.IsNullOrWhiteSpace(SystemId) && string.IsNullOrWhiteSpace(SystemLabel))
        {
            errors.Add("Either SystemId or SystemLabel is required.");
        }
        if (!string.IsNullOrWhiteSpace(SystemId) && !string.IsNullOrWhiteSpace(SystemLabel))
        {
            errors.Add("Only one of SystemId or SystemLabel should be provided.");
        }
        if (errors.Count > 0)
        {
            return TypedResults.UnprocessableEntity(errors);
        }

        if (!TransponderFactory.TryParseType(Type, out var type))
        {
            errors.Add($"Unsupported transponder type: {Type}");
            return TypedResults.UnprocessableEntity(errors);
        }
        var systemId = SystemId;
        if (!string.IsNullOrWhiteSpace(SystemLabel) && !TransponderFactory.TryParseCode(type, SystemLabel, out systemId))
            return TypedResults.UnprocessableEntity(new List<string> { "Invalid transponder code or system ID." });
        if (!TransponderFactory.TryCreate(type, systemId, out var transponder, out _))
            return TypedResults.UnprocessableEntity(new List<string> { "Invalid transponder code or system ID." });

        var result = await installationService.RegisterTransponder(transponder!, cancellationToken);
        return TypedResults.Ok(result.Id);
    }

    static Task<Results<Ok<TransponderPage>, ProblemHttpResult>> ListTransponders(TimingDbContext storage, CancellationToken cancellationToken,
        int page = 0, int pageSize = 10, string search = "", bool includeHistory = true) =>
        QueryTransponders(new(page, pageSize, search, includeHistory), storage, cancellationToken);

    static async Task<Results<Ok<TransponderPage>, ProblemHttpResult>> QueryTransponders(
        TransponderPageRequest request, TimingDbContext storage, CancellationToken cancellationToken)
    {
        try { return TypedResults.Ok(await TransponderQuery.ListAsync(storage, request, null, cancellationToken)); }
        catch (ArgumentException exception) { return TypedResults.Problem(detail: exception.Message, statusCode: 400); }
    }

    static async Task<Results<Ok<TransponderLookupPage>, ProblemHttpResult>> LookupTransponders(
        TimingDbContext storage, CancellationToken cancellationToken, int page = 0, int pageSize = 10, string search = "", bool includeOwners = false,
        [FromQuery] Guid[]? ownerId = null)
    {
        try { return TypedResults.Ok(await TransponderQuery.LookupAsync(storage, page, pageSize, search, includeOwners, null, cancellationToken, ownerId)); }
        catch (ArgumentException exception) { return TypedResults.Problem(detail: exception.Message, statusCode: 400); }
    }

    static async Task<Results<Ok<IReadOnlyList<TransponderLookupItem>>, ProblemHttpResult>> ResolveTransponders(
        IReadOnlyList<Guid> ids, TimingDbContext storage, CancellationToken cancellationToken)
    {
        try { return TypedResults.Ok(await TransponderQuery.ResolveAsync(storage, ids, cancellationToken)); }
        catch (ArgumentException exception) { return TypedResults.Problem(detail: exception.Message, statusCode: 400); }
    }

    static async Task<Results<Ok<TransponderDTO>, NotFound>> GetTransponderById(Guid id, TimingDbContext storage)
    {
        var transponder = await storage.Set<Transponder>().AsNoTracking()
            .Include(transponder => transponder.Owners)
            .FirstOrDefaultAsync(transponder => transponder.Id == id);
        if (transponder == null)
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok(TransponderOwnershipService.ToDto(transponder));
    }

    static async Task<Results<Ok, Conflict, NotFound, BadRequest, ProblemHttpResult>> AddTransponderOwner(TransponderOwnershipService service, Guid id, TransponderOwnership ownership)
    {
        try
        {
            await service.SaveAsync(null, new(id, ownership.OwnerId,
                new DateTimeOffset(ownership.OwnedFrom.ToUniversalTime()), ownership.OwnedTo.HasValue ? new DateTimeOffset(ownership.OwnedTo.Value.ToUniversalTime()) : null), CancellationToken.None);
            return TypedResults.Ok();
        }
        catch (OwnershipChangeEnqueueException exception) { return TypedResults.Problem(detail: exception.Message, statusCode: 500); }
        catch (KeyNotFoundException) { return TypedResults.NotFound(); }
        catch (ArgumentException) { return TypedResults.BadRequest(); }
        catch (InvalidOperationException)
        {
            return TypedResults.Conflict();
        }
    }

    private static async Task<Results<Ok<TransponderDTO>, NotFound>> UpdateTransponder(Guid id, SaveTransponderRequest request,
        TimingDbContext storage, Microsoft.Extensions.Caching.Hybrid.HybridCache cache, ICacheInvalidationOperations invalidation,
        ILogger<TimingDbContext> logger, CancellationToken cancellationToken)
    {
        var transponder = await storage.Set<Transponder>().Include(transponder => transponder.Owners).SingleOrDefaultAsync(transponder => transponder.Id == id, cancellationToken);
        if (transponder is null) return TypedResults.NotFound();
        var oldIdentity = new TimingTransponderCacheIdentity(transponder.Type, transponder.SystemId);
        transponder.Label = request.Label?.Trim() ?? "";
        await storage.SaveChangesAsync(cancellationToken);
        var newIdentity = new TimingTransponderCacheIdentity(transponder.Type, transponder.SystemId);
        await TimingCacheInvalidation.InvalidateAsync(cache, logger,
            [oldIdentity.Key, newIdentity.Key], [oldIdentity.Tag, newIdentity.Tag], invalidation);
        return TypedResults.Ok(TransponderOwnershipService.ToDto(transponder));
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteTransponder(Guid id,
        TimingDbContext storage, IAdministrationReferences references, Microsoft.Extensions.Caching.Hybrid.HybridCache cache,
        ICacheInvalidationOperations invalidation, ILogger<TimingDbContext> logger, CancellationToken cancellationToken)
    {
        var transponder = await storage.Set<Transponder>().FindAsync([id], cancellationToken);
        if (transponder is null) return TypedResults.NotFound();
        var identity = new TimingTransponderCacheIdentity(transponder.Type, transponder.SystemId);
        var owners = await storage.Set<TransponderOwner>().CountAsync(owner => owner.TransponderId == id, cancellationToken);
        var passings = await storage.Set<Passing>().CountAsync(passing => passing.TransponderId == id, cancellationToken);
        if (owners > 0 || passings > 0) return TypedResults.Problem(detail: $"This transponder has {owners} ownership period(s) and {passings} recorded passing(s).", statusCode: 409);
        var dependencies = await references.GetDependenciesAsync("statistics", "transponders", id, cancellationToken);
        if (dependencies.Count > 0) return TypedResults.Problem(detail: dependencies.Description, statusCode: 409);
        storage.Remove(transponder);
        await storage.SaveChangesAsync(cancellationToken);
        await TimingCacheInvalidation.InvalidateAsync(cache, logger, [identity.Key], [identity.Tag], invalidation);
        return TypedResults.NoContent();
    }
}
