using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class StatisticsAdministrationEndpoints
{
    internal static void MapStatisticsAdministrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var statistics = endpoints.MapGroup("/admin/statistics").RequireAuthorization(AccessPolicies.Statistics);
        // Entry moderation is an entry gate of its own: Statistics checks entries.moderate on each entry's facility,
        // and Statistics.Admin (definitions) no longer opens it.
        var entries = endpoints.MapGroup("/admin/statistics").RequireAuthorization(AccessPolicies.EntriesModerate);
        entries.MapGet("/entries/{id:guid}/contributions", async (Guid id,
            IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetEntryContributionsAsync(id, cancellationToken)));
        // Course-point names are public; any administrator may resolve them (entry and definition pages alike).
        endpoints.MapGroup("/admin/statistics").RequireAuthorization(AccessPolicies.References).MapPost("/course-point-names/resolve", async (Guid[] coursePointIds,
            IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.GetCoursePointNamesAsync(coursePointIds, cancellationToken)));
        entries.MapGet("/entries", async (HttpContext http, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
                .ToDictionary(pair => pair.Key, _ => new[] { "Supply each parameter exactly once." });
            if (duplicates.Count != 0) return Results.ValidationProblem(duplicates);
            var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
            if (!StatisticsEntriesQuery.TryParse(values, out var request, out var errors)) return Results.ValidationProblem(errors);
            return Results.Ok(await service.ListEntriesAsync(request, cancellationToken));
        });
        entries.MapPut("/entries/{id:guid}/manual-invalidation", async (Guid id, StatisticsEntryManualInvalidationRequest request,
            IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.SetManualInvalidationAsync(id, request, cancellationToken)));
        entries.MapGet("/entries/reviews", async (HttpContext http, IStatisticsAdministrationService service, CancellationToken cancellationToken,
            Guid? facilityId = null, Guid? statisticsItemId = null, Guid? statisticsItemConfigId = null, Guid? transponderId = null,
            DateTimeOffset? from = null, DateTimeOffset? to = null, string? cursor = null,
            int pageSize = GetManualDecisionReviewsRequest.DefaultPageSize) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ListManualDecisionReviewsAsync(new(facilityId, statisticsItemId, statisticsItemConfigId,
                transponderId, from, to, cursor, pageSize), cancellationToken));
        });
        entries.MapPut("/entries/reviews/{id:guid}/resolution", async (Guid id, ResolveManualDecisionReviewRequest request,
            IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.ResolveManualDecisionReviewAsync(id, request, cancellationToken);
            return Results.NoContent();
        });
        statistics.MapGet("/recompute", async (HttpContext http, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetRecomputeOverviewAsync(cancellationToken));
        });
        statistics.MapGet("/storage", async (HttpContext http, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetDatabaseStorageAsync(cancellationToken));
        });
        statistics.MapPost("/recompute/jobs", async (CreateRecomputeJobRequest request, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.CreateRecomputeJobAsync(request, cancellationToken)));
        statistics.MapGet("/items", async (IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetItemsAsync(cancellationToken)));
        statistics.MapGet("/configurations", async (IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetConfigurationsAsync(cancellationToken)));
        statistics.MapGet("/configuration-views", async (IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetConfigurationViewsAsync(cancellationToken)));
        statistics.MapGet("/configurations/{id:guid}/versions", async (Guid id, HttpContext http, IStatisticsAdministrationService service,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetConfigurationVersionsAsync(id, cancellationToken));
        });
        statistics.MapPost("/items", async (SaveStatisticsItemRequest request, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.SaveItemAsync(null, request, cancellationToken);
            return Results.NoContent();
        });
        statistics.MapPut("/items/{id:guid}", async (Guid id, SaveStatisticsItemRequest request, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.SaveItemAsync(id, request, cancellationToken);
            return Results.NoContent();
        });
        statistics.MapDelete("/items/{id:guid}", async (Guid id, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.DeleteItemAsync(id, cancellationToken);
            return Results.NoContent();
        });
        statistics.MapPost("/configurations", async (SaveStatisticsConfigurationRequest request, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.SaveConfigurationAsync(null, request, cancellationToken);
            return Results.NoContent();
        });
        statistics.MapPut("/configurations/{id:guid}", async (Guid id, SaveStatisticsConfigurationRequest request, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.SaveConfigurationAsync(id, request, cancellationToken);
            return Results.NoContent();
        });
        statistics.MapDelete("/configurations/{id:guid}", async (Guid id, IStatisticsAdministrationService service, CancellationToken cancellationToken) =>
        {
            await service.DeleteConfigurationAsync(id, cancellationToken);
            return Results.NoContent();
        });
    }
}