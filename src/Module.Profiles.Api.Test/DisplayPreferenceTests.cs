using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Profiles.Interface;
using VeloTime.Module.Profiles.Service;
using VeloTime.Module.Profiles.Storage;
namespace VeloTime.Module.Profiles.Api.Test;
public sealed class DisplayPreferenceTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private const string Route = "/api/profiles/me/preferences/display";
    private const string ThemeRoute = "/api/profiles/me/preferences/display/theme";
    public static TheoryData<string, string> InvalidRequests => new()
    {
        { "null", "profiles.invalid_distance_unit" }, { "{}", "profiles.invalid_distance_unit" },
        { Json(null, "km/h", "browser", null), "profiles.invalid_distance_unit" },
        { Json("M", "km/h", "browser", null), "profiles.invalid_distance_unit" },
        { Json("ft ", "km/h", "browser", null), "profiles.invalid_distance_unit" },
        { Json("m", null, "browser", null), "profiles.invalid_speed_unit" },
        { Json("m", "MPH", "browser", null), "profiles.invalid_speed_unit" },
        { Json("m", "km/h", null, null), "profiles.invalid_time_mode" },
        { Json("m", "km/h", "timezone", null), "profiles.invalid_time_mode" },
        { Json("m", "km/h", "timeZone", null), "profiles.time_zone_required" },
        { Json("m", "km/h", "timeZone", " "), "profiles.time_zone_required" },
        { Json("m", "km/h", "timeZone", "europe/oslo"), "profiles.invalid_time_zone" },
        { Json("m", "km/h", "timeZone", "Europe/Oslo "), "profiles.invalid_time_zone" },
        { Json("m", "km/h", "timeZone", "Eastern Standard Time"), "profiles.invalid_time_zone" },
        { Json("m", "km/h", "utc", "UTC"), "profiles.time_zone_not_allowed" },
        { Json("m", "km/h", "browser", ""), "profiles.time_zone_not_allowed" },
        { Json("m", "km/h", "browser", null, ""), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, " "), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "Browser"), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "browser "), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "EN"), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "en-US"), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "nb-no"), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "nb"), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "nb-NO "), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, "fr-FR"), "profiles.invalid_date_time_culture" },
        { Json("m", "km/h", "browser", null, null, ""), "profiles.invalid_hour_cycle" },
        { Json("m", "km/h", "browser", null, null, "H23"), "profiles.invalid_hour_cycle" },
        { Json("m", "km/h", "browser", null, null, "24"), "profiles.invalid_hour_cycle" },
        { Json("m", "km/h", "browser", null, null, "h24"), "profiles.invalid_hour_cycle" },
        { Json("m", "km/h", "browser", null, null, "h12 "), "profiles.invalid_hour_cycle" },
        { Json("m", "km/h", "browser", null, null, null, ""), "profiles.invalid_date_format" },
        { Json("m", "km/h", "browser", null, null, null, "d/M/yyyy"), "profiles.invalid_date_format" },
        { Json("m", "km/h", "browser", null, null, null, "YYYY-MM-DD"), "profiles.invalid_date_format" },
        { Json("m", "km/h", "browser", null, null, null, "dd.MM.yyyy "), "profiles.invalid_date_format" }
    };
    private static string Json(string? distance, string? speed, string? mode, string? zone, string? dateTimeCulture = null, string? hourCycle = null, string? dateFormat = null) =>
        JsonSerializer.Serialize(new { distanceUnit = distance, speedUnit = speed, timeMode = mode, timeZoneId = zone, dateTimeCulture, hourCycle, dateFormat });

    [Theory]
    [InlineData(null, true)] [InlineData("browser", true)] [InlineData("en", true)] [InlineData("nb-NO", true)]
    [InlineData("", false)] [InlineData(" ", false)] [InlineData("Browser", false)] [InlineData("browser ", false)]
    [InlineData("EN", false)] [InlineData("en-US", false)] [InlineData("nb-no", false)] [InlineData("nb", false)]
    [InlineData("nb-NO ", false)] [InlineData("fr-FR", false)]
    public void DateCultureHelper_AcceptsOnlyExactContractValues(string? value, bool supported) =>
        Assert.Equal(supported, ProfileDateTimeCultureCodes.IsSupportedPreference(value));

    [Fact]
    public void LegacyFourArgumentContracts_AndOmittedJson_DefaultDateCultureToNull()
    {
        Assert.Null(new DisplayPreferenceDTO("m", "km/h", "browser", null).DateTimeCulture);
        Assert.Null(new UpdateDisplayPreferenceRequest("m", "km/h", "browser", null).DateTimeCulture);
        const string legacy = """{"distanceUnit":"m","speedUnit":"km/h","timeMode":"browser","timeZoneId":null}""";
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Null(JsonSerializer.Deserialize<DisplayPreferenceDTO>(legacy, options)!.DateTimeCulture);
        Assert.Null(JsonSerializer.Deserialize<UpdateDisplayPreferenceRequest>(legacy, options)!.DateTimeCulture);
    }

    [PostgresFact]
    public async Task DateCultures_ApiReadUpsertAndResponseShape_IncludeNullAndOmittedReset()
    {
        var subject = Guid.NewGuid().ToString();
        using var root = new ProfilesApiFactory { UseRealPreferences = true, Principal = ProfilesApiFactory.Identity("date-culture", subject) };
        using var factory = root.WithWebHostBuilder(b => b.ConfigureTestServices(ConfigureStorage));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await AssertSnapshot(await client.GetAsync(Route), null, "m", "km/h", "browser", null);
        foreach (var culture in new string?[] { "browser", "en", "nb-NO", null, "nb-NO" })
        {
            using var response = await client.PutAsJsonAsync(Route + "?issuer=attacker&subject=victim",
                new UpdateDisplayPreferenceRequest("ft", "mph", "timeZone", "Europe/Oslo", culture));
            await AssertSnapshot(response, culture);
            await AssertSnapshot(await client.GetAsync(Route), culture);
            await using var fresh = database.CreateContext();
            var stored = await fresh.DisplayPreferences.AsNoTracking().SingleAsync(x => x.Issuer == "date-culture" && x.Subject == subject);
            Assert.Equal(culture, stored.DateTimeCulture);
        }
        // Old clients replacing the preference omit the new field: reset to follow UI language.
        using var reset = await client.PutAsync(Route, new StringContent(
            """{"distanceUnit":"ft","speedUnit":"mph","timeMode":"timeZone","timeZoneId":"Europe/Oslo"}""", Encoding.UTF8, "application/json"));
        await AssertSnapshot(reset, null);
        await AssertSnapshot(await client.GetAsync(Route), null);
        await using var verify = database.CreateContext();
        Assert.Null((await verify.DisplayPreferences.AsNoTracking().SingleAsync(x => x.Issuer == "date-culture" && x.Subject == subject)).DateTimeCulture);
        Assert.Equal(new("m", "km/h", "browser", null), await new DisplayPreferenceService(verify).GetAsync("attacker", "victim"));

        static async Task AssertSnapshot(HttpResponseMessage response, string? culture,
            string distance = "ft", string speed = "mph", string mode = "timeZone", string? zone = "Europe/Oslo")
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(new[] { "distanceUnit", "speedUnit", "timeMode", "timeZoneId", "dateTimeCulture", "themeMode", "hourCycle", "dateFormat" },
                body.RootElement.EnumerateObject().Select(x => x.Name).ToArray());
            Assert.Equal(new DisplayPreferenceDTO(distance, speed, mode, zone, culture),
                body.RootElement.Deserialize<DisplayPreferenceDTO>(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            if (culture is null) Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("dateTimeCulture").ValueKind);
        }
    }

    [PostgresTheory]
    [InlineData("")] [InlineData("Browser")] [InlineData("en-US")] [InlineData("nb-no")] [InlineData("en ")]
    public async Task DateCultureDatabaseConstraint_RejectsNonExactValues(string culture)
    {
        await using var context = database.CreateContext();
        var subject = Guid.NewGuid().ToString();
        var failure = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO profiles.display_preference (issuer, subject, distance_unit, speed_unit, time_mode, date_time_culture) VALUES ({"date-constraint"}, {subject}, {"m"}, {"km/h"}, {"browser"}, {culture})"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal("ck_display_preference_date_time_culture", failure.ConstraintName);
    }
    [Theory] [MemberData(nameof(InvalidRequests))]
    public async Task InvalidRequests_HaveStableProblemCodes_BeforeDatabaseAccess(string json, string code)
    {
        using var factory = new ProfilesApiFactory(); using var client = factory.CreateContractClient();
        using var response = await client.PutAsync(Route, new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        Assert.Empty(factory.Preferences.Calls);
    }
    [Theory]
    [InlineData("system", true)] [InlineData("light", true)] [InlineData("dark", true)]
    [InlineData(null, false)] [InlineData("", false)] [InlineData("Dark", false)] [InlineData("dark ", false)] [InlineData("auto", false)]
    public void ThemeModeHelper_AcceptsOnlyExactContractValues(string? value, bool supported)
    {
        Assert.Equal(supported, ProfileThemeModeCodes.IsSupportedMode(value));
        Assert.Equal(supported || value is null, ProfileThemeModeCodes.IsSupportedPreference(value));
    }

    [Theory]
    [InlineData("null")] [InlineData("{}")] [InlineData("""{"themeMode":null}""")] [InlineData("""{"themeMode":"Dark"}""")]
    [InlineData("""{"themeMode":"auto"}""")] [InlineData("""{"themeMode":" light"}""")]
    public async Task InvalidThemeRequests_HaveStableProblemCode_BeforeDatabaseAccess(string json)
    {
        using var factory = new ProfilesApiFactory(); using var client = factory.CreateContractClient();
        using var response = await client.PutAsync(ThemeRoute, new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("profiles.invalid_theme_mode", body.RootElement.GetProperty("code").GetString());
    }

    [PostgresFact]
    public async Task ThemeMode_RoundTrips_AndIsIndependentOfDisplaySnapshotWrites()
    {
        var subject = Guid.NewGuid().ToString();
        using var root = new ProfilesApiFactory { UseRealPreferences = true, Principal = ProfilesApiFactory.Identity("theme", subject) };
        using var factory = root.WithWebHostBuilder(b => b.ConfigureTestServices(ConfigureStorage));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        // Never chosen: null, so the browser keeps its own choice.
        Assert.Null((await client.GetFromJsonAsync<DisplayPreferenceDTO>(Route, options))!.ThemeMode);

        // First write creates a default row with only the theme set.
        using (var first = await client.PutAsJsonAsync(ThemeRoute, new UpdateThemePreferenceRequest("dark")))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(new DisplayPreferenceDTO("m", "km/h", "browser", null, null, "dark"),
                await first.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options));
        }
        Assert.Equal("dark", (await client.GetFromJsonAsync<DisplayPreferenceDTO>(Route, options))!.ThemeMode);

        // Saving units and time keeps the theme and returns it.
        using (var units = await client.PutAsJsonAsync(Route, new UpdateDisplayPreferenceRequest("ft", "mph", "utc", null, "en")))
            Assert.Equal(new DisplayPreferenceDTO("ft", "mph", "utc", null, "en", "dark"),
                await units.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options));

        // Saving the theme keeps units and time.
        using (var light = await client.PutAsJsonAsync(ThemeRoute, new UpdateThemePreferenceRequest("light")))
            Assert.Equal(new DisplayPreferenceDTO("ft", "mph", "utc", null, "en", "light"),
                await light.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options));
        Assert.Equal(new DisplayPreferenceDTO("ft", "mph", "utc", null, "en", "light"),
            await client.GetFromJsonAsync<DisplayPreferenceDTO>(Route, options));

        await using var verify = database.CreateContext();
        Assert.Equal("light", (await verify.DisplayPreferences.AsNoTracking().SingleAsync(x => x.Issuer == "theme" && x.Subject == subject)).ThemeMode);
        Assert.Null((await new DisplayPreferenceService(verify).GetAsync("theme", subject.ToUpperInvariant())).ThemeMode);
    }

    [Theory]
    [InlineData(null, true)] [InlineData("h12", true)] [InlineData("h23", true)]
    [InlineData("", false)] [InlineData("H12", false)] [InlineData("h24", false)] [InlineData("12", false)] [InlineData("h23 ", false)]
    public void HourCycleHelper_AcceptsNullOrExactContractValues(string? value, bool supported) =>
        Assert.Equal(supported, ProfileHourCycleCodes.IsSupportedPreference(value));

    [PostgresFact]
    public async Task HourCycle_RoundTripsWithSnapshot_SurvivesThemeWrites_AndResetsWhenOmitted()
    {
        var subject = Guid.NewGuid().ToString();
        using var root = new ProfilesApiFactory { UseRealPreferences = true, Principal = ProfilesApiFactory.Identity("hour-cycle", subject) };
        using var factory = root.WithWebHostBuilder(b => b.ConfigureTestServices(ConfigureStorage));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        Assert.Null((await client.GetFromJsonAsync<DisplayPreferenceDTO>(Route, options))!.HourCycle);

        // Independent of the date/time culture: Norwegian dates with a 12-hour clock.
        using (var saved = await client.PutAsJsonAsync(Route, new UpdateDisplayPreferenceRequest("m", "km/h", "browser", null, "nb-NO", "h12")))
            Assert.Equal(new DisplayPreferenceDTO("m", "km/h", "browser", null, "nb-NO", null, "h12"),
                await saved.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options));

        // A theme write keeps the clock and returns it.
        using (var theme = await client.PutAsJsonAsync(ThemeRoute, new UpdateThemePreferenceRequest("dark")))
            Assert.Equal(new DisplayPreferenceDTO("m", "km/h", "browser", null, "nb-NO", "dark", "h12"),
                await theme.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options));

        using (var english = await client.PutAsJsonAsync(Route, new UpdateDisplayPreferenceRequest("m", "km/h", "browser", null, "en", "h23")))
            Assert.Equal("h23", (await english.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options))!.HourCycle);
        await using (var stored = database.CreateContext())
            Assert.Equal("h23", (await stored.DisplayPreferences.AsNoTracking().SingleAsync(x => x.Issuer == "hour-cycle" && x.Subject == subject)).HourCycle);

        // The snapshot is a full replacement: omitting the clock goes back to following the culture.
        using (var reset = await client.PutAsync(Route, new StringContent(
            """{"distanceUnit":"m","speedUnit":"km/h","timeMode":"browser","timeZoneId":null,"dateTimeCulture":"en"}""", Encoding.UTF8, "application/json")))
            Assert.Null((await reset.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options))!.HourCycle);
        Assert.Equal(new DisplayPreferenceDTO("m", "km/h", "browser", null, "en", "dark"),
            await client.GetFromJsonAsync<DisplayPreferenceDTO>(Route, options));
    }

    [Theory]
    [InlineData(null, true)] [InlineData("yyyy-MM-dd", true)] [InlineData("dd.MM.yyyy", true)] [InlineData("dd/MM/yyyy", true)] [InlineData("MM/dd/yyyy", true)]
    [InlineData("", false)] [InlineData("d.M.yyyy", false)] [InlineData("iso", false)] [InlineData("yyyy-MM-dd ", false)]
    public void DateFormatHelper_AcceptsNullOrExactContractValues(string? value, bool supported) =>
        Assert.Equal(supported, ProfileDateFormatCodes.IsSupportedPreference(value));

    [PostgresFact]
    public async Task DateFormat_RoundTripsWithSnapshot_SurvivesThemeWrites_AndResetsWhenOmitted()
    {
        var subject = Guid.NewGuid().ToString();
        using var root = new ProfilesApiFactory { UseRealPreferences = true, Principal = ProfilesApiFactory.Identity("date-format", subject) };
        using var factory = root.WithWebHostBuilder(b => b.ConfigureTestServices(ConfigureStorage));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        Assert.Null((await client.GetFromJsonAsync<DisplayPreferenceDTO>(Route, options))!.DateFormat);
        using (var saved = await client.PutAsJsonAsync(Route, new UpdateDisplayPreferenceRequest("m", "km/h", "browser", null, "en", "h23", "yyyy-MM-dd")))
            Assert.Equal(new DisplayPreferenceDTO("m", "km/h", "browser", null, "en", null, "h23", "yyyy-MM-dd"),
                await saved.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options));
        using (var theme = await client.PutAsJsonAsync(ThemeRoute, new UpdateThemePreferenceRequest("light")))
            Assert.Equal(new DisplayPreferenceDTO("m", "km/h", "browser", null, "en", "light", "h23", "yyyy-MM-dd"),
                await theme.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options));
        await using (var stored = database.CreateContext())
            Assert.Equal("yyyy-MM-dd", (await stored.DisplayPreferences.AsNoTracking().SingleAsync(x => x.Issuer == "date-format" && x.Subject == subject)).DateFormat);
        using (var reset = await client.PutAsJsonAsync(Route, new UpdateDisplayPreferenceRequest("m", "km/h", "browser", null, "en", "h23")))
            Assert.Null((await reset.Content.ReadFromJsonAsync<DisplayPreferenceDTO>(options))!.DateFormat);
    }

    [PostgresTheory]
    [InlineData("")] [InlineData("d.M.yyyy")] [InlineData("yyyy-mm-dd")]
    public async Task DateFormatDatabaseConstraint_RejectsNonExactValues(string dateFormat)
    {
        await using var context = database.CreateContext();
        var failure = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO profiles.display_preference (issuer, subject, distance_unit, speed_unit, time_mode, date_format) VALUES ({"date-format-constraint"}, {Guid.NewGuid().ToString()}, {"m"}, {"km/h"}, {"browser"}, {dateFormat})"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal("ck_display_preference_date_format", failure.ConstraintName);
    }

    [PostgresTheory]
    [InlineData("")] [InlineData("H12")] [InlineData("h24")] [InlineData("h23 ")]
    public async Task HourCycleDatabaseConstraint_RejectsNonExactValues(string hourCycle)
    {
        await using var context = database.CreateContext();
        var failure = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO profiles.display_preference (issuer, subject, distance_unit, speed_unit, time_mode, hour_cycle) VALUES ({"hour-cycle-constraint"}, {Guid.NewGuid().ToString()}, {"m"}, {"km/h"}, {"browser"}, {hourCycle})"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal("ck_display_preference_hour_cycle", failure.ConstraintName);
    }

    [PostgresTheory]
    [InlineData("")] [InlineData("Dark")] [InlineData("auto")] [InlineData("light ")]
    public async Task ThemeModeDatabaseConstraint_RejectsNonExactValues(string themeMode)
    {
        await using var context = database.CreateContext();
        var failure = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO profiles.display_preference (issuer, subject, distance_unit, speed_unit, time_mode, theme_mode) VALUES ({"theme-constraint"}, {Guid.NewGuid().ToString()}, {"m"}, {"km/h"}, {"browser"}, {themeMode})"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal("ck_display_preference_theme_mode", failure.ConstraintName);
    }

    [Theory] [InlineData("GET", "/api/profiles/me/preferences/display")] [InlineData("PUT", "/api/profiles/me/preferences/display")] [InlineData("PUT", "/api/profiles/me/preferences/display/theme")] [InlineData("GET", "/api/profiles/me/preferences/time-zones")]
    public async Task AllDisplayRoutes_RequireAuthentication(string method, string route)
    {
        using var factory = new ProfilesApiFactory { Principal = null }; using var client = factory.CreateContractClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        if (method == "PUT") request.Content = JsonContent.Create(new UpdateDisplayPreferenceRequest("m", "km/h", "browser", null));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
    }
    [Theory] [MemberData(nameof(PreferenceEndpointTests.InvalidIdentities), MemberType = typeof(PreferenceEndpointTests))]
    public async Task InvalidIdentity_IsForbiddenBeforeDisplayReadOrWrite(string? issuer, string? subject)
    {
        using var factory = new ProfilesApiFactory { Principal = ProfilesApiFactory.Identity(issuer, subject) }; using var client = factory.CreateContractClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Route)).StatusCode);
        using var response = await client.PutAsJsonAsync(Route, new UpdateDisplayPreferenceRequest("m", "km/h", "browser", null));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("profiles.invalid_identity", body.RootElement.GetProperty("code").GetString());
    }
    [PostgresFact]
    public async Task DefaultsNeverInsert_SeparateWritesAreDurable_AndIdentityIsExact()
    {
        var issuer = "https://Issuer/" + Guid.NewGuid();
        await using var context = database.CreateContext(); var display = new DisplayPreferenceService(context); var language = new LanguagePreferenceService(context);
        Assert.Equal(new("m", "km/h", "browser", null), await display.GetAsync(issuer, "User"));
        Assert.Equal(new("m", "km/h", "browser", null), await display.GetAsync(issuer, "User"));
        Assert.False(await context.DisplayPreferences.AnyAsync(x => x.Issuer == issuer)); Assert.Empty(context.ChangeTracker.Entries());
        await language.UpdateAsync(issuer, "User", "nb-NO");
        var expected = new DisplayPreferenceDTO("ft", "mph", "timeZone", "Europe/Oslo");
        Assert.Equal(expected, await display.SetAsync(issuer, "User", new("ft", "mph", "timeZone", "Europe/Oslo")));
        await language.UpdateAsync(issuer, "User", "en"); Assert.Equal(expected, await display.GetAsync(issuer, "User"));
        await display.SetAsync(issuer, "User", new("m", "m/s", "utc", null)); Assert.Equal("en", (await language.GetAsync(issuer, "User")).Language);
        foreach (var identity in new[] { (issuer, "user"), (issuer.ToUpperInvariant(), "User"), (issuer + "/", "User"), (issuer, " User ") })
            Assert.Equal(new("m", "km/h", "browser", null), await display.GetAsync(identity.Item1, identity.Item2));
        await using var fresh = database.CreateContext(); await fresh.Database.MigrateAsync(); await fresh.Database.MigrateAsync();
        Assert.Empty(await fresh.Database.GetPendingMigrationsAsync()); Assert.False(fresh.Database.HasPendingModelChanges());
        Assert.Equal(new("m", "m/s", "utc", null), await new DisplayPreferenceService(fresh).GetAsync(issuer, "User"));
    }
    [PostgresFact]
    public async Task SupportedCombinations_AndCatalogue_AreCompatibleWithRealApi()
    {
        using var root = new ProfilesApiFactory { UseRealPreferences = true, Principal = ProfilesApiFactory.Identity("api-display", Guid.NewGuid().ToString()) };
        using var factory = root.WithWebHostBuilder(b => b.ConfigureTestServices(ConfigureStorage)); using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var initial = await client.GetAsync(Route); using var shape = JsonDocument.Parse(await initial.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "distanceUnit", "speedUnit", "timeMode", "timeZoneId", "dateTimeCulture", "themeMode", "hourCycle", "dateFormat" }, shape.RootElement.EnumerateObject().Select(x => x.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, shape.RootElement.GetProperty("timeZoneId").ValueKind);
        Assert.Equal(JsonValueKind.Null, shape.RootElement.GetProperty("dateTimeCulture").ValueKind);
        var zones = (await client.GetFromJsonAsync<List<TimeZoneOptionDTO>>("/api/profiles/me/preferences/time-zones"))!;
        Assert.Contains(zones, x => x.Id == "Europe/Oslo"); Assert.Equal(zones.Count, zones.Select(x => x.Id).Distinct().Count()); Assert.All(zones, x => Assert.False(string.IsNullOrWhiteSpace(x.DisplayName)));
        foreach (var distance in new[] { "m", "ft" }) foreach (var speed in new[] { "km/h", "mph", "m/s" }) foreach (var mode in new[] { "browser", "utc", "timeZone" })
        {
            var zone = mode == "timeZone" ? "Europe/Oslo" : null;
            using var response = await client.PutAsJsonAsync(Route + "?issuer=attacker&subject=victim", new UpdateDisplayPreferenceRequest(distance, speed, mode, zone));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new(distance, speed, mode, zone), await response.Content.ReadFromJsonAsync<DisplayPreferenceDTO>());
            Assert.Equal(new(distance, speed, mode, zone), await client.GetFromJsonAsync<DisplayPreferenceDTO>(Route));
        }
        using var language = await client.GetAsync("/api/profiles/me/preferences"); using var languageBody = JsonDocument.Parse(await language.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "language" }, languageBody.RootElement.EnumerateObject().Select(x => x.Name).ToArray()); Assert.Equal(JsonValueKind.Null, languageBody.RootElement.GetProperty("language").ValueKind);
    }
    [PostgresTheory] [InlineData("bad", "km/h", "browser", null)] [InlineData("m", "bad", "browser", null)] [InlineData("m", "mph", "bad", null)] [InlineData("m", "mph", "utc", "UTC")] [InlineData("m", "mph", "timeZone", null)]
    public async Task DatabaseChecks_RejectDirectInvalidWrites(string distance, string speed, string mode, string? zone)
    {
        await using var context = database.CreateContext(); var subject = Guid.NewGuid().ToString();
        var failure = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO profiles.display_preference (issuer, subject, distance_unit, speed_unit, time_mode, time_zone_id) VALUES ({"constraint"}, {subject}, {distance}, {speed}, {mode}, {zone})"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
    }
    [PostgresFact]
    public async Task ConcurrentFirstWrites_ReturnOwnSnapshot_AndCreateOneRow()
    {
        for (var round = 0; round < 3; round++)
        {
            var subject = Guid.NewGuid().ToString(); var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var ready = 0;
            var tasks = Enumerable.Range(0, 12).Select(async i =>
            {
                await using var context = database.CreateContext(); await context.Database.OpenConnectionAsync();
                if (Interlocked.Increment(ref ready) == 12) start.SetResult(); await start.Task.WaitAsync(TimeSpan.FromSeconds(15));
                var request = new UpdateDisplayPreferenceRequest(i % 2 == 0 ? "m" : "ft", "mph", "utc", null);
                Assert.Equal(new(request.DistanceUnit, request.SpeedUnit, request.TimeMode, null), await new DisplayPreferenceService(context).SetAsync("race", subject, request));
            }).ToArray(); await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));
            await using var verify = database.CreateContext(); Assert.Equal(1, await verify.DisplayPreferences.CountAsync(x => x.Issuer == "race" && x.Subject == subject));
        }
    }
    [PostgresFact]
    public async Task CancelledDisplayOperations_DoNotPersistDefaultsOrChanges()
    {
        var subject = Guid.NewGuid().ToString(); await using var context = database.CreateContext();
        var service = new DisplayPreferenceService(context); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAsync("cancel-display", subject, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SetAsync("cancel-display", subject, new("ft", "mph", "utc", null), cancelled.Token));
        Assert.False(await context.DisplayPreferences.AnyAsync(x => x.Issuer == "cancel-display" && x.Subject == subject));
        await service.SetAsync("cancel-display", subject, new("m", "m/s", "utc", null));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SetAsync("cancel-display", subject, new("ft", "mph", "utc", null), cancelled.Token));
        await using var fresh = database.CreateContext(); Assert.Equal(new("m", "m/s", "utc", null), await new DisplayPreferenceService(fresh).GetAsync("cancel-display", subject));
    }
    [PostgresFact]
    public async Task DisplayPreferenceSurvivesApiHostRecreation_AndOtherIdentityStillSeesDefaults()
    {
        var subject = "user-" + Guid.NewGuid();
        using (var root = new ProfilesApiFactory { UseRealPreferences = true, Principal = ProfilesApiFactory.Identity("restart-display", subject) })
        using (var factory = root.WithWebHostBuilder(b => b.ConfigureTestServices(ConfigureStorage)))
        using (var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") }))
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Route, new UpdateDisplayPreferenceRequest("ft", "mph", "timeZone", "Europe/Oslo"))).StatusCode);
        using var restartedRoot = new ProfilesApiFactory { UseRealPreferences = true, Principal = ProfilesApiFactory.Identity("restart-display", subject) };
        using var restarted = restartedRoot.WithWebHostBuilder(b => b.ConfigureTestServices(ConfigureStorage));
        using var read = restarted.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        Assert.Equal(new("ft", "mph", "timeZone", "Europe/Oslo"), await read.GetFromJsonAsync<DisplayPreferenceDTO>(Route));
        restartedRoot.Principal = ProfilesApiFactory.Identity("restart-display", subject.ToUpperInvariant());
        // Subject casing is deliberately a different exact identity; do not normalize it.
        Assert.Equal(new("m", "km/h", "browser", null), await read.GetFromJsonAsync<DisplayPreferenceDTO>(Route));
    }

    [Theory] [MemberData(nameof(InvalidRequests))]
    public async Task ServiceRejectsInvalidSnapshot_BeforeOpeningUnavailableDatabase(string json, string code)
    {
        var request = JsonSerializer.Deserialize<UpdateDisplayPreferenceRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await using var context = new ProfilesDbContext(new DbContextOptionsBuilder<ProfilesDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused").Options);
        if (request is null)
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() => new DisplayPreferenceService(context).SetAsync("issuer", "subject", null!));
            return;
        }
        var error = await Assert.ThrowsAsync<DisplayPreferenceValidationException>(() => new DisplayPreferenceService(context).SetAsync("issuer", "subject", request));
        Assert.Equal(code, error.ErrorCode); Assert.Empty(context.ChangeTracker.Entries());
    }
    [PostgresTheory] [InlineData("distance_unit")] [InlineData("speed_unit")] [InlineData("time_mode")] [InlineData("issuer")] [InlineData("subject")]
    public async Task RequiredColumns_RejectNullAtDatabaseBoundary(string column)
    {
        // Identifier comes exclusively from the fixed theory inventory; values are SQL parameters.
        var subject = Guid.NewGuid().ToString(); await using var context = database.CreateContext();
        var columns = new[] { "issuer", "subject", "distance_unit", "speed_unit", "time_mode" };
        Assert.Contains(column, columns);
        var values = columns.Select(name => name == column ? null : name switch { "issuer" => "not-null", "subject" => subject, "distance_unit" => "m", "speed_unit" => "km/h", _ => "browser" }).Cast<object>().ToArray();
        var failure = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("INSERT INTO profiles.display_preference (issuer, subject, distance_unit, speed_unit, time_mode) VALUES ({0}, {1}, {2}, {3}, {4})", values));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, failure.SqlState);
    }
    private void ConfigureStorage(IServiceCollection services)
    {
        var types = new[] { typeof(ProfilesDbContext), typeof(DbContextOptions<ProfilesDbContext>), typeof(IDbContextOptionsConfiguration<ProfilesDbContext>) };
        foreach (var registration in services.Where(s => types.Contains(s.ServiceType)).ToArray()) services.Remove(registration);
        services.AddDbContext<ProfilesDbContext>(o => o.UseNpgsql(database.ConnectionString, pg => pg.MigrationsHistoryTable("__ef_migrations_history", "ef")).UseSnakeCaseNamingConvention());
    }
}
