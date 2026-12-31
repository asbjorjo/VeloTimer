using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// Riding teams for WebAssembly rendering: the Access API's routes (<c>/api/access/teams</c>) with the user's token. Any
/// signed-in user; Access decides who is in a team. Antiforgery on writes, never cached.
/// </summary>
internal static class RidingTeamBffEndpoints
{
    internal static void MapRidingTeamBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var teams = endpoints.MapGroup(AccessRoutes.Teams).RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme
        }).ExcludeFromDescription();
        teams.AddEndpointFilter(AccessBffEndpoints.Guard);
        teams.MapGet("", (IRidingTeamsService service, CancellationToken ct) => service.ListAsync(ct));
        teams.MapPost("", (CreateRidingTeamRequest body, IRidingTeamsService service, CancellationToken ct) => service.CreateAsync(body, ct));
        teams.MapPost("/invite/preview", (AccessInviteTokenRequest body, IRidingTeamsService service, CancellationToken ct) => service.PreviewAsync(body.Token, ct));
        teams.MapPost("/invite/accept", (AccessInviteTokenRequest body, IRidingTeamsService service, CancellationToken ct) => service.AcceptAsync(body.Token, ct));
        var team = teams.MapGroup("/{id:guid}");
        team.MapGet("", (Guid id, IRidingTeamsService service, CancellationToken ct) => service.GetAsync(id, ct));
        team.MapPut("", (Guid id, RenameRidingTeamRequest body, IRidingTeamsService service, CancellationToken ct) => service.RenameAsync(id, body.Name, ct));
        team.MapDelete("", async (Guid id, IRidingTeamsService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        team.MapPost("/links/{role}", (Guid id, string role, IRidingTeamsService service, CancellationToken ct) => service.ReplaceLinkAsync(id, role, ct));
        team.MapPut("/power", (Guid id, ShareRidingTeamPowerRequest body, IRidingTeamsService service, CancellationToken ct) => service.SharePowerAsync(id, body.Shares, ct));
        team.MapPut("/people/{userId:guid}", (Guid id, Guid userId, SetRidingTeamManagerRequest body, IRidingTeamsService service, CancellationToken ct) =>
            service.SetManagerAsync(id, userId, body.Manages, ct));
        team.MapDelete("/people/{userId:guid}", async (Guid id, Guid userId, IRidingTeamsService service, CancellationToken ct) =>
        {
            await service.RemoveAsync(id, userId, ct);
            return Results.NoContent();
        });
    }
}
