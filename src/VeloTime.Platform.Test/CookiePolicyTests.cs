using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.WebUI.Mud.Client.Privacy;
using VeloTime.WebUI.Mud.Localization;
using VeloTime.WebUI.Mud.Notifications;
using VeloTime.WebUI.Mud.Privacy;

namespace VeloTime.Platform.Test;

public sealed partial class CookiePolicyTests
{
    [Fact]
    public void Register_ListsEveryCookieTheWebUiWrites()
    {
        string[] written =
        [
            CookieAuthenticationDefaults.CookiePrefix + CookieAuthenticationDefaults.AuthenticationScheme,
            ".AspNetCore.Correlation.abc",
            ".AspNetCore.OpenIdConnect.Nonce.abc",
            ".AspNetCore.Antiforgery.abc",
            CultureResolver.AnonymousPreferenceCookie,
            HiddenNoticeCookies.Name,
            CookieRegister.ConsentCookie,
            .. ThemeScriptCookies()
        ];

        foreach (var name in written)
            Assert.True(CookieRegister.Find(name) is not null, $"Cookie '{name}' is written but missing from CookieRegister.");
    }

    [Fact]
    public void Register_ClassifiesTodaysCookies_AsNeedingNoConsent()
    {
        Assert.Empty(CookieRegister.Optional);
        // A preference is exempt only while it ends with the browser session.
        Assert.All(CookieRegister.All.Where(cookie => cookie.Category == CookieCategory.Preference), cookie => Assert.Null(cookie.Lifetime));
        Assert.Equal(CookieCategory.Necessary, CookieRegister.Find(CookieRegister.ConsentCookie)!.Category);
    }

    [Fact]
    public void ThemeScript_WritesSessionCookiesOnly()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "theme.js"));
        Assert.DoesNotContain("max-age", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires", script, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("nb-NO", "velotime.language=nb-NO; path=/; samesite=lax; httponly")]
    [InlineData("nonsense", null)]
    [InlineData(null, null)]
    public void LanguageCookie_IsRenewedAsASessionCookie(string? stored, string? expected)
    {
        var http = new DefaultHttpContext();
        if (stored is not null) http.Request.Headers.Cookie = $"{CultureResolver.AnonymousPreferenceCookie}={stored}";

        CultureResolver.RenewAnonymousPreference(http);

        Assert.Equal(expected, http.Response.Headers.SetCookie.SingleOrDefault());
    }

    [Fact]
    public void Register_HasVisitorTextForEveryCookie()
    {
        foreach (var file in new[] { "SharedResource.resx", "SharedResource.nb-NO.resx" })
        {
            var keys = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Resources", file))
                .Root!.Elements("data").Select(data => (string)data.Attribute("name")!).ToHashSet();
            foreach (var cookie in CookieRegister.All)
                Assert.True(keys.Contains(cookie.PurposeKey), $"{file} lacks '{cookie.PurposeKey}' for {cookie.Name}.");
            // The Privacy page labels each category and lifetime.
            foreach (var category in Enum.GetNames<CookieCategory>())
                Assert.Contains($"CookieCategory{category}", keys);
            foreach (var key in new[] { "CookieLifetimeSession", "CookieLifetimeDays", "CookieLifetimeHours", "CookieLifetimeMinutes" })
                Assert.Contains(key, keys);
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(CookieRegister.ConsentDeclined, false)]
    [InlineData(CookieRegister.ConsentGranted, true)]
    public async Task Policy_DropsNonEssentialCookiesUntilConsent(string? consent, bool expectOptional)
    {
        await using var app = await CreateApp(enabled: false);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/write");
        if (consent is not null) request.Headers.Add("Cookie", $"{CookieRegister.ConsentCookie}={consent}");

        using var response = await client.SendAsync(request);

        var cookies = SetCookies(response);
        Assert.Contains(cookies, value => value.StartsWith("essential=1", StringComparison.Ordinal));
        Assert.Contains(cookies, value => value.StartsWith(HiddenNoticeCookies.Name + "=", StringComparison.Ordinal));
        Assert.Equal(expectOptional, cookies.Any(value => value.StartsWith("optional=1", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Policy_KeepsTheSignInAndAntiforgeryCookies()
    {
        await using var app = await CreateApp(enabled: false);
        using var client = app.GetTestClient();

        var signIn = SetCookies(await client.GetAsync("/signin"));
        var antiforgery = SetCookies(await client.GetAsync("/api/antiforgery"));

        Assert.Contains(signIn, value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal));
        Assert.Contains(antiforgery, value => value.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));
    }

    internal static async Task<WebApplication> CreateApp(bool enabled)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Configuration[$"{CookieConsentOptions.Section}:{nameof(CookieConsentOptions.Enabled)}"] = enabled ? "true" : "false";
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options => options.Cookie.IsEssential = true);
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.IsEssential = true;
        });
        builder.AddVeloTimeCookiePolicy();
        var app = builder.Build();
        app.UseCookiePolicy();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapGet("/write", (HttpContext http) =>
        {
            http.Response.Cookies.Append("essential", "1", new CookieOptions { IsEssential = true, Secure = true });
            http.Response.Cookies.Append("optional", "1", new CookieOptions { Secure = true });
            HiddenNoticeCookies.Write(http, new Dictionary<Guid, HiddenNoticeCookies.Entry>
            {
                [Guid.NewGuid()] = new(Guid.NewGuid(), VeloTime.Module.Notifications.Interface.NotificationHideOption.Good, DateTimeOffset.UtcNow)
            });
            return Results.NoContent();
        });
        app.MapGet("/signin", async (HttpContext http) =>
        {
            var identity = new System.Security.Claims.ClaimsIdentity([new("sub", "test")], CookieAuthenticationDefaults.AuthenticationScheme);
            await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignInAsync(http,
                CookieAuthenticationDefaults.AuthenticationScheme, new(identity));
            return Results.NoContent();
        });
        app.MapGet("/api/antiforgery", (HttpContext http, IAntiforgery antiforgery) =>
            Results.Ok(antiforgery.GetAndStoreTokens(http).RequestToken));
        app.MapCookieConsentEndpoints();
        await app.StartAsync();
        return app;
    }

    internal static IReadOnlyList<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];

    private static IEnumerable<string> ThemeScriptCookies()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "theme.js"));
        var names = CookieConstant().Matches(script).Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(2, names.Count);
        return names;
    }

    [GeneratedRegex("const \\w+Cookie = \"([^\"]+)\"")]
    private static partial Regex CookieConstant();
}

public sealed class CookieConsentEndpointTests
{
    [Fact]
    public async Task Disabled_EndpointIsNotFound_AndWritesNothing()
    {
        await using var app = await CookiePolicyTests.CreateApp(enabled: false);
        using var client = await AntiforgeryClient(app);

        using var response = await client.PostAsJsonAsync("/consent", new CookieConsentChoice(true));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(CookiePolicyTests.SetCookies(response), value => value.StartsWith(CookieRegister.ConsentCookie, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Choice_RequiresAntiforgery()
    {
        await using var app = await CookiePolicyTests.CreateApp(enabled: true);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync("/consent", new CookieConsentChoice(true));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(true, CookieRegister.ConsentGranted)]
    [InlineData(false, CookieRegister.ConsentDeclined)]
    public async Task Choice_IsRememberedForAYear(bool allow, string expected)
    {
        await using var app = await CookiePolicyTests.CreateApp(enabled: true);
        using var client = await AntiforgeryClient(app);

        using var response = await client.PostAsJsonAsync("/consent", new CookieConsentChoice(allow));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var snapshot = await response.Content.ReadFromJsonAsync<CookieConsentSnapshot>();
        Assert.Equal(new CookieConsentSnapshot(true, true, allow), snapshot);
        var cookie = Assert.Single(CookiePolicyTests.SetCookies(response),
            value => value.StartsWith(CookieRegister.ConsentCookie + "=", StringComparison.Ordinal));
        Assert.StartsWith($"{CookieRegister.ConsentCookie}={expected};", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.True(cookie.Contains("max-age=31536000", StringComparison.OrdinalIgnoreCase)
            || cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase), cookie);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(CookieRegister.ConsentDeclined, true, false)]
    [InlineData(CookieRegister.ConsentGranted, true, true)]
    public void Snapshot_ReadsTheConsentCookie(string? value, bool chosen, bool granted)
    {
        var http = new DefaultHttpContext();
        if (value is not null) http.Request.Headers.Cookie = $"{CookieRegister.ConsentCookie}={value}";

        var snapshot = CookieConsentHosting.Snapshot(http, new CookieConsentOptions { Enabled = true });

        Assert.Equal(new CookieConsentSnapshot(true, chosen, granted), snapshot);
        Assert.Equal(!chosen, snapshot.ShouldAsk);
        Assert.False((snapshot with { Enabled = false }).ShouldAsk);
    }

    private static async Task<HttpClient> AntiforgeryClient(WebApplication app)
    {
        var client = app.GetTestClient();
        using var tokenResponse = await client.GetAsync("/api/antiforgery");
        var token = await tokenResponse.Content.ReadFromJsonAsync<string>();
        var cookie = CookiePolicyTests.SetCookies(tokenResponse).First(value => value.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));
        client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        return client;
    }
}
