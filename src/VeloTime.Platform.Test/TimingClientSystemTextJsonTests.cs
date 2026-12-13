using System.Net;
using System.Text;
using System.Text.Json;
using ApiException = VeloTime.Module.Timing.Client.ApiException;
using TimingClient = VeloTime.Module.Timing.Client.TimingClient;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.Platform.Test;

public class TimingClientSystemTextJsonTests
{
    private const string Version = """
        {"version":3,"values":{"x2":{"ratio":0.100000000000000001,"label":"2026-12-12T10:00:00+01:00","big":1e300}},
         "secretKeys":["x2.password"],"changedSecretKeys":[],"createdAtUtc":"2026-12-12T17:00:00Z","comment":"c"}
        """;

    [Fact]
    public async Task AgentSettingValuesKeepTheirJsonText()
    {
        var handler = new StubHandler(HttpStatusCode.OK, Version);
        var client = new TimingClient(new HttpClient(handler) { BaseAddress = new("http://timing/") });

        var version = await client.SendSystemTextJsonAsync<AgentConfigurationVersionDTO>(HttpMethod.Put,
            "api/timing/admin/installations/00000000-0000-0000-0000-000000000001/configuration",
            new SaveAgentConfigurationRequest { ExpectedVersion = 2, Values = new() { ["x2"] = JsonDocument.Parse("""{"ratio":0.100000000000000001}""").RootElement } },
            CancellationToken.None);

        var x2 = version.Values["x2"];
        Assert.Equal("0.100000000000000001", x2.GetProperty("ratio").GetRawText());
        Assert.Equal("2026-12-12T10:00:00+01:00", x2.GetProperty("label").GetString());
        Assert.Equal("1e300", x2.GetProperty("big").GetRawText());
        Assert.Equal(DateTimeKind.Utc, version.CreatedAtUtc.Kind);
        Assert.Equal(HttpMethod.Put, handler.Method);
        Assert.Equal("/api/timing/admin/installations/00000000-0000-0000-0000-000000000001/configuration", handler.Path);
        Assert.Contains("\"ratio\":0.100000000000000001", handler.Body);
        Assert.Contains("\"expectedVersion\":2", handler.Body);
    }

    [Fact]
    public async Task ErrorStatusThrowsApiExceptionWithTheResponse()
    {
        var client = new TimingClient(new HttpClient(new StubHandler((HttpStatusCode)422, """{"errors":{"configuration":["x2.ratio: too big"]}}""")) { BaseAddress = new("http://timing/") });

        var exception = await Assert.ThrowsAsync<ApiException>(() =>
            client.SendSystemTextJsonAsync<AgentConfigurationVersionDTO>(HttpMethod.Get, "api/x", null, CancellationToken.None));

        Assert.Equal(422, exception.StatusCode);
        Assert.Contains("too big", exception.Response);
    }

    private sealed class StubHandler(HttpStatusCode status, string response) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            if (request.Content is not null) Body = await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
