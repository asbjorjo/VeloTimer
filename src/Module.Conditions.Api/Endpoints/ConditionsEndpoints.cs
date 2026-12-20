using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Service;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Conditions.Api.Endpoints;

/// <summary>
/// Public reads of current conditions (api/conditions-contract.md). Only facilities with Website in effect are shown:
/// one that is not answers 402, as Statistics does; batch reads leave it out.
/// </summary>
public static class ConditionsEndpoints
{
    public static IEndpointRouteBuilder MapConditionsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("").WithTags("Conditions").AllowAnonymous();
        group.MapGet(ConditionsRoutes.FacilityCurrent, Current).WithName("GetFacilityConditions")
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        group.MapGet(ConditionsRoutes.FacilitiesCurrent, CurrentMany).WithName("ListFacilityConditions")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        // Internal: the Statistics processor copies these hours for analysis. Not routed outside the cluster, and
        // Statistics applies its own facility visibility when it shows them.
        group.MapGet(ConditionsRoutes.Hours, Hours).WithName("ListConditionsHours")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return app;
    }

    private static async Task<Results<Ok<FacilityConditionsDTO>, NotFound, ProblemHttpResult>> Current(Guid facilityId,
        FacilityConditionsReader reader, IFacilityVisibility visibility, TimeProvider clock, ILoggerFactory logs,
        CancellationToken cancellationToken)
    {
        if (!(await VisibleAsync(visibility, clock, logs, cancellationToken)).Contains(facilityId))
            return TypedResults.Problem(statusCode: StatusCodes.Status402PaymentRequired, title: "Facility subscription inactive",
                detail: "This facility's data is not published: its Website subscription is not active.",
                extensions: new Dictionary<string, object?> { ["code"] = "facility.subscription_inactive" });
        var conditions = await reader.CurrentAsync([facilityId], cancellationToken);
        return conditions.Count == 1 ? TypedResults.Ok(conditions[0]) : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<List<FacilityConditionsDTO>>, ProblemHttpResult>> CurrentMany(
        [FromQuery(Name = "ids")] Guid[]? ids, FacilityConditionsReader reader, IFacilityVisibility visibility, TimeProvider clock,
        ILoggerFactory logs, CancellationToken cancellationToken)
    {
        var requested = (ids ?? []).Distinct().ToList();
        if (requested.Count > ConditionsRoutes.MaximumBatch)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Ask for at most {ConditionsRoutes.MaximumBatch} facilities.");
        var visible = await VisibleAsync(visibility, clock, logs, cancellationToken);
        var allowed = requested.Where(visible.Contains).ToList();
        if (allowed.Count == 0) return TypedResults.Ok(new List<FacilityConditionsDTO>());
        return TypedResults.Ok((await reader.CurrentAsync(allowed, cancellationToken))
            .OrderBy(conditions => allowed.IndexOf(conditions.FacilityId)).ToList());
    }

    private static async Task<Results<Ok<List<FacilityConditionsHourDTO>>, ProblemHttpResult>> Hours(DateTimeOffset from,
        DateTimeOffset to, FacilityConditionsReader reader, CancellationToken cancellationToken)
    {
        if (from >= to || to - from > ConditionsRoutes.MaximumHoursRange)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Use from before to, at most {ConditionsRoutes.MaximumHoursRange.TotalDays:0} days apart.");
        return TypedResults.Ok((await reader.HoursAsync(from, to, cancellationToken)).ToList());
    }

    /// <summary>Facilities with Website in effect; none when the snapshot cannot be read (fails closed).</summary>
    private static async Task<HashSet<Guid>> VisibleAsync(IFacilityVisibility visibility, TimeProvider clock, ILoggerFactory logs,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await visibility.VisibleFacilitiesAsync(FacilityFeatures.Website, clock, cancellationToken)).ToHashSet();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logs.CreateLogger("VeloTime.Module.Conditions.Visibility")
                .LogWarning(exception, "Facility visibility could not be read; hiding every facility until it can.");
            return [];
        }
    }
}
