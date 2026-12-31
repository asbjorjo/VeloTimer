using VeloTime.Module.Access.Client;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using static VeloTime.WebUI.Mud.Access.ServerAccessAdministrationService;

namespace VeloTime.WebUI.Mud.Access;

/// <summary>Server rendering and the BFF: the Access API's riding teams with the user's token.</summary>
public sealed class ServerRidingTeamsService(IAccessClient access) : IRidingTeamsService
{
    public async Task<IReadOnlyList<RidingTeamDTO>> ListAsync(CancellationToken ct) => (await Call(() => access.ListMyRidingTeamsAsync(ct))).ToList();
    public Task<RidingTeamDTO> GetAsync(Guid id, CancellationToken ct) => Call(() => access.GetRidingTeamAsync(id, ct));
    public Task<RidingTeamDTO> CreateAsync(CreateRidingTeamRequest request, CancellationToken ct) => Call(() => access.CreateRidingTeamAsync(request, ct));
    public Task<RidingTeamDTO> RenameAsync(Guid id, string name, CancellationToken ct) => Call(() => access.RenameRidingTeamAsync(id, new(name), ct));
    public Task DeleteAsync(Guid id, CancellationToken ct) => Done(() => access.DeleteRidingTeamAsync(id, ct));
    public Task<RidingTeamDTO> ReplaceLinkAsync(Guid id, string role, CancellationToken ct) => Call(() => access.ReplaceRidingTeamLinkAsync(id, role, ct));
    public Task<RidingTeamDTO> SetManagerAsync(Guid id, Guid userId, bool manages, CancellationToken ct) =>
        Call(() => access.SetRidingTeamManagerAsync(id, userId, new(manages), ct));
    public Task<RidingTeamDTO> SharePowerAsync(Guid id, bool shares, CancellationToken ct) => Call(() => access.ShareRidingTeamPowerAsync(id, new(shares), ct));
    public Task RemoveAsync(Guid id, Guid userId, CancellationToken ct) => Done(() => access.RemoveRidingTeamPersonAsync(id, userId, ct));
    public Task<RidingTeamInviteDTO> PreviewAsync(string token, CancellationToken ct) => Call(() => access.PreviewRidingTeamInviteAsync(new(token), ct));
    public Task<RidingTeamDTO> AcceptAsync(string token, CancellationToken ct) => Call(() => access.AcceptRidingTeamInviteAsync(new(token), ct));

    private static Task Done(Func<Task> call) => Call(async () => { await call(); return true; });
}
