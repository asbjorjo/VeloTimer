using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Reads the Statistics API's live streams with the signed-in user's token (docs/live-rider-feed-plan.md phases 2
/// and 3); the Statistics API checks coach grants. Its
/// HTTP client has no resilience handler or timeout, which would cut a stream that is meant to stay open for hours.
/// </summary>
public sealed class RiderLiveService(IHttpClientFactory clients) : IRiderLiveService
{
    public const string HttpClientName = "statistics-live";

    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken) =>
        OpenAsync(RiderLiveRoutes.Path(riderId), cancellationToken);

    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenSquadAsync(IReadOnlyList<Guid> riderIds, CancellationToken cancellationToken) =>
        OpenAsync(RiderLiveRoutes.SquadPath(riderIds), cancellationToken);

    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenTeamAsync(Guid teamId, int metres, DateTimeOffset? start, CancellationToken cancellationToken) =>
        OpenAsync(TeamLiveRoutes.Path(teamId, metres, start), cancellationToken);

    private Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(string path, CancellationToken cancellationToken) =>
        RiderLiveSse.OpenAsync(clients.CreateClient(HttpClientName), RiderLiveSse.Request("api/statistics/" + path), cancellationToken);
}
