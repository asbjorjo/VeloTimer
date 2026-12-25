using System.Net;
using System.Net.Http.Headers;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Statistics.Interface;

namespace VeloTime.Platform.Test;

/// <summary>The WebUI's Statistics requests say when they are made for a signed-out visitor.</summary>
public sealed class SignedOutCallerHandlerTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("token", false)]
    public async Task OnlyRequestsWithoutATokenAreMarked(string? token, bool marked)
    {
        HttpRequestMessage? sent = null;
        using var client = new HttpMessageInvoker(new SignedOutCallerHandler { InnerHandler = new Capture(request => sent = request) });
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://statistics.test/");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Twice, as a retry sends the same request again.
        for (var i = 0; i < 2; i++) (await client.SendAsync(request, default)).Dispose();

        Assert.Equal(marked ? ["true"] : [], sent!.Headers.TryGetValues(StatisticsCallers.OutsideHeader, out var values) ? values : []);
    }

    private sealed class Capture(Action<HttpRequestMessage> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
