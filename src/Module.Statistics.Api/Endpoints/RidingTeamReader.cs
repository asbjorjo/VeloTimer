using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>Riding teams from the Access API, which decides who is in one (api/access-contract.md "Riding teams").</summary>
public interface IRidingTeamReader
{
    /// <summary>The team as the caller sees it, or null when they are not in it.</summary>
    Task<RidingTeamDTO?> GetAsync(Guid teamId, CancellationToken cancellationToken);
}

/// <summary>Asks with the caller's own token on every read, so leaving a team counts at once.</summary>
internal sealed class RidingTeamReader(HttpClient client, IHttpContextAccessor accessor) : IRidingTeamReader
{
    public async Task<RidingTeamDTO?> GetAsync(Guid teamId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{AccessRoutes.Teams}/{teamId}");
        if (AuthenticationHeaderValue.TryParse(accessor.HttpContext?.Request.Headers.Authorization, out var authorization))
            request.Headers.Authorization = authorization;
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RidingTeamDTO>(cancellationToken)
            ?? throw new HttpRequestException("Access returned no team.");
    }
}
