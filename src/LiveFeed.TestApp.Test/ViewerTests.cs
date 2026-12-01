using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Text;
using VeloTime.LiveFeed.TestApp;

namespace VeloTime.LiveFeed.TestApp.Test;

public sealed class ViewerTests
{
    private const string Rider = "12345678-1234-1234-1234-123456789abc";
    private const string Other = "23456789-1234-1234-1234-123456789abc";

    [Theory]
    [InlineData("me", null, "me/live")]
    [InlineData("coached", null, "me/coached-riders")]
    [InlineData("rider", Rider, "riders/" + Rider + "/live")]
    [InlineData("squad", Rider + "," + Other, "coach/live?riders=" + Rider + "," + Other)]
    public void ValidModesBuildExpectedPath(string mode, string? ids, string expected)
    {
        Assert.True(StreamTarget.TryParse(ids is null ? [mode] : [mode, ids], out var target, out _));
        Assert.Equal(expected, target!.Path);
        Assert.Equal(mode == "coached", target.IsRiderList);
    }

    [Fact]
    public void InvalidRidersAndDuplicatesAreRejected()
    {
        Assert.False(StreamTarget.TryParse(["rider", "bad"], out _, out _));
        Assert.False(StreamTarget.TryParse(["squad", Rider + "," + Rider], out _, out _));
        Assert.False(StreamTarget.TryParse(["squad", string.Join(',', Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()))], out _, out _));
    }

    [Theory]
    [InlineData("--ignore-ssl-errors", "me")]
    [InlineData("me", "--ignore-ssl-errors")]
    public void FlagIsExplicitAndCanBePlacedBeforeOrAfterMode(string first, string second)
    {
        Assert.True(StreamTarget.TryParse([first, second], out var target, out _));
        Assert.True(target!.IgnoreCertificateErrors);
        Assert.True(StreamTarget.TryParse(["me"], out var defaultTarget, out _));
        Assert.False(defaultTarget!.IgnoreCertificateErrors);
        Assert.False(StreamTarget.TryParse(["--ignore-ssl-errors", "me", "--ignore-ssl-errors"], out _, out _));
        Assert.True(StreamTarget.TryParse(["rider", Rider, "--ignore-ssl-errors"], out var rider, out _));
        Assert.True(rider!.IgnoreCertificateErrors);
        Assert.True(StreamTarget.TryParse(["--ignore-ssl-errors", "squad", Rider + "," + Other], out var squad, out _));
        Assert.True(squad!.IgnoreCertificateErrors);
    }

    [Fact]
    public void CertificateBypassIsOptInAndLimitedToDevelopmentEndpoints()
    {
        using var normal = ViewerHttpHandler.Create(false);
        Assert.Null(normal.ServerCertificateCustomValidationCallback);
        using var insecure = ViewerHttpHandler.Create(true);
        var validate = insecure.ServerCertificateCustomValidationCallback!;
        using var auth = new HttpRequestMessage(HttpMethod.Get, "https://auth.development.veloti.me/realms/velotime");
        using var api = new HttpRequestMessage(HttpMethod.Get, "https://api.development.veloti.me/api/statistics/me/live");
        using var other = new HttpRequestMessage(HttpMethod.Get, "https://example.com/");
        using var wrongPort = new HttpRequestMessage(HttpMethod.Get, "https://api.development.veloti.me:8443/");
        Assert.True(validate(auth, null, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(validate(api, null, null, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(validate(other, null, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(validate(wrongPort, null, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(validate(other, null, null, SslPolicyErrors.None));
    }

    [Fact]
    public async Task UnauthorizedStreamRefreshesAndPrintsSseEvents()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var calls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            calls++;
            Assert.Equal("https://api.development.veloti.me/api/statistics/me/live", request.RequestUri!.ToString());
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal(calls == 1 ? "old" : "new", request.Headers.Authorization.Parameter);
            Assert.Contains(request.Headers.Accept, a => a.MediaType == "text/event-stream");
            if (calls == 1) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("event: session\ndata: {\"session\":null}\n\nevent: sample\nid: 2026-01-01T00:00:00Z\ndata: {\"id\":\"sample\"}\n\n")
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return response;
        }));
        var auth = new FakeSignIn();
        using var output = new CancellingWriter(cancel, "event=sample");
        var viewer = new StreamViewer(client, auth, output);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => viewer.RunAsync(new StreamTarget("me/live"), cancel.Token));
        Assert.Equal(1, auth.Refreshes);
        Assert.Contains("HTTP 401", output.ToString());
        Assert.Contains("event=session", output.ToString());
        Assert.Contains("event=sample id=2026-01-01T00:00:00Z data={\"id\":\"sample\"}", output.ToString());
        Assert.DoesNotContain("old", output.ToString());
        Assert.DoesNotContain("new", output.ToString().Replace("new snapshot", ""));
    }

    [Fact]
    public async Task ForbiddenStreamIsReportedWithoutRetry()
    {
        using var client = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new StreamViewer(client, new FakeSignIn(), TextWriter.Null).RunAsync(new StreamTarget("me/live"), CancellationToken.None));
        Assert.Contains("403", error.Message);
    }

    [Fact]
    public async Task CoachedRidersCanBeListedWithTheSignedInToken()
    {
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal("https://api.development.veloti.me/api/statistics/me/coached-riders", request.RequestUri!.ToString());
            Assert.Equal("old", request.Headers.Authorization!.Parameter);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"userId\":\"" + Rider + "\"}]") };
        }));
        using var output = new StringWriter();
        await new StreamViewer(client, new FakeSignIn(), output)
            .RunAsync(new StreamTarget("me/coached-riders", IsRiderList: true), CancellationToken.None);
        Assert.Contains(Rider, output.ToString());
    }

    [Fact]
    public async Task ThrottlingRetriesWithoutResumeCursorAndDisplaysSnapshotAndRevision()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var calls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.False(request.Headers.Contains("Last-Event-ID"));
            if (++calls == 1) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("event: session\ndata: {\"session\":null}\n\nevent: revised\ndata: {\"removedSampleIds\":[\"id\"]}\n\nevent: heartbeat\ndata: {}\n\n")
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return response;
        }));
        using var output = new CancellingWriter(cancel, "event=heartbeat");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new StreamViewer(client, new FakeSignIn(), output).RunAsync(new StreamTarget("coach/live?riders=" + Rider), cancel.Token));
        Assert.Equal(2, calls);
        Assert.Contains("HTTP 429", output.ToString());
        Assert.Contains("new snapshot follows", output.ToString());
        Assert.Contains("event=revised", output.ToString());
        Assert.Contains("event=heartbeat", output.ToString());
    }

    [Fact]
    public async Task RefreshFailureRequiresNewSignIn()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var auth = new FakeSignIn { FailRefresh = true };
        using var output = new CancellingWriter(cancel, "Token refresh failed");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new StreamViewer(client, auth, output).RunAsync(new StreamTarget("me/live"), cancel.Token));
        Assert.Equal(2, auth.Logins);
        Assert.Contains("Sign in again", output.ToString());
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class FakeSignIn : ISignIn
    {
        public int Refreshes { get; private set; }
        public int Logins { get; private set; }
        public bool FailRefresh { get; init; }
        public Task<Tokens> LoginAsync(CancellationToken cancellationToken)
        {
            Logins++;
            return Task.FromResult(new Tokens("old", "refresh", DateTimeOffset.UtcNow.AddMinutes(5)));
        }
        public Task<Tokens> RefreshAsync(Tokens tokens, CancellationToken cancellationToken)
        {
            Refreshes++;
            if (FailRefresh) throw new InvalidOperationException("refresh refused");
            return Task.FromResult(new Tokens("new", "refresh", DateTimeOffset.UtcNow.AddMinutes(5)));
        }
    }

    private sealed class CancellingWriter(CancellationTokenSource cancel, string marker) : StringWriter
    {
        public override Task WriteLineAsync(string? value)
        {
            var task = base.WriteLineAsync(value);
            if (value?.Contains(marker) == true) cancel.Cancel();
            return task;
        }
    }
}
