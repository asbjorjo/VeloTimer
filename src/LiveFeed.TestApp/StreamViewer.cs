using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;

namespace VeloTime.LiveFeed.TestApp;

internal sealed class StreamViewer(HttpClient http, ISignIn signIn, TextWriter output)
{
    private static readonly Uri ApiBase = new("https://api.development.veloti.me/api/statistics/");

    public async Task RunAsync(StreamTarget target, CancellationToken cancellationToken)
    {
        var tokens = await signIn.LoginAsync(cancellationToken);
        if (target.IsRiderList)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ApiBase, target.Path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Coached riders request failed (HTTP {(int)response.StatusCode}).");
            await output.WriteLineAsync(await response.Content.ReadAsStringAsync(timeout.Token));
            return;
        }
        var delay = TimeSpan.FromSeconds(3);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30))
                tokens = await RefreshOrLoginAsync(tokens, cancellationToken);

            var renewAfter = tokens.ExpiresAt - DateTimeOffset.UtcNow - TimeSpan.FromSeconds(20);
            if (renewAfter <= TimeSpan.Zero)
                throw new InvalidOperationException("The access token expires too soon to open a stream.");
            using var renew = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            renew.CancelAfter(renewAfter);
            var unauthorized = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ApiBase, target.Path));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, renew.Token);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    unauthorized = true;
                    await output.WriteLineAsync("Stream returned HTTP 401; refreshing sign-in.");
                }
                else if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                {
                    await output.WriteLineAsync($"Stream returned HTTP {(int)response.StatusCode}; retrying.");
                }
                else
                {
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException($"Stream refused (HTTP {(int)response.StatusCode}). Check rider grants and IDs.");
                    if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The server did not return text/event-stream.");
                    await output.WriteLineAsync("--- Connected; new snapshot follows ---");
                    delay = TimeSpan.FromSeconds(3);
                    await using var stream = await response.Content.ReadAsStreamAsync(renew.Token);
                    await foreach (var item in SseParser.Create(stream).EnumerateAsync(renew.Token))
                        await output.WriteLineAsync($"[{DateTimeOffset.UtcNow:O}] event={item.EventType} id={item.EventId ?? "-"} data={item.Data}");
                    await output.WriteLineAsync("Stream ended; reconnecting.");
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && renew.IsCancellationRequested)
            {
                await output.WriteLineAsync("Refreshing the token and reconnecting.");
                tokens = await RefreshOrLoginAsync(tokens, cancellationToken);
                continue;
            }
            catch (HttpRequestException ex)
            {
                await output.WriteLineAsync($"Stream connection failed: {ex.Message}. Retrying.");
            }
            catch (IOException ex)
            {
                await output.WriteLineAsync($"Stream interrupted: {ex.Message}. Retrying.");
            }

            if (unauthorized)
                tokens = await RefreshOrLoginAsync(tokens, cancellationToken);
            await Task.Delay(delay, cancellationToken);
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
        }
    }

    private async Task<Tokens> RefreshOrLoginAsync(Tokens tokens, CancellationToken cancellationToken)
    {
        try
        {
            return await signIn.RefreshAsync(tokens, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await output.WriteLineAsync($"Token refresh failed: {ex.Message} Sign in again.");
            return await signIn.LoginAsync(cancellationToken);
        }
    }
}
