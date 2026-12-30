using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Team efforts from the Statistics API with the signed-in user's token, which it shows to Access (api/team-efforts-contract.md).</summary>
public sealed class TeamEffortsService(IStatisticsClient statistics) : ITeamEffortsService
{
    public Task<TeamEffortsDTO> ListAsync(Guid teamId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(() => statistics.ListTeamEffortsAsync(teamId, from, to, cancellationToken));

    public Task<TeamEffortDTO> GetAsync(Guid teamId, DateTimeOffset start, int? metres, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(() => statistics.GetTeamEffortAsync(teamId, start, metres, cancellationToken));
}
