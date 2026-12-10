using System.Net.Http.Json;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The signed-in rider's own date of birth and gender category for gendered and age-grouped rankings
/// (docs/ranking-groups-plan.md). Only the rider reads or writes them.
/// </summary>
public interface IRankingProfileService
{
    Task<RankingProfileDTO> GetAsync(CancellationToken cancellationToken = default);

    Task<RankingProfileDTO> SaveAsync(RankingProfileDTO profile, CancellationToken cancellationToken = default);

    /// <summary>Whether the rider shows in public statistics; true when the rider has no profile yet.</summary>
    Task<ProfileVisibilityDTO> GetVisibilityAsync(CancellationToken cancellationToken = default);

    Task<ProfileVisibilityDTO> SaveVisibilityAsync(ProfileVisibilityDTO visibility, CancellationToken cancellationToken = default);
}

/// <summary>The BFF route shared by the BFF and its browser client.</summary>
public static class RankingProfileRoutes
{
    public const string Path = "api/me/ranking-profile";
    public const string VisibilityPath = "api/me/profile-visibility";
}

/// <summary>The browser transport over the BFF.</summary>
public sealed class RankingProfileHttpService(HttpClient httpClient) : IRankingProfileService
{
    public async Task<RankingProfileDTO> GetAsync(CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RankingProfileDTO>(RankingProfileRoutes.Path, cancellationToken)
        ?? new RankingProfileDTO(null, null);

    public async Task<RankingProfileDTO> SaveAsync(RankingProfileDTO profile, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(RankingProfileRoutes.Path, profile, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RankingProfileDTO>(cancellationToken) ?? profile;
    }

    public async Task<ProfileVisibilityDTO> GetVisibilityAsync(CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<ProfileVisibilityDTO>(RankingProfileRoutes.VisibilityPath, cancellationToken)
        ?? new ProfileVisibilityDTO(true);

    public async Task<ProfileVisibilityDTO> SaveVisibilityAsync(ProfileVisibilityDTO visibility, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync(RankingProfileRoutes.VisibilityPath, visibility, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ProfileVisibilityDTO>(cancellationToken) ?? visibility;
    }
}
