using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Periods left out of leaderboards per facility through Statistics, with the user's token. Facilities.Admin is the entry
/// gate; Statistics checks <c>facility.manage</c> on the facility (403 otherwise).
/// </summary>
public sealed class LeaderboardExclusionService(IStatisticsClient statistics, WebUiCache cache) : ILeaderboardExclusionService
{
    public Task<IReadOnlyList<Contracts.LeaderboardExclusionDTO>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        Call(async () => (IReadOnlyList<Contracts.LeaderboardExclusionDTO>)
            (await statistics.ListLeaderboardExclusionsAsync(facilityId, cancellationToken)).Exclusions.Select(Map).ToList(), cancellationToken);

    public Task<Contracts.LeaderboardExclusionDTO> AddAsync(Guid facilityId, Contracts.SaveLeaderboardExclusionDTO exclusion,
        CancellationToken cancellationToken = default) =>
        Call(async () => Map(await statistics.AddLeaderboardExclusionAsync(facilityId, Map(exclusion), cancellationToken)), cancellationToken);

    public Task<Contracts.LeaderboardExclusionDTO> ReplaceAsync(Guid facilityId, Guid exclusionId, Contracts.SaveLeaderboardExclusionDTO exclusion,
        CancellationToken cancellationToken = default) =>
        Call(async () => Map(await statistics.ReplaceLeaderboardExclusionAsync(facilityId, exclusionId, Map(exclusion), cancellationToken)), cancellationToken);

    public Task RemoveAsync(Guid facilityId, Guid exclusionId, CancellationToken cancellationToken = default) =>
        Call(async () =>
        {
            await AdministrationClientCall.ExecuteNoContent(() => statistics.RemoveLeaderboardExclusionAsync(facilityId, exclusionId, cancellationToken));
            return true;
        }, cancellationToken);

    private Task<T> Call<T>(Func<Task<T>> action, CancellationToken cancellationToken) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
            return await action();
        });

    private static Contracts.LeaderboardExclusionDTO Map(LeaderboardExclusionDTO exclusion) =>
        new(exclusion.Id, exclusion.FacilityId, (Contracts.LeaderboardExclusionKind)exclusion.Kind, exclusion.Reason,
            exclusion.StartsAtUtc, exclusion.EndsAtUtc, exclusion.CreatedAtUtc, exclusion.UpdatedAtUtc);

    private static SaveLeaderboardExclusionDTO Map(Contracts.SaveLeaderboardExclusionDTO exclusion) => new()
    {
        Kind = (int)exclusion.Kind,
        Reason = exclusion.Reason,
        StartsAtUtc = exclusion.StartsAtUtc,
        EndsAtUtc = exclusion.EndsAtUtc
    };
}
