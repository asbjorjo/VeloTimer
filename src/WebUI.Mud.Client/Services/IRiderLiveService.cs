using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>One event of the live rider stream: its type (see <c>RiderLiveEvents</c>) and its JSON data.</summary>
public sealed record RiderLiveMessage(string EventType, string Data);

/// <summary>
/// The live rider streams (docs/live-rider-feed-plan.md, api/rider-sessions-contract.md "Live"). <c>riderId</c> null
/// means the signed-in rider; another id is a coached rider, and the squad stream follows several. The server implementation reads the Statistics API with the user's token; the browser
/// one reads the BFF route, which relays the same events.
/// </summary>
public interface IRiderLiveService
{
    /// <summary>
    /// Opens the stream. Throws <see cref="HttpRequestException"/> with the status code when it is refused (403, 429).
    /// The events end when the server closes the stream or <paramref name="cancellationToken"/> fires.
    /// </summary>
    Task<IAsyncEnumerable<RiderLiveMessage>> OpenAsync(Guid? riderId, CancellationToken cancellationToken);

    /// <summary>Opens one stream over up to <see cref="RiderLiveRoutes.MaxSquadRiders"/> coached riders; every event
    /// carries its rider's id. Throws like <see cref="OpenAsync"/>.</summary>
    Task<IAsyncEnumerable<RiderLiveMessage>> OpenSquadAsync(IReadOnlyList<Guid> riderIds, CancellationToken cancellationToken);

    /// <summary>Opens the stream of a riding team's effort over <paramref name="metres"/> (<c>TeamLiveEvents</c>), counted from the loop nearest
    /// <paramref name="start"/> or from where the riders got into a line. Throws like <see cref="OpenAsync"/>, and with 404 for a team the user is not in.</summary>
    Task<IAsyncEnumerable<RiderLiveMessage>> OpenTeamAsync(Guid teamId, int metres, DateTimeOffset? start, CancellationToken cancellationToken);
}

/// <summary>
/// Stream paths, shared by the BFF (<c>api/</c> + path) and the Statistics API (<c>api/statistics/</c> + path), and the
/// Live pages.
/// </summary>
public static class RiderLiveRoutes
{
    /// <summary>Riders one squad stream may follow (the Statistics API's limit).</summary>
    public const int MaxSquadRiders = 20;

    public const string Me = "api/me/live";

    /// <summary><c>me/live</c>, or <c>riders/{riderId}/live</c> for a coached rider.</summary>
    public static string Path(Guid? riderId) => riderId is { } rider ? $"riders/{rider:D}/live" : "me/live";

    /// <summary><c>coach/live?riders=...</c> for the squad stream.</summary>
    public static string SquadPath(IEnumerable<Guid> riderIds) =>
        $"coach/live?riders={string.Join(',', riderIds.Select(r => r.ToString("D")))}";

    /// <summary>The Live page, for the signed-in rider or a coached rider.</summary>
    public static string Page(Guid? riderId) => riderId is { } rider ? $"{RiderRoutes.CoachRider(rider)}/live" : RiderRoutes.Live;

    /// <summary>The coach's squad page.</summary>
    public const string SquadPage = RiderRoutes.CoachLive;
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
