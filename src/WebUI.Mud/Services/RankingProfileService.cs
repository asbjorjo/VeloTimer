using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>The server transport: the Statistics API's <c>/me/ranking-profile</c> with the signed-in user's token.</summary>
public sealed class RankingProfileService(IStatisticsClient statistics) : IRankingProfileService
{
    public Task<Contracts.RankingProfileDTO> GetAsync(CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var profile = await statistics.GetOwnRankingProfileAsync(cancellationToken);
            return new Contracts.RankingProfileDTO(profile.BirthYear, profile.Gender);
        });

    public Task<Contracts.RankingProfileDTO> SaveAsync(Contracts.RankingProfileDTO profile, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var saved = await statistics.SaveOwnRankingProfileAsync(
                new RankingProfileDTO { BirthYear = profile.BirthYear, Gender = profile.Gender }, cancellationToken);
            return new Contracts.RankingProfileDTO(saved.BirthYear, saved.Gender);
        });
}
