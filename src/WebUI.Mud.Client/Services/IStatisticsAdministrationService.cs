using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public interface IStatisticsAdministrationService
{
    Task<StatisticsEntryContributionsDTO> GetEntryContributionsAsync(Guid entryId, CancellationToken cancellationToken = default);
    /// <summary>Resolve at most 1000 sample course-point IDs through the shared Facilities cache; failures throw.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetCoursePointNamesAsync(IReadOnlyList<Guid> coursePointIds, CancellationToken cancellationToken = default);
    Task<AdminStatisticsEntriesPageDTO> ListEntriesAsync(GetAdminStatisticsEntriesRequest request, CancellationToken cancellationToken = default);
    Task<AdminStatisticsEntryDTO> SetManualInvalidationAsync(Guid id, StatisticsEntryManualInvalidationRequest request, CancellationToken cancellationToken = default);
    /// <summary>Open manual decision reviews, newest first; never cached.</summary>
    Task<ManualDecisionReviewsPageDTO> ListManualDecisionReviewsAsync(GetManualDecisionReviewsRequest request, CancellationToken cancellationToken = default);
    Task ResolveManualDecisionReviewAsync(Guid id, ResolveManualDecisionReviewRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StatisticsItemDTO>> GetItemsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StatisticsConfigurationDTO>> GetConfigurationsAsync(CancellationToken cancellationToken = default);
    /// <summary>Configurations with their facility, layout and course-point names resolved from cached Facilities data.</summary>
    Task<IReadOnlyList<StatisticsConfigurationView>> GetConfigurationViewsAsync(CancellationToken cancellationToken = default);
    /// <summary>A configuration's dated versions, oldest first; never cached.</summary>
    Task<IReadOnlyList<StatisticsConfigurationVersionDTO>> GetConfigurationVersionsAsync(Guid id, CancellationToken cancellationToken = default);
    Task SaveItemAsync(Guid? id, SaveStatisticsItemRequest request, CancellationToken cancellationToken = default);
    Task DeleteItemAsync(Guid id, CancellationToken cancellationToken = default);
    Task SaveConfigurationAsync(Guid? id, SaveStatisticsConfigurationRequest request, CancellationToken cancellationToken = default);
    Task DeleteConfigurationAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>The recompute backlog and latest recompute jobs; never cached.</summary>
    Task<RecomputeOverviewDTO> GetRecomputeOverviewAsync(CancellationToken cancellationToken = default);
    /// <summary>Queues a recompute of the range; validation failures throw with the first error as message.</summary>
    Task<RecomputeJobDTO> CreateRecomputeJobAsync(CreateRecomputeJobRequest request, CancellationToken cancellationToken = default);
    /// <summary>Database and per-table disk use, read from the PostgreSQL catalog; never cached.</summary>
    Task<DatabaseStorageDTO> GetDatabaseStorageAsync(CancellationToken cancellationToken = default);
}