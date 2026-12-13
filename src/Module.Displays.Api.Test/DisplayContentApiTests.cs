using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using VeloTime.Module.Common;
using VeloTime.TestSupport;
using VeloTime.Module.Displays.Content;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using static VeloTime.Module.Displays.Api.Test.DisplayRulesTests;

namespace VeloTime.Module.Displays.Api.Test;

[Trait("Category", "PostgreSQL")]
public sealed class DisplayContentApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly Claim[] Admin =
        [new("sub", "admin-1"), new("preferred_username", "admin"), new(LegacyTestAccess.PermissionClaimType, LegacyTestAccess.GlobalPermission)];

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

    /// <summary>Every panel kind; the image panel uses an uploaded asset.</summary>
    private static async Task<DisplayAdministrationDTO> CreateAllKinds(HttpClient admin, bool enabled = true)
    {
        var asset = await Read<DisplayAssetUploadDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Assets,
            new UploadDisplayAssetRequest("Logo", Convert.ToBase64String(TestImages.Png(4, 4)))), HttpStatusCode.Created);
        var draft = WithAsset(DisplayContentComposerTests.AllKinds(), asset.Asset.Id) with { IsEnabled = enabled };
        return await Read<DisplayAdministrationDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Administration, draft), HttpStatusCode.Created);
    }

    private static DisplayDraftDTO WithAsset(DisplayDraftDTO draft, Guid asset) => draft with
    {
        Pages = draft.Pages.Select(p => p with
        {
            Panels = p.Panels.Select(x => x.Kind == DisplayPanelKind.Image ? x with { Settings = x.Settings with { AssetId = asset } } : x).ToArray()
        }).ToArray()
    };

    [PostgresFact]
    public async Task ContentHasAStrongETagAndAnswers304()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        factory.Dependencies.Latest.Add(FakeDependencies.Entry(Guid.NewGuid(), "Ada", TimeSpan.FromSeconds(11), DateTimeOffset.UtcNow.AddHours(-1)));
        using var admin = Client(factory, Admin);
        var created = await CreateAllKinds(admin);
        using var screen = Client(factory);

        using var first = await screen.GetAsync(DisplayRoutes.ContentBySlugPath("sola-arena"));
        var content = await Read<DisplayContentDTO>(first, HttpStatusCode.OK);
        Assert.Equal((created.Id, created.Version, false), (content.Id, content.Version, content.IsPreview));
        Assert.Equal("Sola Arena", content.Facility.Name);
        Assert.Equal(created.Display.Pages.Select(p => p.Id!.Value), content.Pages.Select(p => p.Id));
        Assert.All(content.Pages.SelectMany(p => p.Panels), p => Assert.Equal(DisplayPanelStatus.Ok, p.Status));
        Assert.Equal("Ada", Assert.Single(content.Pages[0].Panels[0].LatestResults!.Rows).ProfileName);
        var etag = first.Headers.ETag!;
        Assert.False(etag.IsWeak);
        Assert.Equal(DisplayContentETag.Compute(content), etag.Tag);
        Assert.True(first.Headers.CacheControl!.NoCache);

        var requests = factory.Dependencies.Requests.Count;
        using var conditional = new HttpRequestMessage(HttpMethod.Get, DisplayRoutes.ContentBySlugPath("sola-arena"));
        conditional.Headers.IfNoneMatch.Add(etag);
        using var notModified = await screen.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Equal(etag, notModified.Headers.ETag);
        Assert.True(notModified.Headers.CacheControl!.NoCache);
        Assert.Empty(await notModified.Content.ReadAsByteArrayAsync());
        // The second fetch was served from the panel cache.
        Assert.Equal(requests, factory.Dependencies.Requests.Count);

        using var stale = new HttpRequestMessage(HttpMethod.Get, DisplayRoutes.ContentBySlugPath("sola-arena"));
        stale.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"0123456789abcdef0123456789abcdef\""));
        Assert.Equal(HttpStatusCode.OK, (await screen.SendAsync(stale)).StatusCode);

        // Saving changes the version and so the ETag.
        await Read<DisplayAdministrationDTO>(await admin.PutAsJsonAsync(DisplayRoutes.DisplayPath(created.Id),
            new UpdateDisplayRequest(created.Version, created.Display with { Name = "Renamed" })), HttpStatusCode.OK);
        using var afterSave = new HttpRequestMessage(HttpMethod.Get, DisplayRoutes.ContentBySlugPath("sola-arena"));
        afterSave.Headers.IfNoneMatch.Add(etag);
        using var changed = await screen.SendAsync(afterSave);
        var renamed = await Read<DisplayContentDTO>(changed, HttpStatusCode.OK);
        Assert.Equal(("Renamed", 2L), (renamed.Name, renamed.Version));
        Assert.NotEqual(etag, changed.Headers.ETag);
    }

    [PostgresFact]
    public async Task DisabledUnknownAndMalformedSlugsAre404()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var created = await CreateAllKinds(admin, enabled: false);
        using var screen = Client(factory);
        foreach (var slug in new[] { "sola-arena", "unknown", "NOT A SLUG" })
        {
            using var response = await screen.GetAsync(DisplayRoutes.ContentBySlugPath(slug));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.Empty(factory.Dependencies.Requests);
        var detail = await Read<DisplayAdministrationDTO>(await admin.GetAsync(DisplayRoutes.DisplayPath(created.Id)), HttpStatusCode.OK);
        Assert.Null(detail.LastSeenUtc);
    }

    [PostgresFact]
    public async Task DependencyFailuresDegradePanelsNotTheSnapshot()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        factory.Dependencies.Fail("leaderboard", "activity", "discovery", "facility");
        using var admin = Client(factory, Admin);
        await CreateAllKinds(admin);
        using var screen = Client(factory);
        var content = await Read<DisplayContentDTO>(await screen.GetAsync(DisplayRoutes.ContentBySlugPath("sola-arena")), HttpStatusCode.OK);
        var panels = content.Pages.SelectMany(p => p.Panels).ToDictionary(p => p.Kind);
        Assert.Equal(DisplayPanelStatus.Unavailable, panels[DisplayPanelKind.Leaderboard].Status);
        Assert.Equal(DisplayPanelStatusReason.DependencyFailed, panels[DisplayPanelKind.Activity].Reason);
        Assert.Equal(DisplayPanelStatus.Ok, panels[DisplayPanelKind.LatestResults].Status);
        Assert.Equal(DisplayPanelStatus.Ok, panels[DisplayPanelKind.LapTotals].Status);
        Assert.Equal(DisplayPanelStatus.Ok, panels[DisplayPanelKind.Text].Status);
        Assert.Equal(DisplayPanelStatus.Ok, panels[DisplayPanelKind.Image].Status);
        Assert.Null(content.Facility.Name);
    }

    [PostgresFact]
    public async Task PreviewComposesTheDraftWithoutSaving()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var asset = await Read<DisplayAssetUploadDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Assets,
            new UploadDisplayAssetRequest("Logo", Convert.ToBase64String(TestImages.Png(4, 4)))), HttpStatusCode.Created);
        var draft = WithAsset(DisplayContentComposerTests.AllKinds(), asset.Asset.Id) with { Name = "  Draft ", IsEnabled = false };

        var preview = await Read<DisplayContentDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Preview, draft), HttpStatusCode.OK);
        Assert.Equal((Guid.Empty, 0L, true, "Draft"), (preview.Id, preview.Version, preview.IsPreview, preview.Name));
        Assert.Equal(DisplayContentComposer.PlaceholderId(0, 1), preview.Pages[0].Panels[1].Id);
        Assert.Equal(10, preview.Pages[0].Panels[1].Settings.Rows);
        Assert.Equal(3, preview.Pages[0].Panels[1].Leaderboard!.Rows.Count);
        Assert.Equal(new DisplayImageDTO(asset.Asset.Id, DisplayImageFit.Fill), preview.Pages[1].Panels[3].Image);
        Assert.Empty(await Read<List<DisplaySummaryDTO>>(await admin.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK));
        Assert.DoesNotContain(factory.Cache.Reads, r => r.Key.StartsWith("velotime:displays:panel:", StringComparison.Ordinal));
        Assert.DoesNotContain(factory.Cache.Writes, r => r.Key.StartsWith("velotime:displays:last-seen:", StringComparison.Ordinal));

        // Validation still runs first, and an unknown asset is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(DisplayRoutes.Preview, draft with { RefreshSeconds = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(DisplayRoutes.Preview, WithAsset(draft, Guid.NewGuid()))).StatusCode);
        using var anonymous = Client(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(DisplayRoutes.Preview, draft)).StatusCode);
    }

    [PostgresFact]
    public async Task ScreensAtAFacilityWithoutInfoScreensGetOnlyTheInactiveState()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var created = await CreateAllKinds(admin);
        using var screen = Client(factory);
        var facility = created.Display.FacilityId;

        foreach (var off in new Action[] { () => factory.Visibility.WithoutDisplays.Add(facility), () => factory.Visibility.WithoutWebsite.Add(facility) })
        {
            factory.Visibility.WithoutDisplays.Clear();
            factory.Visibility.WithoutWebsite.Clear();
            off();
            var requests = factory.Dependencies.Requests.Count;
            var inactive = await Read<DisplayContentDTO>(await screen.GetAsync(DisplayRoutes.ContentBySlugPath("sola-arena")), HttpStatusCode.OK);
            Assert.True(inactive.IsInactive);
            Assert.Empty(inactive.Pages);
            Assert.Null(inactive.Facility.Name);
            Assert.Equal((created.Id, created.Display.RefreshSeconds), (inactive.Id, inactive.RefreshSeconds));
            Assert.Equal(requests, factory.Dependencies.Requests.Count);

            // Editors keep previewing, flagged inactive for their banner.
            var preview = await Read<DisplayContentDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Preview, created.Display), HttpStatusCode.OK);
            Assert.True(preview.IsInactive);
            Assert.NotEmpty(preview.Pages);
        }

        // Switched back on: the next fetch has content again.
        factory.Visibility.WithoutDisplays.Clear();
        factory.Visibility.WithoutWebsite.Clear();
        var content = await Read<DisplayContentDTO>(await screen.GetAsync(DisplayRoutes.ContentBySlugPath("sola-arena")), HttpStatusCode.OK);
        Assert.False(content.IsInactive);
        Assert.NotEmpty(content.Pages);
    }

    [PostgresFact]
    public async Task ScreensAreUnavailableWhileVisibilityCannotBeRead()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var created = await CreateAllKinds(admin);
        factory.Visibility.Failure = new HttpRequestException("Facilities is down");
        using var screen = Client(factory);

        using var response = await screen.GetAsync(DisplayRoutes.ContentBySlugPath("sola-arena"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(DisplayErrorCodes.DependencyUnavailable, await response.Content.ReadAsStringAsync());
        // The editor's preview does not depend on it.
        var preview = await Read<DisplayContentDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Preview, created.Display), HttpStatusCode.OK);
        Assert.False(preview.IsInactive);
    }

    [PostgresFact]
    public async Task ContentFetchesRecordLastSeen()
    {
        await database.ResetAsync();
        using var factory = new DisplaysApiFactory(database);
        using var admin = Client(factory, Admin);
        var created = await CreateAllKinds(admin);
        var other = await Read<DisplayAdministrationDTO>(await admin.PostAsJsonAsync(DisplayRoutes.Administration,
            Draft() with { Slug = "other", Name = "Other" }), HttpStatusCode.Created);
        Assert.All(await Read<List<DisplaySummaryDTO>>(await admin.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK),
            s => Assert.Null(s.LastSeenUtc));

        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var screen = Client(factory);
        Assert.Equal(HttpStatusCode.OK, (await screen.GetAsync(DisplayRoutes.ContentBySlugPath("sola-arena"))).StatusCode);
        // The configuration read is not a screen fetch.
        Assert.Equal(HttpStatusCode.OK, (await screen.GetAsync(DisplayRoutes.BySlugPath("other"))).StatusCode);

        var list = await Read<List<DisplaySummaryDTO>>(await admin.GetAsync(DisplayRoutes.Administration), HttpStatusCode.OK);
        var seen = list.Single(s => s.Id == created.Id).LastSeenUtc;
        Assert.NotNull(seen);
        Assert.InRange(seen.Value, before, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Null(list.Single(s => s.Id == other.Id).LastSeenUtc);
        var detail = await Read<DisplayAdministrationDTO>(await admin.GetAsync(DisplayRoutes.DisplayPath(created.Id)), HttpStatusCode.OK);
        Assert.Equal(seen, detail.LastSeenUtc);

        // Writes are throttled per replica: a fetch within the interval does not write again.
        var writes = factory.Cache.Writes.Count(w => w.Key == DisplayLastSeen.Key(created.Id));
        Assert.Equal(1, writes);
        Assert.Equal(DisplayLastSeen.Retention, factory.Cache.Writes.Single(w => w.Key == DisplayLastSeen.Key(created.Id)).Options!.Expiration);
        Assert.Equal(HttpStatusCode.OK, (await screen.GetAsync(DisplayRoutes.ContentBySlugPath("sola-arena"))).StatusCode);
        Assert.Equal(1, factory.Cache.Writes.Count(w => w.Key == DisplayLastSeen.Key(created.Id)));
    }
}
