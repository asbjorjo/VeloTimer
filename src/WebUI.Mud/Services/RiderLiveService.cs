using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Reads the Statistics API's live stream with the signed-in user's token (docs/live-rider-feed-plan.md phase 2). Its
/// HTTP client has no resilience handler or timeout, which would cut a stream that is meant to stay open for hours.
/// </summary>
public sealed class RiderLiveService(IHttpClientFactory clients) : IRiderLiveService
{
    public const string HttpClientName = "statistics-live";

    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken)
    {
        if (riderId is not null) throw new NotSupportedException("Coach live streams arrive in phase 3.");
        return RiderLiveSse.OpenAsync(clients.CreateClient(HttpClientName), RiderLiveSse.Request("api/statistics/me/live"),
            cancellationToken);
    }
}
