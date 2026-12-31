using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Team efforts from the Statistics API with the signed-in user's token, which it shows to Access (api/team-efforts-contract.md).</summary>
public sealed class TeamEffortsService(IStatisticsClient statistics) : ITeamEffortsService
{
    public Task<TeamEffortsDTO> ListAsync(Guid teamId, DateTimeOffset from, DateTimeOffset to, int? metres = null, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(() => statistics.ListTeamEffortsAsync(teamId, from, to, metres, cancellationToken));

    public Task<TeamEffortDTO> GetAsync(Guid teamId, DateTimeOffset start, int? metres, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(() => statistics.GetTeamEffortAsync(teamId, start, metres, cancellationToken));

    public Task<TeamEffortNoteDTO> SaveNoteAsync(Guid teamId, DateTimeOffset start, int? metres, TeamEffortNoteDTO note, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(() => statistics.SaveTeamEffortNoteAsync(teamId, start, metres, note, cancellationToken));

    public Task<IReadOnlyList<TeamTargetDTO>> TargetsAsync(Guid teamId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute<IReadOnlyList<TeamTargetDTO>>(async () => [.. await statistics.ListTeamTargetsAsync(teamId, cancellationToken)]);

    public Task<TeamTargetDTO> SaveTargetAsync(Guid teamId, int metres, SaveTeamTargetRequest target, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(() => statistics.SaveTeamTargetAsync(teamId, metres, target, cancellationToken));

    public Task DeleteTargetAsync(Guid teamId, int metres, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await statistics.DeleteTeamTargetAsync(teamId, metres, cancellationToken);
            return true;
        });
}
