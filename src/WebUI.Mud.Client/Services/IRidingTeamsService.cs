using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The signed-in user's riding teams (api/access-contract.md "Riding teams"). Server rendering calls the Access API;
/// WebAssembly goes through the same routes on the BFF. Failures throw <see cref="AccessUiException"/>.
/// </summary>
public interface IRidingTeamsService
{
    Task<IReadOnlyList<RidingTeamDTO>> ListAsync(CancellationToken ct);
    Task<RidingTeamDTO> GetAsync(Guid id, CancellationToken ct);
    Task<RidingTeamDTO> CreateAsync(CreateRidingTeamRequest request, CancellationToken ct);
    Task<RidingTeamDTO> RenameAsync(Guid id, string name, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    /// <summary>Replaces the link for one of <see cref="RidingTeamRoles"/>.</summary>
    Task<RidingTeamDTO> ReplaceLinkAsync(Guid id, string role, CancellationToken ct);
    Task<RidingTeamDTO> SetManagerAsync(Guid id, Guid userId, bool manages, CancellationToken ct);
    /// <summary>Whether the user shows the team their power on the efforts they share.</summary>
    Task<RidingTeamDTO> SharePowerAsync(Guid id, bool shares, CancellationToken ct);
    /// <summary>Takes someone out, or the user themself.</summary>
    Task RemoveAsync(Guid id, Guid userId, CancellationToken ct);
    Task<RidingTeamInviteDTO> PreviewAsync(string token, CancellationToken ct);
    Task<RidingTeamDTO> AcceptAsync(string token, CancellationToken ct);
}
