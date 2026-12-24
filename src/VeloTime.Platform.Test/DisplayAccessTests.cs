using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud;
using VeloTime.WebUI.Mud.Displays;

namespace VeloTime.Platform.Test;

/// <summary>Who may open info screens: address parsing, and the WebUI's check in front of every screen route.</summary>
public sealed class DisplayAccessTests
{
    private const string Key = "abcdefghjk", Inside = "203.0.113.7", Outside = "198.51.100.9";
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 18, 30, 0, TimeSpan.Zero);
    private static readonly DisplayAccessRuleDTO ByAddress = new([Inside, "2001:db8:1::/48"], null);
    private static readonly DisplayAccessRuleDTO ByKey = new([], DisplayNetworks.Hash(Key));

    [Theory]
    [InlineData(" 203.0.113.7 ", "203.0.113.7")]
    [InlineData("203.0.113.7/32", "203.0.113.7")]
    [InlineData("203.0.113.200/28", "203.0.113.192/28")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:DB8:1:2::5/48", "2001:db8:1::/48")]
    public void Networks_AreNormalised(string text, string expected)
    {
        Assert.Equal([expected], DisplayNetworks.Normalize([text, "", text], out var errors));
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("sola", DisplayRules.Invalid)]
    [InlineData("203.0.113", DisplayRules.Invalid)]
    [InlineData("203.0.113.7/33", DisplayRules.Invalid)]
    [InlineData("203.0.113.7/-1", DisplayRules.Invalid)]
    [InlineData("203.0.113.7/24/2", DisplayRules.Invalid)]
    [InlineData("192.168.1.20", DisplayNetworks.Private)]
    [InlineData("100.70.0.1", DisplayNetworks.Private)]
    [InlineData("fd00::1", DisplayNetworks.Private)]
    [InlineData("0.0.0.0/0", DisplayNetworks.TooWide)]
    [InlineData("::/0", DisplayNetworks.TooWide)]
    public void Networks_ThatCannotWorkAreRefused(string text, string code)
    {
        DisplayNetworks.Normalize([Inside, text], out var errors);
        Assert.Equal([code], errors["networks[1]"]);
    }

    [Fact]
    public void Allows_AnAddressOrTheKey()
    {
        Assert.True(DisplayAccessRules.Allows(new([], null), null, null));
        Assert.True(DisplayAccessRules.Allows(ByAddress, IPAddress.Parse("::ffff:203.0.113.7"), null));
        Assert.True(DisplayAccessRules.Allows(ByAddress, IPAddress.Parse("2001:db8:1:99::1"), null));
        Assert.False(DisplayAccessRules.Allows(ByAddress, IPAddress.Parse(Outside), Key));
        Assert.False(DisplayAccessRules.Allows(ByAddress, null, null));
        Assert.True(DisplayAccessRules.Allows(ByKey, IPAddress.Parse(Outside), Key));
        Assert.False(DisplayAccessRules.Allows(ByKey, IPAddress.Parse(Outside), "abcdefghjm"));
        Assert.False(DisplayAccessRules.Allows(ByKey, IPAddress.Parse(Outside), null));
        Assert.True(DisplayAccessRules.Allows(ByKey with { Networks = [Inside] }, IPAddress.Parse(Inside), null));
        Assert.True(DisplayNetworks.IsKey(DisplayNetworks.CreateKey()));
    }

    /// <summary>The output cache stores one copy for every viewer: a refused viewer must not get it.</summary>
    [Theory]
    [InlineData("/d/sample")]
    [InlineData("/d/sample/b")]
    [InlineData("/d/sample/b/1")]
    [InlineData("/bff/displays/sample/content")]
    [InlineData("/bff/displays/sample/frame?page=0")]
    public async Task EveryScreenRoute_RefusesOtherNetworksEvenWhenTheResponseIsCached(string path)
    {
        var (app, api) = await DisplayScreenTests.App(outputCache: true, access: true);
        await using var _ = app;
        api.Access = _ => ByAddress;

        Assert.Equal(200, (await Get(app, path, Inside)).Status);
        Assert.Equal(200, (await Get(app, path, Inside)).Status);
        var refused = await Get(app, path, Outside);
        Assert.Equal(403, refused.Status);
        Assert.DoesNotContain("Sola Arena", refused.Body);
        Assert.Equal("no-store", refused.Headers.CacheControl);
        if (path.StartsWith("/bff", StringComparison.Ordinal))
            Assert.Equal(DisplayErrorCodes.Restricted, JsonDocument.Parse(refused.Body).RootElement.GetProperty("code").GetString());
        else
        {
            Assert.Equal("1", refused.Headers["X-VeloTime-Display"]);
            Assert.Contains($"<strong>{Outside}</strong>", refused.Body);
            Assert.Contains(path == "/d/sample" ? "content=\"60\"" : "content=\"60;url=/d/sample/b\"", refused.Body);
        }
        Assert.Equal(200, (await Get(app, path, Inside)).Status);

        // Routes ignore letter case; the stored copy must not answer for an address no rule was checked for.
        foreach (var other in new[] { path.Replace("sample", "SAMPLE"), path.ToUpperInvariant().Replace("?PAGE", "?page") })
            Assert.Equal(404, (await Get(app, other, Outside)).Status);
        if (path.StartsWith("/d", StringComparison.Ordinal))
            Assert.Equal(403, (await Get(app, path.Replace("/d/", "/D/"), Outside)).Status);
    }

    /// <summary>The gateway appends the visitor's address; entries before it are the visitor's own claims.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForwardedAddress_IsTheOneTheGatewayAppended(bool enabledByHost)
    {
        // As Program.cs and the chart's ASPNETCORE_FORWARDEDHEADERS_ENABLED set it up.
        var builder = WebApplication.CreateBuilder(enabledByHost ? ["--FORWARDEDHEADERS_ENABLED=true"] : []);
        builder.WebHost.UseTestServer();
        builder.Services.Configure<ForwardedHeadersOptions>(options => options.ForwardedHeaders =
            Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto);
        await using var app = builder.Build();
        app.UseForwardedHeadersOnce();
        app.Run(http => http.Response.WriteAsync(http.Connection.RemoteIpAddress!.ToString()));
        await app.StartAsync();
        var context = await app.GetTestServer().SendAsync(http =>
        {
            http.Request.Headers["X-Forwarded-For"] = $"{Inside}, {Outside}";
            // The gateway; without the variable only loopback is a trusted proxy.
            http.Connection.RemoteIpAddress = enabledByHost ? IPAddress.Parse("10.0.0.5") : IPAddress.Loopback;
        });
        Assert.Equal(Outside, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Theory]
    [InlineData(Inside, Inside)]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    public void OwnNetwork_CoversChangingIPv6Addresses(string address, string expected) =>
        Assert.Equal(expected, DisplayNetworks.OwnNetwork(address));

    [Fact]
    public async Task SecretLink_OpensTheScreenAndIsCarriedOn()
    {
        var (app, api) = await DisplayScreenTests.App(outputCache: true, access: true);
        await using var _ = app;
        api.Access = _ => ByKey;

        Assert.Equal(403, (await Get(app, "/d/sample", Outside)).Status);
        Assert.Equal(403, (await Get(app, "/d/sample?k=abcdefghjm", Outside)).Status);
        var screen = await Get(app, $"/d/sample?k={Key}", Outside);
        Assert.Equal(200, screen.Status);
        Assert.Contains($"data-key=\"{Key}\"", screen.Body);
        Assert.Equal("no-referrer", screen.Headers["Referrer-Policy"]);
        Assert.Equal(200, (await Get(app, $"/bff/displays/sample/frame?page=1&k={Key}", Outside)).Status);
        Assert.Contains($"url=/d/sample/b/1?k={Key}", (await Get(app, $"/d/sample/b?k={Key}", Outside)).Body);
        // The earlier addresses keep the query, so an old link with the key added works.
        Assert.Equal($"/d/sample?k={Key}", (await Get(app, $"/display/sample?k={Key}", Outside)).Headers.Location);
    }

    [Fact]
    public async Task OpenScreens_AndDisplaysReleasesWithoutTheRule_StayOpen()
    {
        var (app, api) = await DisplayScreenTests.App(access: true);
        await using var _ = app;
        Assert.Equal(200, (await Get(app, "/d/sample", Outside)).Status);
        Assert.Equal(404, (await Get(app, "/d/unknown", Outside)).Status);
        api.Access = _ => new([], null);
        var screen = await Get(app, "/d/sample?k=%22%3E%3Cscript%3E", Outside);
        Assert.Equal(200, screen.Status);
        Assert.DoesNotContain("data-key", screen.Body);
    }

    [Fact]
    public async Task Outage_KeepsTheLastRuleAndNeverOpensAnUnknownOne()
    {
        var time = new Clock { Now = Now };
        var (app, api) = await DisplayScreenTests.App(access: true, configure: services =>
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<TimeProvider>(services, time));
        await using var _ = app;
        api.Access = _ => ByAddress;
        Assert.Equal(200, (await Get(app, "/d/sample", Inside)).Status);

        api.Override = _ => throw new HttpRequestException("Displays is down.");
        time.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(200, (await Get(app, "/d/sample", Inside)).Status);
        Assert.Equal(403, (await Get(app, "/d/sample", Outside)).Status);
        var unknown = await Get(app, "/d/sample-dark", Inside);
        Assert.Equal(503, unknown.Status);
        Assert.Equal("1", unknown.Headers["X-VeloTime-Display"]);
        Assert.Equal(503, (await Get(app, "/bff/displays/sample-dark/frame", Inside)).Status);

        // Back again: a rule changed meanwhile applies once the kept one is no longer fresh.
        api.Override = null;
        api.Access = _ => new([Outside], null);
        time.Now += DisplayAccessRules.Freshness;
        Assert.Equal(403, (await Get(app, "/d/sample", Inside)).Status);
        Assert.Equal(200, (await Get(app, "/d/sample", Outside)).Status);
    }

    private static async Task<(int Status, string Body, IHeaderDictionary Headers)> Get(WebApplication app, string path, string address)
    {
        var parts = path.Split('?');
        var context = await app.GetTestServer().SendAsync(http =>
        {
            http.Request.Method = "GET";
            http.Request.Path = parts[0];
            if (parts.Length > 1) http.Request.QueryString = new("?" + parts[1]);
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        });
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync(), context.Response.Headers);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
