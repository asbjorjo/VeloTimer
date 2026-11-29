namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class StatisticsEndpoints
{
    internal static void MapStatisticsEndpoints(this IEndpointRouteBuilder routeBuilder)
    {
        var statistics = routeBuilder.MapGroup("/api/statistics").WithTags(["Statistics"]);

        statistics.MapSampleEndpoints();
        statistics.MapBestStatisticsResultsEndpoints();
        statistics.MapActivityEndpoints();
        statistics.MapHallOfFameEndpoints();
        statistics.MapPublicStatisticsEndpoints();
        statistics.MapPublicFacilityStatisticsEndpoints();
        statistics.MapStatsProfileEndpoints();
        statistics.MapOwnerProfileEndpoints();
        statistics.MapRiderSessionEndpoints();
        statistics.MapStatisticsDefinitionEndpoints();
        statistics.MapAdminStatisticsEntryEndpoints();
        statistics.MapAdminRecomputeEndpoints();
        statistics.MapStatisticsReferenceEndpoints();
    }
}
