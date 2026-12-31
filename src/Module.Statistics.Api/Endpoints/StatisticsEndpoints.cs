using VeloTime.Module.Statistics.Api.Live;

namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class StatisticsEndpoints
{
    internal static void MapStatisticsEndpoints(this IEndpointRouteBuilder routeBuilder)
    {
        var statistics = routeBuilder.MapGroup("/api/statistics").WithTags(["Statistics"]);

        statistics.MapBestStatisticsResultsEndpoints();
        statistics.MapActivityEndpoints();
        statistics.MapHallOfFameEndpoints();
        statistics.MapPublicStatisticsEndpoints();
        statistics.MapPublicFacilityStatisticsEndpoints();
        statistics.MapPublicFacilityPatternsEndpoints();
        statistics.MapStatsProfileEndpoints();
        statistics.MapOwnerProfileEndpoints();
        statistics.MapRiderSessionEndpoints();
        statistics.MapDeviceRecordingEndpoints();
        statistics.MapSteadyEffortEndpoints();
        statistics.MapRankingProfileEndpoints();
        statistics.MapRiderPersonalBestEndpoints();
        statistics.MapRiderPowerBestEndpoints();
        statistics.MapRiderConditionsEndpoints();
        statistics.MapRacePaceEndpoints();
        statistics.MapTeamEffortEndpoints();
        statistics.MapRiderActivityEndpoints();
        statistics.MapChallengeScoreEndpoints();
        statistics.MapRiderLiveEndpoints();
        statistics.MapFacilityLiveEndpoints();
        statistics.MapTeamLiveEndpoints();
        statistics.MapStatisticsDefinitionEndpoints();
        statistics.MapAdminStatisticsEntryEndpoints();
        statistics.MapAdminRecomputeEndpoints();
        statistics.MapDernyTransponderEndpoints();
        statistics.MapLeaderboardExclusionEndpoints();
        statistics.MapFacilityActivityEndpoints();
        statistics.MapFacilityAttentionEndpoints();
        statistics.MapAdminStorageEndpoints();
        statistics.MapStatisticsReferenceEndpoints();
    }
}
