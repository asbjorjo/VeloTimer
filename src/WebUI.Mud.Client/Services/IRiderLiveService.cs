using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>One event of the live rider stream: its type (see <c>RiderLiveEvents</c>) and its JSON data.</summary>
public sealed record RiderLiveMessage(string EventType, string Data);

/// <summary>
/// The live rider stream (docs/live-rider-feed-plan.md, api/rider-sessions-contract.md "Live"). <c>riderId</c> null
/// means the signed-in rider. The server implementation reads the Statistics API with the user's token; the browser
/// one reads the BFF route, which relays the same events.
/// </summary>
public interface IRiderLiveService
{
    /// <summary>
    /// Opens the stream. Throws <see cref="HttpRequestException"/> with the status code when it is refused (403, 429).
    /// The events end when the server closes the stream or <paramref name="cancellationToken"/> fires.
    /// </summary>
    Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken);
}

public static class RiderLiveRoutes
{
    public const string Me = "api/me/live";
}

/// <summary>Opens a Server-Sent Events request and reads its events; shared by the server and browser services.</summary>
public static class RiderLiveSse
{
    public static HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return request;
    }

    public static async Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(HttpClient client, HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"The live stream was refused ({(int)status}).", null, status);
        }
        return ReadAsync(response, cancellationToken);
    }

    private static async IAsyncEnumerable<RiderLiveMessage> ReadAsync(HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using (response)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await foreach (var item in SseParser.Create(stream).EnumerateAsync(cancellationToken))
                yield return new RiderLiveMessage(item.EventType, item.Data);
        }
    }
}
