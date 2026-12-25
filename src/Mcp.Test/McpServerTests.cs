using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using VeloTime.Mcp;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Conditions.Client;
using VeloTime.Module.Conditions.Interface;

namespace VeloTime.Mcp.Test;

/// <summary>
/// The MCP server, phase 1 (docs/mcp-server-plan.md): personal access tokens with mcp:read only, read-only tools, the
/// caller's token forwarded to the rider reads and never to public reads, API refusals as tool errors, and no Export
/// (Strava) client anywhere.
/// </summary>
public sealed class McpServerTests : IClassFixture<McpServerTests.Factory>
{
    private static readonly Guid Rider = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Coached = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid Stranger = Guid.Parse("00000000-0000-0000-0000-0000000000a3");
    private readonly Factory factory;

    public McpServerTests(Factory factory) => this.factory = factory;

    private static string Token(Guid id) => PersonalTokenFormat.Format(id, "secret");

    private static readonly string McpToken = Token(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly string LiveToken = Token(Guid.Parse("22222222-2222-2222-2222-222222222222"));

    private async Task<McpClient> ConnectAsync(string? token, string path = "/")
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, path),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = token is null ? null : new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
        }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
    }

    private async Task<HttpStatusCode> PostToolsListAsync(string? token, string? forwardedFor = null, string path = "/")
    {
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } })
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await http.SendAsync(request, CancellationToken.None);
        return response.StatusCode;
    }

    [Fact]
    public async Task OnlyTokensWithMcpReadGetIn()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await PostToolsListAsync(null));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostToolsListAsync(Token(Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.Forbidden, await PostToolsListAsync(LiveToken));
    }

    [Fact]
    public async Task ATokenThatCannotBeCheckedIsUnavailableNotInvalid()
    {
        await using var down = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IPersonalTokenResolver, UnavailableTokenResolver>()));
        using var http = down.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", McpToken);
        using var response = await http.PostAsJsonAsync("/", new { }, CancellationToken.None);
        AssertUnavailable(response);

        // Without a token nothing was left unchecked: still 401.
        http.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/", new { }, CancellationToken.None)).StatusCode);
    }

    internal static void AssertUnavailable(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(PersonalTokenAuthentication.UnavailableRetryAfter, response.Headers.RetryAfter?.Delta);
        Assert.Empty(response.Headers.WwwAuthenticate);
    }

    [Fact]
    public async Task OneAddressSendingBadTokensIsThrottledBeforeSignIn()
    {
        // The gateway appends the client's address last; the per-address limit counts requests that never sign in.
        var bad = Token(Guid.NewGuid());
        for (var i = 0; i < McpClientAddressLimit.PermitsPerMinute; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, await PostToolsListAsync(bad, "198.51.100.1, 203.0.113.7"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostToolsListAsync(bad, "198.51.100.2, 203.0.113.7"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostToolsListAsync(bad, "203.0.113.8"));
    }

    [Fact]
    public async Task EveryToolIsReadOnly()
    {
        await using var client = await ConnectAsync(McpToken);
        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);
        Assert.Equal(
            ["get_activity", "get_best_results", "get_busy_hours", "get_conditions_profile", "get_current_conditions", "get_density_forecast", "get_facility",
             "get_hall_of_fame", "get_latest_results",
             "get_leaderboard", "get_live_session", "get_personal_bests", "get_progress", "get_results_vs_conditions", "get_session",
             "get_session_laps", "get_session_results", "get_sprint_drop_off", "list_facilities", "list_sessions",
             "list_statistics_items", "whoami"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, tool =>
        {
            Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint, tool.Name);
            Assert.False(tool.ProtocolTool.Annotations?.OpenWorldHint, tool.Name);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), tool.Name);
        });
    }

    [Fact]
    public async Task RiderToolsForwardTheCallersTokenAndDefaultToTheCaller()
    {
        await using var client = await ConnectAsync(McpToken);
        var result = await client.CallToolAsync("list_sessions", new Dictionary<string, object?>(),
            cancellationToken: CancellationToken.None);
        Assert.NotEqual(true, result.IsError);
        var call = Assert.Single(factory.Statistics.Calls, c => c.Path == $"/api/statistics/riders/{Rider:D}/riding-sessions");
        Assert.Equal($"Bearer {McpToken}", call.Authorization);
        Assert.Contains("\"sessions\"", Text(result));
    }

    [Fact]
    public async Task ApiRefusalsBecomeToolErrors()
    {
        await using var client = await ConnectAsync(McpToken);
        var result = await client.CallToolAsync("get_personal_bests", new Dictionary<string, object?> { ["riderId"] = Stranger },
            cancellationToken: CancellationToken.None);
        Assert.True(result.IsError);
        Assert.Contains("No access", Text(result));

        var coached = await client.CallToolAsync("get_personal_bests", new Dictionary<string, object?> { ["riderId"] = Coached },
            cancellationToken: CancellationToken.None);
        Assert.NotEqual(true, coached.IsError);
    }

    [Fact]
    public async Task PublicToolsSendNoToken()
    {
        await using var client = await ConnectAsync(McpToken);
        var facility = Guid.NewGuid();
        var result = await client.CallToolAsync("get_leaderboard", new Dictionary<string, object?> { ["facilityId"] = facility },
            cancellationToken: CancellationToken.None);
        Assert.True(result.IsError != true, Text(result));
        var call = Assert.Single(factory.Statistics.Calls, c => c.Path == $"/api/statistics/public/facilities/{facility:D}/leaderboard");
        Assert.Null(call.Authorization);
    }

    [Fact]
    public async Task PatternToolsReadInTheTracksTimeZone()
    {
        await using var client = await ConnectAsync(McpToken);
        var facility = Guid.NewGuid();
        var busy = await client.CallToolAsync("get_busy_hours", new Dictionary<string, object?> { ["facilityId"] = facility, ["weeks"] = 2 },
            cancellationToken: CancellationToken.None);
        Assert.True(busy.IsError != true, Text(busy));
        var call = Assert.Single(factory.Statistics.Calls, c => c.Path == $"/api/statistics/public/facilities/{facility:D}/busy-hours");
        Assert.Null(call.Authorization);
        // Fewer than four weeks is never asked for: single visits stay unreadable.
        Assert.Contains("weeks=4", call.Query);
        Assert.Contains("timeZone=Europe%2FStockholm", call.Query);
        Assert.Contains("\"ridersOnTrackNow\":3", Text(busy));

        var conditions = await client.CallToolAsync("get_conditions_profile", new Dictionary<string, object?> { ["facilityId"] = facility },
            cancellationToken: CancellationToken.None);
        Assert.True(conditions.IsError != true, Text(conditions));
        Assert.Contains("timeZone=Europe%2FStockholm", Assert.Single(factory.Statistics.Calls,
            c => c.Path == $"/api/statistics/public/facilities/{facility:D}/conditions-profile").Query);
    }

    [Fact]
    public async Task TheDensityForecastIsReadAsTheConditionsApiSendsIt()
    {
        await using var client = await ConnectAsync(null, McpServer.PublicPath);
        var result = await client.CallToolAsync("get_density_forecast", new Dictionary<string, object?> { ["facilityId"] = Guid.NewGuid() },
            cancellationToken: CancellationToken.None);
        Assert.True(result.IsError != true, Text(result));
        using var json = JsonDocument.Parse(Text(result));
        var forecast = json.RootElement.GetProperty("forecast");
        Assert.Equal("Indoor", forecast.GetProperty("environment").GetString());
        Assert.Equal(1.19, forecast.GetProperty("airDensityMean").GetDouble());
        Assert.Contains("MET Norway", forecast.GetProperty("attribution").GetProperty("text").GetString());
        Assert.Collection(forecast.GetProperty("hours").EnumerateArray(),
            hour =>
            {
                Assert.Equal("Typical", hour.GetProperty("temperatureSource").GetString());
                Assert.Equal(1.17, hour.GetProperty("airDensity").GetDouble());
                Assert.True(hour.GetProperty("airDensityEstimated").GetBoolean());
            },
            // A hall without typical values: no temperature, so no source and no density.
            hour => Assert.Equal(98_000, hour.GetProperty("pressure").GetDouble()));
    }

    [Fact]
    public async Task EnumsAreWrittenByNameAsTheApisSendThem()
    {
        await using var client = await ConnectAsync(null, McpServer.PublicPath);
        var result = await client.CallToolAsync("list_facilities", new Dictionary<string, object?>(), cancellationToken: CancellationToken.None);
        Assert.True(result.IsError != true, Text(result));
        using var json = JsonDocument.Parse(Text(result));
        var facility = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal("RoadCircuitCycling", facility.GetProperty("currentSport").GetString());
        Assert.Equal("Outdoor", facility.GetProperty("environment").GetString());
    }

    [Fact]
    public void TheConditionsClientUsesTheSharedContractTypes()
    {
        // A contract type missing from ExcludedTypeNames is generated again, without the contract's enum converters.
        var shared = typeof(FacilityConditionsDTO).Assembly.GetExportedTypes().Select(type => type.Name).ToHashSet();
        Assert.DoesNotContain(typeof(ConditionsClient).Assembly.GetExportedTypes(), type => shared.Contains(type.Name));
    }

    [Fact]
    public async Task ThePublicEndpointNeedsNoSignInAndHasOnlyTheTrackTools()
    {
        await using var client = await ConnectAsync(null, McpServer.PublicPath);
        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);
        Assert.Equal(
            ["get_activity", "get_best_results", "get_busy_hours", "get_conditions_profile", "get_current_conditions", "get_density_forecast",
             "get_facility", "get_hall_of_fame", "list_facilities", "list_statistics_items"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Contains("needs no sign-in", client.ServerInstructions);

        var facility = Guid.NewGuid();
        // Leaderboards and latest results need a sign-in, as on the website.
        foreach (var name in new[] { "get_leaderboard", "get_latest_results" })
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                var result = await client.CallToolAsync(name, new Dictionary<string, object?> { ["facilityId"] = facility }, cancellationToken: CancellationToken.None);
                if (result.IsError == true) throw new InvalidOperationException(Text(result));
            });
        Assert.DoesNotContain(factory.Statistics.Calls, c => c.Path.Contains($"/public/facilities/{facility:D}/"));

        // What it does read is marked as asked by a signed-out visitor, so Statistics limits the periods; signed-in reads are not.
        await using var signedIn = await ConnectAsync(McpToken);
        foreach (var (caller, marked) in new[] { (client, true), (signedIn, false) })
        {
            factory.Statistics.Outside.Clear();
            await caller.CallToolAsync("get_best_results", new Dictionary<string, object?> { ["facilityId"] = facility }, cancellationToken: CancellationToken.None);
            Assert.Equal([marked], factory.Statistics.Outside);
        }

        // A rider tool is unknown here, even by name, and nothing reaches the rider reads.
        var before = factory.Statistics.Calls.Count(c => c.Path.Contains("/riders/"));
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            var result = await client.CallToolAsync("list_sessions", new Dictionary<string, object?>(), cancellationToken: CancellationToken.None);
            if (result.IsError == true) throw new InvalidOperationException(Text(result));
        });
        Assert.Equal(before, factory.Statistics.Calls.Count(c => c.Path.Contains("/riders/")));

        // The signed-in endpoint is unchanged by the public one's per-request options.
        Assert.Equal(HttpStatusCode.Unauthorized, await PostToolsListAsync(null));
        await using var rider = await ConnectAsync(McpToken);
        Assert.Contains(await signedIn.ListToolsAsync(cancellationToken: CancellationToken.None), tool => tool.Name == "list_sessions");
    }

    [Fact]
    public async Task ThePublicEndpointLimitsEachAddress()
    {
        // 60 a minute per address (the address limit before it allows 120).
        for (var i = 0; i < 60; i++)
            Assert.Equal(HttpStatusCode.OK, await PostToolsListAsync(null, "198.51.100.9, 203.0.113.20", McpServer.PublicPath));
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostToolsListAsync(null, "203.0.113.20", McpServer.PublicPath));
        Assert.Equal(HttpStatusCode.OK, await PostToolsListAsync(null, "203.0.113.21", McpServer.PublicPath));
    }

    [Fact]
    public void NothingReachesTheExportModule()
    {
        // Strava's API agreement forbids AI use of Strava data: the server must not be able to call Export.
        var references = typeof(VeloTimeApis).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "");
        Assert.DoesNotContain(references, name => name.Contains("Export", StringComparison.OrdinalIgnoreCase));
    }

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    public sealed class Factory : WebApplicationFactory<Program>
    {
        public FakeStatistics Statistics { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.AddHttpClient(HttpAccessSnapshotSource.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeAccess());
                services.AddHttpClient(VeloTimeApis.StatisticsRider).ConfigurePrimaryHttpMessageHandler(() => Statistics);
                services.AddHttpClient(VeloTimeApis.StatisticsPublic).ConfigurePrimaryHttpMessageHandler(() => Statistics);
                services.AddHttpClient(VeloTimeApis.Facilities).ConfigurePrimaryHttpMessageHandler(() => new FakeFacilities());
                services.AddHttpClient(VeloTimeApis.Conditions).ConfigurePrimaryHttpMessageHandler(() => new FakeConditions());
            });
        }
    }

    /// <summary>Access answering token lookups: one token with mcp:read, one with live:read only.</summary>
    private sealed class FakeAccess : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization?.Parameter;
            PersonalTokenIdentityDTO? identity = request.RequestUri?.AbsolutePath == AccessRoutes.MyPersonalToken
                ? token == McpToken ? Identity(McpToken, PersonalTokenScopes.McpRead)
                : token == LiveToken ? Identity(LiveToken, PersonalTokenScopes.LiveRead)
                : null
                : null;
            return Task.FromResult(identity is null
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(identity) });
        }

        private static PersonalTokenIdentityDTO Identity(string token, string scope)
        {
            PersonalTokenFormat.TryParse(token, out var id, out _);
            return new PersonalTokenIdentityDTO(id, Rider, [scope], null);
        }
    }

    /// <summary>Access cannot be asked about any token.</summary>
    internal sealed class UnavailableTokenResolver : IPersonalTokenResolver
    {
        public Task<PersonalTokenIdentityDTO?> ResolveAsync(string token, CancellationToken cancellationToken) =>
            throw new PersonalTokenUnavailableException("Access unreachable.");
    }

    /// <summary>Facilities: every facility is an outdoor road circuit in Stockholm's time zone.</summary>
    private sealed class FakeFacilities : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var facility = new { id = Guid.NewGuid(), name = "Track", timeZone = "Europe/Stockholm", currentSport = "RoadCircuitCycling", environment = "Outdoor" };
            object body = request.RequestUri!.AbsolutePath.EndsWith("/facility", StringComparison.Ordinal) ? new[] { facility } : facility;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    /// <summary>Conditions: a forecast for an indoor track, serialized from the contract as the API does.</summary>
    private sealed class FakeConditions : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var hour = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new FacilityConditionsForecastDTO
                {
                    FacilityId = Guid.NewGuid(),
                    Environment = ConditionsEnvironment.Indoor,
                    UpdatedAt = hour,
                    AirDensityMean = 1.19,
                    Hours =
                    [
                        new() { Time = hour, Pressure = 99_000, Temperature = 294.15, RelativeHumidity = 0.33,
                            TemperatureSource = ConditionsSourceKind.Typical, AirDensity = 1.17, AirDensityEstimated = true },
                        new() { Time = hour.AddHours(1), Pressure = 98_000 },
                    ],
                })
            });
        }
    }

    /// <summary>Statistics: records every call; answers 403 for riders who did not invite the caller.</summary>
    public sealed class FakeStatistics : HttpMessageHandler
    {
        public ConcurrentBag<(string Path, string? Authorization, string Query)> Calls { get; } = [];
        /// <summary>Whether each request said it was made for a signed-out visitor.</summary>
        public ConcurrentBag<bool> Outside { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Outside.Add(request.Headers.Contains("X-VeloTime-Outside"));
            Calls.Add((path, request.Headers.Authorization?.ToString(), request.RequestUri.Query));
            if (path.Contains(Stranger.ToString("D"), StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            object body = path switch
            {
                _ when path.EndsWith("/riding-sessions", StringComparison.Ordinal) => new { sessions = Array.Empty<object>(), nextOffset = (int?)null },
                _ when path.EndsWith("/personal-bests", StringComparison.Ordinal) => new { bests = Array.Empty<object>(), lapCount = 0, lapDistanceMetres = 250.0 },
                _ when path.EndsWith("/leaderboard", StringComparison.Ordinal) => new { rows = Array.Empty<object>() },
                _ when path.EndsWith("/busy-hours", StringComparison.Ordinal) => new { facilityId = Guid.Empty, timeZone = "Europe/Stockholm", weeks = 4,
                    from = DateTimeOffset.UtcNow, to = DateTimeOffset.UtcNow, hours = Array.Empty<object>() },
                _ when path.EndsWith("/conditions-profile", StringComparison.Ordinal) => new { facilityId = Guid.Empty, timeZone = "Europe/Stockholm",
                    from = DateTimeOffset.UtcNow, to = DateTimeOffset.UtcNow, environment = (string?)null, hours = 0, estimated = false,
                    meanAirDensity = (double?)null, lowestAirDensity = (double?)null, highestAirDensity = (double?)null,
                    shareBelowRecentMean = (double?)null, attribution = (object?)null, byWeekdayHour = Array.Empty<object>(),
                    byMonth = Array.Empty<object>(), fastestDays = Array.Empty<object>() },
                _ when path.EndsWith("/activity", StringComparison.Ordinal) => new { sessions = 4, riders = 3, activeNow = 3, distanceMetres = 1000.0, activeWindow = "00:02:00", asOfUtc = DateTimeOffset.UtcNow },
                _ => new { },
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
