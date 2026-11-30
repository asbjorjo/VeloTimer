using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Reads the live stream from the BFF in the browser, with response streaming turned on.</summary>
public sealed class RiderLiveHttpService(HttpClient httpClient) : IRiderLiveService
{
    public Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken)
    {
        var request = RiderLiveSse.Request(RiderLiveRoutes.Me);
        request.SetBrowserResponseStreamingEnabled(true);
        return RiderLiveSse.OpenAsync(httpClient, request, cancellationToken);
    }
}
