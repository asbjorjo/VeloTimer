using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// A facility's periods left out of leaderboards (api/statistics-leaderboard-exclusions-contract.md). Facility admins
/// (<c>facility.manage</c> on the facility) read and change them; a change recomputes the times in the period in the
/// background, so leaderboards follow within minutes.
/// </summary>
public interface ILeaderboardExclusionService
{
    /// <summary>The facility's periods, latest first.</summary>
    Task<IReadOnlyList<LeaderboardExclusionDTO>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default);
    Task<LeaderboardExclusionDTO> AddAsync(Guid facilityId, SaveLeaderboardExclusionDTO exclusion, CancellationToken cancellationToken = default);
    Task<LeaderboardExclusionDTO> ReplaceAsync(Guid facilityId, Guid exclusionId, SaveLeaderboardExclusionDTO exclusion, CancellationToken cancellationToken = default);
    Task RemoveAsync(Guid facilityId, Guid exclusionId, CancellationToken cancellationToken = default);
}

public sealed class LeaderboardExclusionHttpService(HttpClient httpClient) : ILeaderboardExclusionService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<IReadOnlyList<LeaderboardExclusionDTO>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<LeaderboardExclusionDTO>>(HttpMethod.Get, Path(facilityId), null, cancellationToken) ?? [];

    public async Task<LeaderboardExclusionDTO> AddAsync(Guid facilityId, SaveLeaderboardExclusionDTO exclusion, CancellationToken cancellationToken = default) =>
        await client.SendAsync<LeaderboardExclusionDTO>(HttpMethod.Post, Path(facilityId), exclusion, cancellationToken)
        ?? throw new HttpRequestException("Missing leaderboard exclusion response.");

    public async Task<LeaderboardExclusionDTO> ReplaceAsync(Guid facilityId, Guid exclusionId, SaveLeaderboardExclusionDTO exclusion,
        CancellationToken cancellationToken = default) =>
        await client.SendAsync<LeaderboardExclusionDTO>(HttpMethod.Put, $"{Path(facilityId)}/{exclusionId}", exclusion, cancellationToken)
        ?? throw new HttpRequestException("Missing leaderboard exclusion response.");

    public Task RemoveAsync(Guid facilityId, Guid exclusionId, CancellationToken cancellationToken = default) =>
        client.SendAsync<object>(HttpMethod.Delete, $"{Path(facilityId)}/{exclusionId}", null, cancellationToken);

    private static string Path(Guid facilityId) => $"api/admin/facilities/{facilityId}/leaderboard-exclusions";
}
