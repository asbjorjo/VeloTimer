using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace VeloTime.Module.Facilities.Api.Test;

/// <summary>The API docs for app developers live under /api/facilities and follow OpenApi:Enabled.</summary>
public sealed class FacilitiesApiDocsTests(FacilitiesApiFactory factory) : IClassFixture<FacilitiesApiFactory>
{
    [Fact]
    public async Task Docs_AreServedUnderTheApiPrefixWithBearerAuthAndNoServers()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");

        using var document = JsonDocument.Parse(await client.GetStringAsync(FacilitiesOpenApi.DocumentPath));
        Assert.False(document.RootElement.TryGetProperty("servers", out _));
        Assert.Equal("bearer", document.RootElement.GetProperty("components").GetProperty("securitySchemes")
            .GetProperty("Bearer").GetProperty("scheme").GetString());
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/facilities/facility").GetProperty("post").TryGetProperty("security", out _));
        var list = paths.GetProperty("/api/facilities/facility").GetProperty("get");
        Assert.False(list.TryGetProperty("security", out _));
        Assert.Contains(list.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "feature");

        var ui = await client.GetAsync($"/{FacilitiesOpenApi.SwaggerUiPrefix}/index.html");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
    }

    [Fact]
    public async Task Docs_AreOffWhenDisabled()
    {
        using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("OpenApi:Enabled", "false"));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Anonymous", "1");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(FacilitiesOpenApi.DocumentPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/{FacilitiesOpenApi.SwaggerUiPrefix}/index.html")).StatusCode);
    }
}
