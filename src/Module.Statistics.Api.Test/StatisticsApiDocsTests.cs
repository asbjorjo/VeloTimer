using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace VeloTime.Module.Statistics.Api.Test;

public sealed class StatisticsApiDocsTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Docs_AreServedUnderTheApiPrefixWithBearerAuthAndNoServers()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");

        using var document = JsonDocument.Parse(await client.GetStringAsync(StatisticsOpenApi.DocumentPath));
        Assert.False(document.RootElement.TryGetProperty("servers", out _));
        Assert.Equal("bearer", document.RootElement.GetProperty("components").GetProperty("securitySchemes")
            .GetProperty("Bearer").GetProperty("scheme").GetString());
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/statistics/me/sessions").GetProperty("get").TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/api/statistics/hall-of-fame").GetProperty("get").TryGetProperty("security", out _));

        var ui = await client.GetAsync($"/{StatisticsOpenApi.SwaggerUiPrefix}/index.html");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
    }

    [Fact]
    public async Task Docs_AreOffWhenDisabled()
    {
        using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("OpenApi:Enabled", "false"));
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(StatisticsOpenApi.DocumentPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/{StatisticsOpenApi.SwaggerUiPrefix}/index.html")).StatusCode);
    }
}
