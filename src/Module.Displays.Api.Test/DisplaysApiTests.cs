using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.TestSupport;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using static VeloTime.Module.Displays.Api.Test.DisplayRulesTests;

namespace VeloTime.Module.Displays.Api.Test;

[Trait("Category", "PostgreSQL")]
public sealed class DisplaysApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly Claim[] Admin =
        [new("sub", "admin-1"), new("preferred_username", "admin"), new(LegacyTestAccess.PermissionClaimType, LegacyTestAccess.GlobalPermission)];
    private static readonly Claim[] DisplaysAdmin =
        [new("sub", "displays-1"), new("realm_access", "{\"roles\":[\"displays-admin\"]}")];

    private static HttpClient Client(DisplaysApiFactory factory, params Claim[] claims)
    {
        var client = factory.CreateContractClient();
        if (claims.Length > 0) factory.Authenticate(client, claims);
        return client;
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(expected == response.StatusCode, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode expected) =>
        await Read<JsonElement>(response, expected);

    private static async Task<DisplayAdministrationDTO> Create(HttpClient client, DisplayDraftDTO draft) =>
        await Read<DisplayAdministrationDTO>(await client.PostAsJsonAsync(DisplayRoutes.Administration, draft), HttpStatusCode.Created);

    private static async Task<DisplayAssetUploadDTO> Upload(HttpClient client, byte[] bytes, string name = "Logo", string? type = null) =>
        await Read<DisplayAssetUploadDTO>(await client.PostAsJsonAsync(DisplayRoutes.Assets,
            new UploadDisplayAssetRequest(name, Convert.ToBase64String(bytes), type)), HttpStatusCode.Created);

    private static DisplayDraftDTO Records(Guid item, Guid? asset = null) => Draft(
        Page(DisplayPageLayout.TwoColumns,
            Panel(0, DisplayPanelKind.Leaderboard, new(ItemId: item, Period: new(DisplayPeriodKind.Today))),
            Panel(1, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.Season), Measure: DisplayLapMeasure.Distance))),
        Page(DisplayPageLayout.Single, asset is { } id
            ? Panel(0, DisplayPanelKind.Image, new(AssetId: id, Fit: DisplayImageFit.Fill))
            : Panel(0, DisplayPanelKind.Text, new(Text: "**Velkommen**"))) with { Title = "Sponsor", DurationSeconds = 30 });

    [PostgresFact]
    public async Task AdminRoutesRequireTheDisplaysPermission()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var anonymous = Client(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(DisplayRoutes.Administration)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(DisplayRoutes.Assets)).StatusCode);

        using var rider = Client(factory, new Claim("sub", "rider"));
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.GetAsync(DisplayRoutes.Administration)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.PostAsJsonAsync(DisplayRoutes.Administration, Draft())).StatusCode);

        using var statistics = Client(factory, new Claim("sub", "s"), new Claim("realm_access", "{\"roles\":[\"statistics-admin\"]}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await statistics.GetAsync(DisplayRoutes.Administration)).StatusCode);

        using var displays = Client(factory, DisplaysAdmin);
        var created = await Create(displays, Draft());
        Assert.Equal("displays-1", created.UpdatedBy);
        Assert.Single(await Read<List<DisplaySummaryDTO>>(await displays.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK));

        using var admin = Client(factory, Admin);
        Assert.Single(await Read<List<DisplaySummaryDTO>>(await admin.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK));
    }

    [PostgresFact]
    public async Task ScreenAccessIsKeptPerFacilityAndPublishedPerDisplayWithoutTheKey()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        var facility = Guid.NewGuid();
        using var client = Client(factory, FacilityDisplaysAdmin(facility, "facility"));
        using var anonymous = Client(factory);
        var display = await Create(client, Draft() with { FacilityId = facility, Slug = "lobby", IsEnabled = true });
        var path = DisplayRoutes.FacilityAccessPath(facility);

        // Open until someone saves a rule.
        var none = await Read<FacilityScreenAccessDTO>(await client.GetAsync(path), HttpStatusCode.OK);
        Assert.Equal((0, null), (none.Version, none.Key));
        Assert.Empty(none.Networks);
        var open = await Read<DisplayAccessRuleDTO>(await anonymous.GetAsync(DisplayRoutes.AccessBySlugPath("lobby")), HttpStatusCode.OK);
        Assert.Null(open.KeySha256);
        Assert.NotNull(open.FacilityId);
        Assert.Empty(open.Networks);

        var saved = await Read<FacilityScreenAccessDTO>(await client.PutAsJsonAsync(path,
            new UpdateFacilityScreenAccessRequest(0, ["203.0.113.7/32", "2001:db8:1::9/48"], UseKey: true)), HttpStatusCode.OK);
        Assert.Equal(["203.0.113.7", "2001:db8:1::/48"], saved.Networks);
        Assert.True(DisplayNetworks.IsKey(saved.Key));
        Assert.Equal((1, "facility"), (saved.Version, saved.UpdatedBy));
        var body = await (await anonymous.GetAsync(DisplayRoutes.AccessBySlugPath("lobby"))).Content.ReadAsStringAsync();
        Assert.Contains(DisplayNetworks.Hash(saved.Key!), body);
        Assert.DoesNotContain(saved.Key!, body);
        Assert.DoesNotContain(saved.Key!, await anonymous.GetStringAsync(DisplayRoutes.BySlugPath("lobby")));

        // The admin's list and editor get the key for their links.
        var row = Assert.Single(await Read<List<DisplaySummaryDTO>>(await client.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK));
        Assert.Equal((true, saved.Key), (row.IsRestricted, row.ScreenKey));
        Assert.Equal(saved.Key, (await Read<DisplayAdministrationDTO>(await client.GetAsync(DisplayRoutes.DisplayPath(display.Id)), HttpStatusCode.OK)).ScreenKey);

        // A save keeps the key unless a new one is asked for, and a stale version is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(path, new UpdateFacilityScreenAccessRequest(0, [], true))).StatusCode);
        var kept = await Read<FacilityScreenAccessDTO>(await client.PutAsJsonAsync(path, new UpdateFacilityScreenAccessRequest(1, [], true)), HttpStatusCode.OK);
        Assert.Equal(saved.Key, kept.Key);
        var renewed = await Read<FacilityScreenAccessDTO>(await client.PutAsJsonAsync(path, new UpdateFacilityScreenAccessRequest(2, [], true, NewKey: true)), HttpStatusCode.OK);
        Assert.NotEqual(saved.Key, renewed.Key);
        Assert.Null((await Read<FacilityScreenAccessDTO>(await client.PutAsJsonAsync(path, new UpdateFacilityScreenAccessRequest(3, [], false)), HttpStatusCode.OK)).Key);

        var invalid = await Problem(await client.PutAsJsonAsync(path, new UpdateFacilityScreenAccessRequest(4, ["203.0.113.7", "192.168.1.2"], false)), HttpStatusCode.BadRequest);
        Assert.Equal(DisplayNetworks.Private, invalid.GetProperty("errors").GetProperty("networks[1]")[0].GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(DisplayRoutes.AccessBySlugPath("unknown"))).StatusCode);

        // Another facility's admin can neither read nor change it.
        using var other = Client(factory, FacilityDisplaysAdmin(Guid.NewGuid(), "other"));
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PutAsJsonAsync(path, new UpdateFacilityScreenAccessRequest(4, [], false))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
    }

    [PostgresFact]
    public async Task BarStylesRoundTripAndRowsWithoutThemReadAsStandard()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var client = Client(factory, Admin);
        var draft = Draft();
        var created = await Create(client, draft with
        {
            Header = draft.Header with { Style = DisplayBarStyle.Light }, Footer = draft.Footer with { Style = DisplayBarStyle.Dark }
        });
        Assert.Equal(DisplayBarStyle.Light, created.Display.Header.Style);
        Assert.Equal(DisplayBarStyle.Dark, created.Display.Footer.Style);
        var fetched = await Read<DisplayAdministrationDTO>(await client.GetAsync(DisplayRoutes.DisplayPath(created.Id)), HttpStatusCode.OK);
        Assert.Equal(DisplayBarStyle.Light, fetched.Display.Header.Style);
        Assert.Equal(DisplayBarStyle.Dark, fetched.Display.Footer.Style);

        // A row saved before the setting existed has no style in its JSON columns.
        await using (var db = database.CreateContext())
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE displays.display SET header = header::jsonb - 'Style', footer = footer::jsonb - 'Style'");
        await using (var db = database.CreateContext())
        {
            var row = await db.Displays.SingleAsync();
            Assert.Null(row.Header.Style);
            Assert.Null(row.Footer.Style);
        }
        var legacy = await Read<DisplayAdministrationDTO>(await client.GetAsync(DisplayRoutes.DisplayPath(created.Id)), HttpStatusCode.OK);
        Assert.Equal(DisplayBarStyle.Standard, legacy.Display.Header.Style);
        Assert.Equal(DisplayBarStyle.Standard, legacy.Display.Footer.Style);
    }

    [PostgresFact]
    public async Task CreateGetUpdateDuplicateAndDelete()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var client = Client(factory, Admin);
        var item = Guid.NewGuid();
        var created = await Create(client, Records(item));
        Assert.Equal(1, created.Version);
        Assert.Equal("admin", created.UpdatedBy);
        Assert.Equal(2, created.Display.Pages.Count);
        Assert.Equal("Sponsor", created.Display.Pages[1].Title);
        Assert.All(created.Display.Pages, p => Assert.NotNull(p.Id));
        Assert.Equal(DisplayLapMeasure.Distance, created.Display.Pages[0].Panels[1].Settings.Measure);
        Assert.Equal(24, created.Display.Pages[0].Panels[1].Settings.Rows);
        Assert.Contains(created.Display.FacilityId, factory.References.FacilityLookups);

        var fetched = await Read<DisplayAdministrationDTO>(await client.GetAsync(DisplayRoutes.DisplayPath(created.Id)), HttpStatusCode.OK);
        Assert.Equal(JsonSerializer.Serialize(created), JsonSerializer.Serialize(fetched));

        // Whole-display PUT: reorder pages, drop a panel, change settings. Known ids are kept.
        var pages = created.Display.Pages;
        var edited = created.Display with
        {
            Name = "Records", IsEnabled = true, Theme = DisplayTheme.Light,
            Pages = [pages[1], pages[0] with { Layout = DisplayPageLayout.Single, Panels = [pages[0].Panels[0] with { Settings = pages[0].Panels[0].Settings with { Rows = 5 } }] }]
        };
        var updated = await Read<DisplayAdministrationDTO>(await client.PutAsJsonAsync(DisplayRoutes.DisplayPath(created.Id),
            new UpdateDisplayRequest(created.Version, edited)), HttpStatusCode.OK);
        Assert.Equal(2, updated.Version);
        Assert.Equal([pages[1].Id, pages[0].Id], updated.Display.Pages.Select(p => p.Id));
        Assert.Equal(5, updated.Display.Pages[1].Panels.Single().Settings.Rows);
        var reread = await Read<DisplayAdministrationDTO>(await client.GetAsync(DisplayRoutes.DisplayPath(created.Id)), HttpStatusCode.OK);
        Assert.Equal(JsonSerializer.Serialize(updated), JsonSerializer.Serialize(reread));
        await using (var db = database.CreateContext())
            Assert.Equal(2, db.Panels.Count());

        var copy = await Read<DisplayAdministrationDTO>(await client.PostAsJsonAsync($"{DisplayRoutes.DisplayPath(created.Id)}/duplicate",
            new DuplicateDisplayRequest("records-copy")), HttpStatusCode.Created);
        Assert.Equal("Records (copy)", copy.Display.Name);
        Assert.Equal("records-copy", copy.Display.Slug);
        Assert.True(updated.Display.IsEnabled);
        Assert.False(copy.Display.IsEnabled);
        Assert.Equal(1, copy.Version);
        Assert.Empty(copy.Display.Pages.Select(p => p.Id).Intersect(updated.Display.Pages.Select(p => p.Id)));
        Assert.Equal(updated.Display.Pages.Count, copy.Display.Pages.Count);

        var taken = await Problem(await client.PostAsJsonAsync($"{DisplayRoutes.DisplayPath(created.Id)}/duplicate",
            new DuplicateDisplayRequest("records-copy")), HttpStatusCode.BadRequest);
        Assert.Equal(DisplayRules.Taken, taken.GetProperty("errors").GetProperty("slug")[0].GetString());

        var list = await Read<List<DisplaySummaryDTO>>(await client.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK);
        Assert.Equal(["Records", "Records (copy)"], list.Select(d => d.Name));
        Assert.Equal([2, 2], list.Select(d => d.PageCount));
        var otherFacility = await Read<List<DisplaySummaryDTO>>(await client.GetAsync($"{DisplayRoutes.Administration}?facilityId={Guid.NewGuid()}"), HttpStatusCode.OK);
        Assert.Empty(otherFacility);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(DisplayRoutes.DisplayPath(created.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(DisplayRoutes.DisplayPath(created.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(DisplayRoutes.DisplayPath(created.Id))).StatusCode);
        await using (var db = database.CreateContext())
            Assert.Equal(copy.Display.Pages.Count, db.Pages.Count());
    }

    [PostgresFact]
    public async Task StaleVersionIsRefusedWithConflict()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var client = Client(factory, Admin);
        var created = await Create(client, Draft());
        var first = await client.PutAsJsonAsync(DisplayRoutes.DisplayPath(created.Id), new UpdateDisplayRequest(1, created.Display with { Name = "One" }));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var stale = await Problem(await client.PutAsJsonAsync(DisplayRoutes.DisplayPath(created.Id),
            new UpdateDisplayRequest(1, created.Display with { Name = "Two" })), HttpStatusCode.Conflict);
        Assert.Equal(DisplayErrorCodes.VersionConflict, stale.GetProperty("code").GetString());

        // Concurrent writers with the same expected version: exactly one wins.
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            client.PutAsJsonAsync(DisplayRoutes.DisplayPath(created.Id), new UpdateDisplayRequest(2, created.Display with { Name = $"Race {i}" }))));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(3, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var final = await Read<DisplayAdministrationDTO>(await client.GetAsync(DisplayRoutes.DisplayPath(created.Id)), HttpStatusCode.OK);
        Assert.Equal(3, final.Version);
        Assert.Single(final.Display.Pages);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(DisplayRoutes.DisplayPath(Guid.NewGuid()),
            new UpdateDisplayRequest(1, created.Display))).StatusCode);
    }

    [PostgresFact]
    public async Task ValidationProblemsAreKeyedByFieldPath()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var client = Client(factory, Admin);
        var invalid = Draft(Page(DisplayPageLayout.Single,
            Panel(0, DisplayPanelKind.Leaderboard, new(Period: new(DisplayPeriodKind.Today), Rows: 99)),
            Panel(1, DisplayPanelKind.Text, new(Text: "x")))) with { Slug = "Bad Slug", RefreshSeconds = 1 };
        var problem = await Problem(await client.PostAsJsonAsync(DisplayRoutes.Administration, invalid), HttpStatusCode.BadRequest);
        Assert.Equal(DisplayErrorCodes.Invalid, problem.GetProperty("code").GetString());
        var errors = problem.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order().ToArray();
        Assert.Equal(["pages[0].panels", "pages[0].panels[0].settings.itemId", "pages[0].panels[0].settings.rows",
            "pages[0].panels[1].slot", "refreshSeconds", "slug"], errors);

        var missingAsset = Guid.NewGuid();
        var assetProblem = await Problem(await client.PostAsJsonAsync(DisplayRoutes.Administration,
            Draft() with { Header = new(LeftAssetId: missingAsset), Footer = new(SponsorAssetIds: [missingAsset]) }), HttpStatusCode.BadRequest);
        Assert.Equal(["footer.sponsorAssetIds[0]", "header.leftAssetId"],
            assetProblem.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order());

        var facility = Guid.NewGuid();
        factory.References.MissingFacilities.Add(facility);
        var facilityProblem = await Problem(await client.PostAsJsonAsync(DisplayRoutes.Administration, Draft() with { FacilityId = facility }), HttpStatusCode.BadRequest);
        Assert.Equal(DisplayRules.NotFound, facilityProblem.GetProperty("errors").GetProperty("facilityId")[0].GetString());

        factory.References.Unavailable = true;
        var unavailable = await Problem(await client.PostAsJsonAsync(DisplayRoutes.Administration, Draft()), HttpStatusCode.ServiceUnavailable);
        Assert.Equal(DisplayErrorCodes.DependencyUnavailable, unavailable.GetProperty("code").GetString());
        factory.References.Unavailable = false;

        await Create(client, Draft());
        var taken = await Problem(await client.PostAsJsonAsync(DisplayRoutes.Administration, Draft()), HttpStatusCode.BadRequest);
        Assert.Equal(DisplayRules.Taken, taken.GetProperty("errors").GetProperty("slug")[0].GetString());

        using var unknownEnum = await client.PostAsync(DisplayRoutes.Administration, new StringContent(
            JsonSerializer.Serialize(Draft()).Replace("\"dark\"", "\"purple\""), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, unknownEnum.StatusCode);
    }

    [PostgresFact]
    public async Task PreviewNormalisesWithoutSaving()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var client = Client(factory, Admin);
        var preview = await Read<DisplayContentDTO>(await client.PostAsJsonAsync(DisplayRoutes.Preview,
            Records(Guid.NewGuid()) with { Name = "  Draft " }), HttpStatusCode.OK);
        Assert.Equal("Draft", preview.Name);
        Assert.True(preview.IsPreview);
        Assert.Equal(10, preview.Pages[0].Panels[0].Settings.Rows);
        // The random item has no configuration at the facility.
        Assert.Equal(DisplayPanelStatus.NotConfigured, preview.Pages[0].Panels[0].Status);
        Assert.Empty(await Read<List<DisplaySummaryDTO>>(await client.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(DisplayRoutes.Preview, Draft() with { RefreshSeconds = 0 })).StatusCode);
        using var rider = Client(factory, new Claim("sub", "rider"));
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.PostAsJsonAsync(DisplayRoutes.Preview, Draft())).StatusCode);
    }

    [PostgresFact]
    public async Task PublicReadReturnsEnabledDisplaysOnly()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var created = await Create(admin, Records(Guid.NewGuid()));
        using var anonymous = Client(factory);
        var json = await (await anonymous.GetAsync(DisplayRoutes.BySlugPath("sola-arena"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("updatedBy", json);
        var display = JsonSerializer.Deserialize<PublicDisplayDTO>(json, JsonSerializerOptions.Web)!;
        Assert.Equal((created.Id, created.Version, 2), (display.Id, display.Version, display.Pages.Count));

        anonymous.DefaultRequestHeaders.Authorization = new("Bearer", "invalid.signed.token");
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(DisplayRoutes.BySlugPath("sola-arena"))).StatusCode);
        anonymous.DefaultRequestHeaders.Authorization = null;

        await admin.PutAsJsonAsync(DisplayRoutes.DisplayPath(created.Id), new UpdateDisplayRequest(1, created.Display with { IsEnabled = false }));
        var disabled = await Problem(await anonymous.GetAsync(DisplayRoutes.BySlugPath("sola-arena")), HttpStatusCode.NotFound);
        Assert.Equal(DisplayErrorCodes.NotFound, disabled.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(DisplayRoutes.BySlugPath("unknown"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(DisplayRoutes.BySlugPath("NOT A SLUG"))).StatusCode);
    }

    [PostgresFact]
    public async Task FacilityDependenciesListBoundDisplays()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var created = await Create(admin, Draft());
        var path = $"/api/displays/references/facilities/{created.Display.FacilityId}/dependencies";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(factory).GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(factory, new Claim("sub", "rider")).GetAsync(path)).StatusCode);

        using var facilities = Client(factory, new Claim("sub", "f"), new Claim("realm_access", "{\"roles\":[\"facilities-admin\"]}"));
        var bound = await Read<DependencySummary>(await facilities.GetAsync(path), HttpStatusCode.OK);
        Assert.Equal(1, bound.Count);
        Assert.Contains("Sola Arena", bound.Description);
        var free = await Read<DependencySummary>(await facilities.GetAsync($"/api/displays/references/facilities/{Guid.NewGuid()}/dependencies"), HttpStatusCode.OK);
        Assert.Equal(0, free.Count);
    }

    [PostgresFact]
    public async Task AssetsUploadDetectTypeAndServeWithSafeHeaders()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, DisplaysAdmin);

        var png = await Upload(admin, TestImages.Png(300, 100), "Sola logo");
        Assert.Equal((DisplayContentTypes.Png, 300, 100, false), (png.Asset.ContentType, png.Asset.Width, png.Asset.Height, png.Sanitized));
        var jpeg = await Upload(admin, TestImages.Jpeg(64, 48), "Poster", "image/jpg");
        Assert.Equal(DisplayContentTypes.Jpeg, jpeg.Asset.ContentType);
        var webp = await Upload(admin, TestImages.WebPLossless(10, 20), "Sponsor");
        Assert.Equal((DisplayContentTypes.WebP, 10, 20), (webp.Asset.ContentType, webp.Asset.Width, webp.Asset.Height));
        var svg = await Upload(admin, TestImages.Svg("<script>alert(1)</script><rect onclick=\"x()\" width=\"1\" height=\"1\"/>"), "Jule 200");
        Assert.True(svg.Sanitized);
        Assert.Contains("<script>", svg.Removed);
        Assert.Equal(DisplayContentTypes.Svg, svg.Asset.ContentType);

        // A data: URL from FileReader is accepted too.
        var dataUrl = await Read<DisplayAssetUploadDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Assets, new UploadDisplayAssetRequest("Data",
            "data:image/png;base64," + Convert.ToBase64String(TestImages.Png(2, 2)))), HttpStatusCode.Created);
        Assert.Equal(2, dataUrl.Asset.Width);

        using var anonymous = Client(factory);
        using var served = await anonymous.GetAsync(DisplayRoutes.AssetContentPath(svg.Asset.Id));
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(DisplayContentTypes.Svg, served.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", Assert.Single(served.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'; style-src 'unsafe-inline'; img-src data:", Assert.Single(served.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal($"\"{svg.Asset.Sha256}\"", served.Headers.ETag!.Tag);
        Assert.True(served.Headers.CacheControl!.Public);
        Assert.Contains("immutable", served.Headers.CacheControl.ToString());
        var body = await served.Content.ReadAsStringAsync();
        Assert.DoesNotContain("script", body);
        Assert.DoesNotContain("onclick", body);
        Assert.Equal(svg.Asset.SizeBytes, Encoding.UTF8.GetByteCount(body));

        using var conditional = new HttpRequestMessage(HttpMethod.Get, DisplayRoutes.AssetContentPath(png.Asset.Id));
        conditional.Headers.IfNoneMatch.Add(new($"\"{png.Asset.Sha256}\""));
        using var notModified = await anonymous.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Equal(TestImages.Png(300, 100), await anonymous.GetByteArrayAsync(DisplayRoutes.AssetContentPath(png.Asset.Id)));

        using var missing = await anonymous.GetAsync(DisplayRoutes.AssetContentPath(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("nosniff", Assert.Single(missing.Headers.GetValues("X-Content-Type-Options")));

        var list = await Read<List<DisplayAssetDTO>>(await admin.GetAsync(DisplayRoutes.Assets), HttpStatusCode.OK);
        Assert.Equal(["Data", "Jule 200", "Poster", "Sola logo", "Sponsor"], list.Select(a => a.Name));
        Assert.Equal(33, list.Single(a => a.Id == png.Asset.Id).SizeBytes);

        var renamed = await Read<DisplayAssetDTO>(await admin.PutAsJsonAsync(DisplayRoutes.AssetPath(png.Asset.Id),
            new RenameDisplayAssetRequest("  Sola Arena  ")), HttpStatusCode.OK);
        Assert.Equal(("Sola Arena", png.Asset.Sha256), (renamed.Name, renamed.Sha256));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(DisplayRoutes.AssetPath(png.Asset.Id), new RenameDisplayAssetRequest(" "))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync(DisplayRoutes.AssetPath(Guid.NewGuid()), new RenameDisplayAssetRequest("x"))).StatusCode);

        using var rider = Client(factory, new Claim("sub", "rider"));
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.PostAsJsonAsync(DisplayRoutes.Assets,
            new UploadDisplayAssetRequest("x", Convert.ToBase64String(TestImages.Png(1, 1))))).StatusCode);
    }

    [PostgresFact]
    public async Task UploadsAreRefusedByContentNotByName()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);

        async Task<JsonElement> Refused(UploadDisplayAssetRequest request) =>
            (await Problem(await admin.PostAsJsonAsync(DisplayRoutes.Assets, request), HttpStatusCode.BadRequest)).GetProperty("errors");

        Assert.Equal("unsupported_type", (await Refused(new("gif", Convert.ToBase64String("GIF89a...."u8.ToArray()), "image/png")))
            .GetProperty("data")[0].GetString());
        Assert.Equal("mismatch", (await Refused(new("liar", Convert.ToBase64String(TestImages.Svg()), "image/png")))
            .GetProperty("contentType")[0].GetString());
        Assert.Equal("not_svg", (await Refused(new("html", Convert.ToBase64String("<html><script>alert(1)</script></html>"u8.ToArray()))))
            .GetProperty("data")[0].GetString());
        Assert.Equal("malformed", (await Refused(new("dtd", Convert.ToBase64String(Encoding.UTF8.GetBytes(
            "<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"><text>&x;</text></svg>")))))
            .GetProperty("data")[0].GetString());
        Assert.Equal("invalid", (await Refused(new("b64", "not base64!"))).GetProperty("data")[0].GetString());
        Assert.Equal("required", (await Refused(new(" ", Convert.ToBase64String(TestImages.Png(1, 1))))).GetProperty("name")[0].GetString());

        var tooLarge = new byte[DisplayLimits.MaximumAssetBytes + 1];
        TestImages.Png(1, 1).CopyTo(tooLarge, 0);
        Assert.Equal("too_large", (await Refused(new("big", Convert.ToBase64String(tooLarge)))).GetProperty("data")[0].GetString());
        var atLimit = new byte[DisplayLimits.MaximumAssetBytes];
        TestImages.Png(1, 1).CopyTo(atLimit, 0);
        Assert.Equal(DisplayLimits.MaximumAssetBytes, (await Upload(admin, atLimit, "limit")).Asset.SizeBytes);

        Assert.Single(await Read<List<DisplayAssetDTO>>(await admin.GetAsync(DisplayRoutes.Assets), HttpStatusCode.OK));
    }

    [PostgresFact]
    public async Task AssetInUseCannotBeDeleted()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var logo = (await Upload(admin, TestImages.Png(10, 10), "Logo")).Asset;
        var poster = (await Upload(admin, TestImages.Svg(), "Poster")).Asset;
        var unused = (await Upload(admin, TestImages.Png(1, 1), "Unused")).Asset;

        var withLogo = await Create(admin, Draft() with { Header = new(LeftAssetId: logo.Id) });
        var withPoster = await Create(admin, Records(Guid.NewGuid(), poster.Id) with { Slug = "records", Name = "Records", Footer = new(SponsorAssetIds: [logo.Id]) });

        var inUse = await Problem(await admin.DeleteAsync(DisplayRoutes.AssetPath(logo.Id)), HttpStatusCode.Conflict);
        Assert.Equal(DisplayErrorCodes.AssetInUse, inUse.GetProperty("code").GetString());
        Assert.Equal(["records", "sola-arena"], inUse.GetProperty("displays").EnumerateArray().Select(d => d.GetProperty("slug").GetString()).Order());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync(DisplayRoutes.AssetPath(poster.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(DisplayRoutes.AssetPath(unused.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync(DisplayRoutes.AssetPath(unused.Id))).StatusCode);

        // Removing the references (by update or delete) frees the assets.
        await Read<DisplayAdministrationDTO>(await admin.PutAsJsonAsync(DisplayRoutes.DisplayPath(withLogo.Id),
            new UpdateDisplayRequest(1, withLogo.Display with { Header = new() })), HttpStatusCode.OK);
        var stillUsed = await Problem(await admin.DeleteAsync(DisplayRoutes.AssetPath(logo.Id)), HttpStatusCode.Conflict);
        Assert.Equal(["records"], stillUsed.GetProperty("displays").EnumerateArray().Select(d => d.GetProperty("slug").GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(DisplayRoutes.DisplayPath(withPoster.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(DisplayRoutes.AssetPath(logo.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(DisplayRoutes.AssetPath(poster.Id))).StatusCode);
    }

    [PostgresFact]
    public async Task MigrationMatchesTheModel()
    {
        await using var db = database.CreateContext();
        Assert.Empty(await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetPendingMigrationsAsync(db.Database));
        Assert.False(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.HasPendingModelChanges(db.Database));
    }

    private static readonly Guid Sola = Draft().FacilityId;
    private static readonly Guid Other = Guid.Parse("8b7c1d8e-0000-4000-8000-000000000002");

    private static Claim[] FacilityDisplaysAdmin(Guid facility, string sub = "sola-displays") =>
        [new("sub", sub), new("preferred_username", sub), LegacyTestAccess.FacilityGrant(AccessPermissions.DisplaysManage, facility)];

    private static async Task<string?> Code(HttpResponseMessage response, HttpStatusCode expected) =>
        (await Problem(response, expected)).GetProperty("code").GetString();

    [PostgresFact]
    public async Task FacilityGrantManagesOnlyItsFacilityDisplays()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        using var sola = Client(factory, FacilityDisplaysAdmin(Sola));
        var other = await Create(admin, Draft() with { FacilityId = Other, Slug = "other-arena" });

        var own = await Create(sola, Draft());
        Assert.Equal(Sola, own.Display.FacilityId);
        Assert.Equal(DisplayErrorCodes.Forbidden, await Code(await sola.PostAsJsonAsync(DisplayRoutes.Administration,
            Draft() with { FacilityId = Other, Slug = "sneaky" }), HttpStatusCode.Forbidden));

        // Lists are filtered to granted facilities, also when asking for another facility explicitly.
        var listed = await Read<List<DisplaySummaryDTO>>(await sola.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK);
        Assert.Equal([own.Id], listed.Select(d => d.Id));
        Assert.Empty(await Read<List<DisplaySummaryDTO>>(await sola.GetAsync($"{DisplayRoutes.Administration}?facilityId={Other}"), HttpStatusCode.OK));
        Assert.Equal(2, (await Read<List<DisplaySummaryDTO>>(await admin.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK)).Count);

        Assert.Equal(HttpStatusCode.OK, (await sola.GetAsync(DisplayRoutes.DisplayPath(own.Id))).StatusCode);
        Assert.Equal(DisplayErrorCodes.Forbidden, await Code(await sola.GetAsync(DisplayRoutes.DisplayPath(other.Id)), HttpStatusCode.Forbidden));
        Assert.Equal(HttpStatusCode.Forbidden, (await sola.PutAsJsonAsync(DisplayRoutes.DisplayPath(other.Id),
            new UpdateDisplayRequest(other.Version, other.Display with { FacilityId = Sola }))).StatusCode);
        // Moving an own display to a facility without the grant is refused, and nothing changes.
        Assert.Equal(HttpStatusCode.Forbidden, (await sola.PutAsJsonAsync(DisplayRoutes.DisplayPath(own.Id),
            new UpdateDisplayRequest(own.Version, own.Display with { FacilityId = Other }))).StatusCode);
        var updated = await Read<DisplayAdministrationDTO>(await sola.PutAsJsonAsync(DisplayRoutes.DisplayPath(own.Id),
            new UpdateDisplayRequest(own.Version, own.Display with { Name = "Mine" })), HttpStatusCode.OK);
        Assert.Equal((Sola, 2L), (updated.Display.FacilityId, updated.Version));

        Assert.Equal(HttpStatusCode.Forbidden, (await sola.PostAsJsonAsync($"{DisplayRoutes.DisplayPath(other.Id)}/duplicate",
            new DuplicateDisplayRequest("other-copy"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await sola.PostAsJsonAsync($"{DisplayRoutes.DisplayPath(own.Id)}/duplicate",
            new DuplicateDisplayRequest("mine-copy"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sola.PostAsJsonAsync(DisplayRoutes.Preview, Draft())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sola.PostAsJsonAsync(DisplayRoutes.Preview, Draft() with { FacilityId = Other })).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await sola.DeleteAsync(DisplayRoutes.DisplayPath(other.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(DisplayRoutes.DisplayPath(other.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await sola.DeleteAsync(DisplayRoutes.DisplayPath(own.Id))).StatusCode);
        // Unknown ids: the facility check needs the display, so a missing one is still 404.
        Assert.Equal(HttpStatusCode.NotFound, (await sola.GetAsync(DisplayRoutes.DisplayPath(Guid.NewGuid()))).StatusCode);
    }

    [PostgresFact]
    public async Task SharedImagesAreRenamedOrDeletedOnlyWhenEveryUserIsManaged()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        using var sola = Client(factory, FacilityDisplaysAdmin(Sola));

        // Any display admin may upload and list the shared images.
        var mine = await Upload(sola, TestImages.Png(4, 4), "Sola sponsor");
        var shared = await Upload(admin, TestImages.Png(5, 5), "Shared sponsor");
        Assert.Equal(2, (await Read<List<DisplayAssetDTO>>(await sola.GetAsync(DisplayRoutes.Assets), HttpStatusCode.OK)).Count);

        await Create(sola, Records(Guid.NewGuid(), mine.Asset.Id));
        await Create(admin, Records(Guid.NewGuid(), shared.Asset.Id) with { FacilityId = Other, Slug = "other-arena" });

        // Used only by own displays: rename works, delete reports the (own) users.
        Assert.Equal(HttpStatusCode.OK, (await sola.PutAsJsonAsync(DisplayRoutes.AssetPath(mine.Asset.Id), new RenameDisplayAssetRequest("Ours"))).StatusCode);
        Assert.Equal(DisplayErrorCodes.AssetInUse, await Code(await sola.DeleteAsync(DisplayRoutes.AssetPath(mine.Asset.Id)), HttpStatusCode.Conflict));
        // Used by another facility's display: 403, without naming that display.
        Assert.Equal(DisplayErrorCodes.Forbidden, await Code(await sola.PutAsJsonAsync(DisplayRoutes.AssetPath(shared.Asset.Id),
            new RenameDisplayAssetRequest("Taken over")), HttpStatusCode.Forbidden));
        var refused = await Problem(await sola.DeleteAsync(DisplayRoutes.AssetPath(shared.Asset.Id)), HttpStatusCode.Forbidden);
        Assert.False(refused.TryGetProperty("displays", out _));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(DisplayRoutes.AssetPath(shared.Asset.Id), new RenameDisplayAssetRequest("Renamed"))).StatusCode);

        // An unused image may be removed by any display admin.
        var unused = await Upload(admin, TestImages.Png(6, 6), "Unused");
        Assert.Equal(HttpStatusCode.NoContent, (await sola.DeleteAsync(DisplayRoutes.AssetPath(unused.Asset.Id))).StatusCode);
    }
}
