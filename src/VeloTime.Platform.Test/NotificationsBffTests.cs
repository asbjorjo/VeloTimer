using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Endpoints;
using VeloTime.WebUI.Mud.Notifications;
using VeloTime.Module.Common;
using VeloTime.TestSupport;

namespace VeloTime.Platform.Test;

public sealed class NotificationsBffTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid First = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid Second = Guid.Parse("20000000-0000-0000-0000-000000000002");

    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow.AddHours(-1);

    private static NotificationDTO Notice(Guid id, NotificationSeverity severity = NotificationSeverity.Info, NotificationHideDTO? hide = null) =>
        new(id, 1, new(new("Title", "Body"), new("Tittel", "Tekst")), severity, Started, null, hide);

    private static ActiveNotificationsDTO List(params NotificationDTO[] items) => new(DateTimeOffset.UtcNow, null, items);

    [Fact]
    public void GeneratedNotificationsClientHasNoIdentitySessionOrHeaderArguments()
    {
        var clientMethods = typeof(INotificationsClient).GetMethods();

        Assert.NotEmpty(clientMethods);
        Assert.DoesNotContain(clientMethods.SelectMany(method => method.GetParameters()), parameter =>
            parameter.Name?.Contains("header", StringComparison.OrdinalIgnoreCase) == true ||
            parameter.Name?.Contains("identity", StringComparison.OrdinalIgnoreCase) == true ||
            parameter.Name?.Contains("session", StringComparison.OrdinalIgnoreCase) == true ||
            parameter.Name?.Equals("sid", StringComparison.OrdinalIgnoreCase) == true);
        AssertSignature("HideNotificationAsync", "id", "body", "cancellationToken");
        AssertSignature("UnhideNotificationAsync", "id", "cancellationToken");
        AssertSignature("GetActiveNotificationsAsync", "facilityId", "cancellationToken");

        void AssertSignature(string methodName, params string[] expected) =>
            Assert.Contains(clientMethods.Where(method => method.Name == methodName),
                method => method.GetParameters().Select(parameter => parameter.Name).SequenceEqual(expected));
    }

    [Fact]
    public async Task AnonymousReadMergesAndPrunesBrowserHidesAndAnswersNotModified()
    {
        var anonymous = new StubHandler(() => List(Notice(First), Notice(Second)));
        await using var app = await App(MustNotCall(), anonymous);
        var browser = new Browser(app.GetTestClient());
        var stale = Guid.NewGuid();
        var hiddenAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        browser.Cookies[HiddenNoticeCookies.Name] = HiddenNoticeCookies.Format(
            [new(First, NotificationHideOption.Good, hiddenAt), new(stale, NotificationHideOption.Good, hiddenAt)]);

        using var response = await browser.Send(HttpMethod.Get, "/api/notifications/active");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var list = (await response.Content.ReadFromJsonAsync<ActiveNotificationsDTO>(Json))!;
        Assert.Equal(NotificationHideOption.Good, list.Items.Single(n => n.Id == First).Hide!.Option);
        Assert.Null(list.Items.Single(n => n.Id == Second).Hide);
        var kept = HiddenNoticeCookies.Parse(browser.Cookies[HiddenNoticeCookies.Name]).ToList();
        Assert.Equal(First, Assert.Single(kept).Id);
        var etag = response.Headers.ETag!.ToString();

        using var unchanged = await browser.Send(HttpMethod.Get, "/api/notifications/active", ifNoneMatch: etag);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.Equal(2, anonymous.Calls);
    }

    [Fact]
    public async Task BugReports_AreSentWhenSignedIn_AndReadByPlatformAdminsOnly()
    {
        var api = PlatformServiceTests.TestProxy.Create<INotificationsClient>((method, _) => method.Name switch
        {
            nameof(INotificationsClient.CreateBugReportAsync) => (object?)null,
            nameof(INotificationsClient.ListBugReportsAsync) => new List<BugReportDTO> { FakeBugReportService.Sample },
            _ => throw new InvalidOperationException(method.Name)
        });
        await using var app = await App(api, new StubHandler(() => List()));
        var report = new CreateBugReportRequest(Guid.NewGuid(), "Team pursuit", "https://veloti.me/me/teams", "1", "en", "Wrong");

        var rider = new Browser(app.GetTestClient());
        using (var anonymous = await rider.Send(HttpMethod.Post, "/api/bug-reports", report)) Assert.NotEqual(HttpStatusCode.NoContent, anonymous.StatusCode);
        await rider.SignIn(admin: false);
        await rider.Antiforgery();
        using (var sent = await rider.Send(HttpMethod.Post, "/api/bug-reports", report)) Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);
        using (var refused = await rider.Send(HttpMethod.Get, "/api/admin/bug-reports")) Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);

        var admin = new Browser(app.GetTestClient());
        await admin.SignIn(admin: true);
        using var list = await admin.Send(HttpMethod.Get, "/api/admin/bug-reports?handled=false");
        Assert.Equal(FakeBugReportService.Sample, Assert.Single((await list.Content.ReadFromJsonAsync<List<BugReportDTO>>(Json))!));
    }

    [Fact]
    public async Task TooManyBugReports_IsNotTriedAgain()
    {
        var api = new TooManyRequestsHandler();
        var services = new ServiceCollection();
        services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        services.AddHttpClient("notifications").TakeTooManyRequestsAsAnswer().ConfigurePrimaryHttpMessageHandler(() => api);
        await using var provider = services.BuildServiceProvider();

        using var response = await provider.GetRequiredService<IHttpClientFactory>().CreateClient("notifications").PostAsync("https://api.invalid/", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public async Task AnExpiredSignInSilentlyReadsTheAnonymousList()
    {
        var anonymous = new StubHandler(() => List(Notice(First)));
        await using var app = await App(MustNotCall(), anonymous);
        var browser = new Browser(app.GetTestClient());
        browser.Cookies[".AspNetCore.Cookies"] = "invalid";

        using var response = await browser.Send(HttpMethod.Get, "/api/notifications/active");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, anonymous.Calls);
    }

    [Fact]
    public async Task ARejectedUserTokenFallsBackToTheAnonymousList()
    {
        var user = PlatformServiceTests.TestProxy.Create<INotificationsClient>((_, _) =>
            throw new ApiException("expired", 401, "", new Dictionary<string, IEnumerable<string>>(), null));
        var anonymous = new StubHandler(() => List(Notice(First)));
        await using var app = await App(user, anonymous);
        var browser = new Browser(app.GetTestClient());
        await browser.SignIn(admin: false);

        using var response = await browser.Send(HttpMethod.Get, "/api/notifications/active");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(((PlatformServiceTests.TestProxy)(object)user).Calls);
        Assert.Equal(1, anonymous.Calls);
    }

    [Fact]
    public async Task AnonymousHidesGoToCookiesAndNeedTheAntiforgeryToken()
    {
        await using var app = await App(MustNotCall(), new StubHandler(() => List()));
        var browser = new Browser(app.GetTestClient());

        using (var refused = await browser.Send(HttpMethod.Put, $"/api/notifications/{First}/hide", new HideNotificationRequest(NotificationHideOption.Good)))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        await browser.Antiforgery();
        using (var good = await browser.Send(HttpMethod.Put, $"/api/notifications/{First}/hide", new HideNotificationRequest(NotificationHideOption.Good)))
        {
            Assert.Equal(HttpStatusCode.NoContent, good.StatusCode);
            var cookie = Assert.Single(good.Headers.GetValues("Set-Cookie"), value => value.StartsWith(HiddenNoticeCookies.Name + "="));
            Assert.DoesNotContain("max-age", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("expires", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        }
        using (var session = await browser.Send(HttpMethod.Put, $"/api/notifications/{Second}/hide", new HideNotificationRequest(NotificationHideOption.Session)))
        {
            var cookie = Assert.Single(session.Headers.GetValues("Set-Cookie"), value => value.StartsWith(HiddenNoticeCookies.Name + "="));
            Assert.DoesNotContain("max-age", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("expires", cookie, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equivalent(new[] { (First, NotificationHideOption.Good), (Second, NotificationHideOption.Session) },
            HiddenNoticeCookies.Parse(browser.Cookies[HiddenNoticeCookies.Name]).Select(e => (e.Id, e.Option)), strict: true);

        using (var shown = await browser.Send(HttpMethod.Delete, $"/api/notifications/{First}/hide"))
            Assert.Equal(HttpStatusCode.NoContent, shown.StatusCode);
        Assert.Equal(Second, Assert.Single(HiddenNoticeCookies.Parse(browser.Cookies[HiddenNoticeCookies.Name])).Id);
    }

    [Fact]
    public async Task SignedInHidesForGoodOrADayGoToTheApiAndSessionHidesToACookie()
    {
        var calls = new List<string>();
        var user = PlatformServiceTests.TestProxy.Create<INotificationsClient>((method, args) =>
        {
            calls.Add(method.Name switch
            {
                nameof(INotificationsClient.HideNotificationAsync) => $"hide {args[0]} {((HideNotificationRequest)args[1]!).For}",
                nameof(INotificationsClient.UnhideNotificationAsync) => $"unhide {args[0]}",
                _ => throw new NotSupportedException(method.Name)
            });
            return null;
        });
        await using var app = await App(user, new StubHandler(() => List()));
        var browser = new Browser(app.GetTestClient());
        await browser.SignIn(admin: false);
        await browser.Antiforgery();

        using (await browser.Send(HttpMethod.Put, $"/api/notifications/{First}/hide", new HideNotificationRequest(NotificationHideOption.Day))) { }
        using (await browser.Send(HttpMethod.Put, $"/api/notifications/{Second}/hide", new HideNotificationRequest(NotificationHideOption.Session))) { }
        using (await browser.Send(HttpMethod.Delete, $"/api/notifications/{Second}/hide")) { }

        Assert.Equal([$"hide {First} Day", $"unhide {Second}"], calls);
        Assert.False(browser.Cookies.ContainsKey(HiddenNoticeCookies.Name));
    }

    [Fact]
    public async Task AdministrationRequiresExactGlobalPermission()
    {
        var api = PlatformServiceTests.TestProxy.Create<INotificationsClient>((_, _) => new List<NotificationAdministrationDTO>());
        await using var app = await App(api, new StubHandler(() => List()));
        var reader = new Browser(app.GetTestClient());
        await reader.SignIn(admin: false);
        using (var forbidden = await reader.Send(HttpMethod.Get, "/api/admin/notifications"))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var admin = new Browser(app.GetTestClient());
        await admin.SignIn(admin: true);
        using (var allowed = await admin.Send(HttpMethod.Get, "/api/admin/notifications"))
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Single(((PlatformServiceTests.TestProxy)(object)api).Calls);
    }

    [Fact]
    public async Task TypedProblemPreservesCodeAndStatusButNotSensitiveDetails()
    {
        var api = PlatformServiceTests.TestProxy.Create<INotificationsClient>((_, _) =>
            throw new ApiException<ProblemDetails>("secret", 409, "secret", new Dictionary<string, IEnumerable<string>>(),
                new ProblemDetails { Code = NotificationErrorCodes.VersionConflict, Detail = "private upstream payload" }, null));
        await using var app = await App(api, new StubHandler(() => List()));
        var admin = new Browser(app.GetTestClient());
        await admin.SignIn(admin: true);
        using var response = await admin.Send(HttpMethod.Get, "/api/admin/notifications");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains(NotificationErrorCodes.VersionConflict, json);
        Assert.DoesNotContain("private", json); Assert.DoesNotContain("secret", json);
    }

    [Fact]
    public void CookieEntriesRoundTripAndIgnoreGarbage()
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var value = HiddenNoticeCookies.Format([new(First, NotificationHideOption.Day, at), new(Second, NotificationHideOption.Session, at)]);
        Assert.DoesNotContain(';', value); Assert.DoesNotContain(',', value); Assert.DoesNotContain(' ', value);

        var parsed = HiddenNoticeCookies.Parse(value + ".nonsense.zz" + First.ToString("N") + "x1").ToList();

        Assert.Equal([First, Second], parsed.Select(entry => entry.Id));
        Assert.Equal(at.AddDays(1), parsed[0].HiddenUntilUtc);
        Assert.Null(parsed[1].HiddenUntilUtc);
        Assert.False(parsed[0].AppliesAt(at.AddDays(2)));
        var many = string.Join('.', Enumerable.Range(0, 200).Select(_ => Guid.NewGuid().ToString("N") + "g1"));
        Assert.Equal(HiddenNoticeCookies.MaximumEntries, HiddenNoticeCookies.Parse(many).Count());
    }

    private static INotificationsClient MustNotCall() =>
        PlatformServiceTests.TestProxy.Create<INotificationsClient>((method, _) => throw new InvalidOperationException("Must not call " + method.Name));

    private sealed class StubHandler(Func<ActiveNotificationsDTO> list) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Null(request.Headers.Authorization);
            Assert.EndsWith(NotificationRoutes.Active, request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(list(), options: Json) });
        }
    }

    private sealed class TooManyRequestsHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }
    }

    /// <summary>A test client with a cookie jar and the antiforgery header.</summary>
    private sealed class Browser(HttpClient client)
    {
        public Dictionary<string, string> Cookies { get; } = [];
        private string? _token;

        public async Task SignIn(bool admin)
        {
            using var response = await Send(HttpMethod.Get, "/signin?admin=" + admin.ToString().ToLowerInvariant());
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        public async Task Antiforgery()
        {
            using var response = await Send(HttpMethod.Get, "/csrf");
            _token = await response.Content.ReadFromJsonAsync<string>();
        }

        public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, string? ifNoneMatch = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (Cookies.Count > 0) request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(pair => $"{pair.Key}={pair.Value}")));
            if (_token is not null) request.Headers.Add("X-CSRF-TOKEN", _token);
            if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var value in values)
                {
                    var pair = value.Split(';')[0].Split('=', 2);
                    if (value.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase) || pair[1].Length == 0) Cookies.Remove(pair[0]);
                    else Cookies[pair[0]] = pair[1];
                }
            }
            return response;
        }
    }

    private static async Task<WebApplication> App(INotificationsClient user, StubHandler anonymous)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddSingleton(user);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHttpClient(NotificationListReader.AnonymousClientName, client => client.BaseAddress = new("https://notifications.invalid"))
            .ConfigurePrimaryHttpMessageHandler(() => anonymous);
        builder.Services.AddScoped<NotificationListReader>();
        builder.Services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            // Match production's OIDC default challenge: API endpoints must choose
            // cookie challenge explicitly instead of redirecting to the provider.
            options.DefaultChallengeScheme = "OidcMustNotBeChallenged";
        }).AddCookie(options =>
        {
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddAdministrationAuthorization();
        builder.Services.UseLegacyTestAccess();
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
        var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.UseAntiforgery();
        app.MapGet("/signin", async (HttpContext http, bool admin) =>
        {
            var claims = new List<Claim> { new("sub", "rider"), new("iss", "https://identity.invalid"),
                new(ClaimTypes.NameIdentifier, "rider") };
            claims.Add(new(LegacyTestAccess.PermissionClaimType, admin ? LegacyTestAccess.GlobalPermission : LegacyTestAccess.FacilitiesPermission));
            await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")));
            return Results.NoContent();
        });
        app.MapGet("/csrf", (HttpContext http, IAntiforgery csrf) => Results.Ok(csrf.GetAndStoreTokens(http).RequestToken));
        app.MapNotificationBffEndpoints();
        app.MapBugReportBffEndpoints();
        await app.StartAsync();
        return app;
    }
}
