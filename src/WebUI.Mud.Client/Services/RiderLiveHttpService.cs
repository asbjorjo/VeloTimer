using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Reads the live stream from the BFF in the browser, with response streaming turned on.</summary>
public sealed class RiderLiveHttpService(HttpClient httpClient) : IRiderLiveService
{
    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken) =>
        OpenAsync("api/" + RiderLiveRoutes.Path(riderId), cancellationToken);

    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenSquadAsync(IReadOnlyList<Guid> riderIds, CancellationToken cancellationToken) =>
        OpenAsync("api/" + RiderLiveRoutes.SquadPath(riderIds), cancellationToken);

    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenTeamAsync(Guid teamId, int metres, DateTimeOffset? start, CancellationToken cancellationToken) =>
        OpenAsync("api/" + TeamLiveRoutes.Path(teamId, metres, start), cancellationToken);

    private Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(string url, CancellationToken cancellationToken)
    {
        var request = RiderLiveSse.Request(url);
        request.SetBrowserResponseStreamingEnabled(true);
        return RiderLiveSse.OpenAsync(httpClient, request, cancellationToken);
    }
}
