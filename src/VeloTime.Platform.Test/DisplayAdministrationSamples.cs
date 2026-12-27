using System.Text;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>
/// In-memory Displays admin API for the info-screen admin tests and the browser harness: shared validation rules,
/// version conflicts, asset in-use refusals, and a preview composed from <see cref="DisplaySamples"/> data.
/// </summary>
internal sealed class FakeDisplaysAdministration : IDisplaysAdministrationService
{
    public static readonly Guid FacilityId = Guid.Parse("000000f1-0000-0000-0000-000000000001");
    public static readonly Guid LapItem = Guid.Parse("000000a1-0000-0000-0000-000000000001");
    public static readonly Guid LobbyId = Guid.Parse("0000d15a-0000-0000-0000-0000000000a1");
    public static readonly Guid ChallengeId = Guid.Parse("0000d15a-0000-0000-0000-0000000000a2");

    private readonly object _gate = new();
    private readonly Dictionary<Guid, DisplayAdministrationDTO> _displays = [];
    private readonly Dictionary<Guid, (DisplayAssetDTO Asset, byte[] Bytes)> _assets = [];

    public List<DisplayDraftDTO> Previews { get; } = [];
    public List<UpdateDisplayRequest> Updates { get; } = [];
    public List<UploadDisplayAssetRequest> Uploads { get; } = [];
    /// <summary>Throws instead of answering, once per entry, by method name.</summary>
    public Dictionary<string, Exception> FailNext { get; } = [];
    public DateTimeOffset? LastSeen { get; set; } = DateTimeOffset.UtcNow.AddSeconds(-20);

    public FakeDisplaysAdministration(bool seed = true)
    {
        var uploaded = DateTimeOffset.UtcNow.AddDays(-3);
        foreach (var (id, name) in new[] { (DisplaySamples.LeftLogo, "Sola Arena logo"), (DisplaySamples.RightLogo, "Velo club"), (DisplaySamples.Poster, "Jule 200 poster") }
                     .Concat(DisplaySamples.Sponsors.Select((sponsor, i) => (sponsor, $"Sponsor {i + 1}"))))
        {
            var bytes = Encoding.UTF8.GetBytes(DisplaySamples.Svg(id));
            var size = DisplaySamples.Svg(id).Contains("800 600") ? (800, 600) : (300, 120);
            _assets[id] = (new(id, name, DisplayContentTypes.Svg, bytes.Length, size.Item1, size.Item2, "sha", uploaded), bytes);
        }
        if (!seed) return;
        Add(LobbyId, Lobby(), 3, isSeen: true);
        Add(ChallengeId, DisplayEditorDraft.New(FacilityId, "Jule 200 challenge", "jule-200") with
        {
            Header = new(true, DisplaySamples.LeftLogo, "Jule 200", null, "24–31 December"),
            Pages = [new(DisplayPageLayout.Single, 30, [new(0, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.FixedWindow,
                FromUtc: new DateTimeOffset(2026, 12, 23, 23, 0, 0, TimeSpan.Zero), ToUtc: new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero)),
                Rows: 24, ColumnCount: 3), "Lap challenge")])]
        }, 1, isSeen: false);
    }

    public static DisplayDraftDTO Lobby() => new(FacilityId, "lobby", "Sola Arena lobby", true, DisplayTheme.Light, DisplayLanguage.English,
        DisplayLimits.DefaultTimeZone, 9, 3, 10,
        new(true, DisplaySamples.LeftLogo, "Sola Arena", null, "Velodrome results, live", DisplaySamples.RightLogo, true),
        new(true, "Open track every evening 17–21", DisplaySamples.Sponsors, true, true),
        [
            new(DisplayPageLayout.TwoColumns, 12,
            [
                new(0, DisplayPanelKind.LatestResults, new(LapItem, Rows: 20, Columns: [DisplayResultColumn.Time, DisplayResultColumn.Speed, DisplayResultColumn.Split], HighlightSeconds: 30)),
                new(1, DisplayPanelKind.Leaderboard, new(LapItem, new(DisplayPeriodKind.Today), 10, [DisplayResultColumn.Time, DisplayResultColumn.Speed]), "Best laps today")
            ]),
            new(DisplayPageLayout.Grid2x2, 12,
            [
                new(0, DisplayPanelKind.Activity, new(Period: new(DisplayPeriodKind.Today))),
                new(1, DisplayPanelKind.LapTotals, new(Period: new(DisplayPeriodKind.Season), Rows: 24, Measure: DisplayLapMeasure.Laps, ColumnCount: 2)),
                new(2, DisplayPanelKind.Text, new(Text: "**Track closed** Saturday 6 December.\nTiming resumes *Sunday*."), "Notice"),
                new(3, DisplayPanelKind.Image, new(AssetId: DisplaySamples.Poster, Fit: DisplayImageFit.Fit))
            ], "This season")
        ]);

    /// <summary>Bytes for the anonymous asset proxy, so uploads show in the harness.</summary>
    public (byte[] Bytes, string ContentType)? AssetBytes(Guid id)
    {
        lock (_gate) return _assets.TryGetValue(id, out var asset) ? (asset.Bytes, asset.Asset.ContentType) : null;
    }

    /// <summary>Simulates another admin saving the display.</summary>
    public void SaveElsewhere(Guid id, Func<DisplayDraftDTO, DisplayDraftDTO> change)
    {
        lock (_gate)
        {
            var current = _displays[id];
            _displays[id] = current with { Version = current.Version + 1, Display = change(current.Display), UpdatedBy = "someone-else", UpdatedAtUtc = DateTimeOffset.UtcNow };
        }
    }

    private void Add(Guid id, DisplayDraftDTO draft, long version, bool isSeen)
    {
        var normalised = DisplayRules.Normalize(draft, out var errors) ?? throw new InvalidOperationException(string.Join(", ", errors.Keys));
        _displays[id] = new(id, version, WithIds(normalised, null), DateTimeOffset.UtcNow.AddHours(-5), "harness-admin", isSeen ? LastSeen : null);
    }

    private void Fail(string method)
    {
        lock (_gate)
            if (FailNext.Remove(method, out var exception)) throw exception;
    }

    public Task<IReadOnlyList<DisplaySummaryDTO>> ListAsync(Guid? facilityId, CancellationToken ct)
    {
        Fail(nameof(ListAsync));
        lock (_gate)
            return Task.FromResult<IReadOnlyList<DisplaySummaryDTO>>(_displays.Values
                .Where(d => facilityId is null || d.Display.FacilityId == facilityId)
                .OrderBy(d => d.Display.Name, StringComparer.Ordinal)
                .Select(d => new DisplaySummaryDTO(d.Id, d.Display.FacilityId, d.Display.Slug, d.Display.Name, d.Display.IsEnabled, d.Display.Pages.Count,
                    d.Version, d.UpdatedAtUtc, d.UpdatedBy, d.LastSeenUtc, ScreenAccess is { Networks.Count: > 0 } or { Key: not null }, ScreenAccess.Key)).ToList());
    }

    /// <summary>The access rule of <see cref="FacilityId"/>, the only facility here.</summary>
    public FacilityScreenAccessDTO ScreenAccess { get; private set; } = new(FacilityId, 0, [], null);

    public Task<FacilityScreenAccessDTO> GetFacilityAccessAsync(Guid facilityId, CancellationToken ct)
    {
        Fail(nameof(GetFacilityAccessAsync));
        return Task.FromResult(ScreenAccess);
    }

    public Task<FacilityScreenAccessDTO> UpdateFacilityAccessAsync(Guid facilityId, UpdateFacilityScreenAccessRequest request, CancellationToken ct)
    {
        Fail(nameof(UpdateFacilityAccessAsync));
        if (request.ExpectedVersion != ScreenAccess.Version) throw new DisplayUiException(409, DisplayErrorCodes.VersionConflict);
        var networks = DisplayNetworks.Normalize(request.Networks, out var errors);
        if (errors.Count > 0) throw new DisplayUiException(400, DisplayErrorCodes.Invalid, errors);
        var key = !request.UseKey ? null : request.NewKey ? DisplayNetworks.CreateKey() : ScreenAccess.Key ?? DisplayNetworks.CreateKey();
        return Task.FromResult(ScreenAccess = new(facilityId, ScreenAccess.Version + 1, networks, key, DateTimeOffset.UtcNow, "harness-admin"));
    }

    public Task<DisplayAdministrationDTO> GetAsync(Guid id, CancellationToken ct)
    {
        Fail(nameof(GetAsync));
        lock (_gate)
            return _displays.TryGetValue(id, out var display) ? Task.FromResult(display with { ScreenKey = ScreenAccess.Key }) : throw NotFound();
    }

    public Task<DisplayAdministrationDTO> CreateAsync(DisplayDraftDTO draft, CancellationToken ct)
    {
        Fail(nameof(CreateAsync));
        lock (_gate)
        {
            var normalised = Validate(draft, null);
            var id = Guid.NewGuid();
            var created = new DisplayAdministrationDTO(id, 1, WithIds(normalised, null), DateTimeOffset.UtcNow, "harness-admin");
            _displays[id] = created;
            return Task.FromResult(created);
        }
    }

    public Task<DisplayAdministrationDTO> UpdateAsync(Guid id, UpdateDisplayRequest request, CancellationToken ct)
    {
        Fail(nameof(UpdateAsync));
        lock (_gate)
        {
            Updates.Add(request);
            if (!_displays.TryGetValue(id, out var current)) throw NotFound();
            if (current.Version != request.ExpectedVersion) throw new DisplayUiException(409, DisplayErrorCodes.VersionConflict);
            var normalised = Validate(request.Display, id);
            var saved = current with
            {
                Version = current.Version + 1, Display = WithIds(normalised, current.Display), UpdatedAtUtc = DateTimeOffset.UtcNow, UpdatedBy = "harness-admin"
            };
            _displays[id] = saved;
            return Task.FromResult(saved);
        }
    }

    public Task DeleteAsync(Guid id, CancellationToken ct)
    {
        Fail(nameof(DeleteAsync));
        lock (_gate)
            if (!_displays.Remove(id)) throw NotFound();
        return Task.CompletedTask;
    }

    public Task<DisplayAdministrationDTO> DuplicateAsync(Guid id, DuplicateDisplayRequest request, CancellationToken ct)
    {
        Fail(nameof(DuplicateAsync));
        lock (_gate)
        {
            if (!_displays.TryGetValue(id, out var source)) throw NotFound();
            var draft = source.Display with { Slug = request.Slug, Name = request.Name ?? source.Display.Name + " (copy)", IsEnabled = false };
            var normalised = Validate(draft, null);
            var copyId = Guid.NewGuid();
            var copy = new DisplayAdministrationDTO(copyId, 1, WithIds(normalised, null), DateTimeOffset.UtcNow, "harness-admin");
            _displays[copyId] = copy;
            return Task.FromResult(copy);
        }
    }

    public Task<DisplayContentDTO> PreviewAsync(DisplayDraftDTO draft, CancellationToken ct)
    {
        Fail(nameof(PreviewAsync));
        lock (_gate)
        {
            Previews.Add(draft);
            var normalised = Validate(draft, null, slugCheck: false);
            return Task.FromResult(Compose(normalised));
        }
    }

    public Task<IReadOnlyList<DisplayAssetDTO>> ListAssetsAsync(CancellationToken ct)
    {
        Fail(nameof(ListAssetsAsync));
        lock (_gate)
            return Task.FromResult<IReadOnlyList<DisplayAssetDTO>>(_assets.Values.Select(a => a.Asset).OrderBy(a => a.Name, StringComparer.Ordinal).ToList());
    }

    public Task<DisplayAssetUploadDTO> UploadAssetAsync(UploadDisplayAssetRequest request, CancellationToken ct)
    {
        Fail(nameof(UploadAssetAsync));
        lock (_gate)
        {
            Uploads.Add(request);
            byte[] bytes;
            try { bytes = Convert.FromBase64String(request.Data[(request.Data.IndexOf(',') + 1)..]); }
            catch (FormatException) { throw Invalid("data", DisplayRules.Invalid); }
            if (bytes.Length == 0) throw Invalid("data", "empty");
            if (bytes.Length > DisplayLimits.MaximumAssetBytes) throw Invalid("data", "too_large");
            var type = bytes is [0x89, 0x50, 0x4E, 0x47, ..] ? DisplayContentTypes.Png
                : bytes is [0xFF, 0xD8, ..] ? DisplayContentTypes.Jpeg
                : Encoding.UTF8.GetString(bytes).Contains("<svg", StringComparison.Ordinal) ? DisplayContentTypes.Svg : null;
            if (type is null) throw Invalid("data", "unsupported_type");
            if (request.ContentType is { } declared && declared != type) throw Invalid("contentType", "mismatch");
            var sanitized = type == DisplayContentTypes.Svg && Encoding.UTF8.GetString(bytes).Contains("<script", StringComparison.OrdinalIgnoreCase);
            var asset = new DisplayAssetDTO(Guid.NewGuid(), request.Name.Trim(), type, bytes.Length, 300, 120, "sha", DateTimeOffset.UtcNow);
            _assets[asset.Id] = (asset, bytes);
            return Task.FromResult(new DisplayAssetUploadDTO(asset, sanitized, sanitized ? ["script"] : []));
        }
    }

    public Task<DisplayAssetDTO> RenameAssetAsync(Guid id, RenameDisplayAssetRequest request, CancellationToken ct)
    {
        Fail(nameof(RenameAssetAsync));
        lock (_gate)
        {
            if (!_assets.TryGetValue(id, out var asset)) throw NotFound();
            if (string.IsNullOrWhiteSpace(request.Name)) throw Invalid("name", DisplayRules.Required);
            var renamed = asset.Asset with { Name = request.Name.Trim() };
            _assets[id] = (renamed, asset.Bytes);
            return Task.FromResult(renamed);
        }
    }

    public Task DeleteAssetAsync(Guid id, CancellationToken ct)
    {
        Fail(nameof(DeleteAssetAsync));
        lock (_gate)
        {
            if (!_assets.ContainsKey(id)) throw NotFound();
            var users = _displays.Values.Where(d => DisplayRules.AssetIds(d.Display).Contains(id))
                .Select(d => new DisplayReferenceDTO(d.Id, d.Display.Slug, d.Display.Name)).ToList();
            if (users.Count > 0) throw new DisplayUiException(409, DisplayErrorCodes.AssetInUse, references: users);
            _assets.Remove(id);
        }
        return Task.CompletedTask;
    }

    private DisplayDraftDTO Validate(DisplayDraftDTO draft, Guid? self, bool slugCheck = true)
    {
        var normalised = DisplayRules.Normalize(draft, out var errors);
        var all = errors.ToDictionary(pair => pair.Key, pair => pair.Value);
        if (normalised is not null)
        {
            if (slugCheck && _displays.Values.Any(d => d.Id != self && d.Display.Slug == normalised.Slug)) all["slug"] = [DisplayRules.Taken];
            foreach (var (path, asset) in DisplayRules.AssetPaths(normalised))
                if (!_assets.ContainsKey(asset)) all[path] = [DisplayRules.NotFound];
        }
        if (all.Count > 0) throw new DisplayUiException(400, DisplayErrorCodes.Invalid, all);
        return normalised!;
    }

    /// <summary>Keeps page and panel ids the current version has; generates the others, as the API does.</summary>
    private static DisplayDraftDTO WithIds(DisplayDraftDTO draft, DisplayDraftDTO? current)
    {
        var pageIds = (current?.Pages ?? []).Select(p => p.Id).OfType<Guid>().ToHashSet();
        var panelIds = (current?.Pages ?? []).SelectMany(p => p.Panels).Select(p => p.Id).OfType<Guid>().ToHashSet();
        return draft with
        {
            Pages = draft.Pages.Select(page => page with
            {
                Id = page.Id is { } id && pageIds.Contains(id) ? id : Guid.NewGuid(),
                Panels = page.Panels.Select(panel => panel with { Id = panel.Id is { } pid && panelIds.Contains(pid) ? pid : Guid.NewGuid() }).ToArray()
            }).ToArray()
        };
    }

    private static DisplayUiException NotFound() => new(404, DisplayErrorCodes.NotFound);
    private static DisplayUiException Invalid(string field, string code) =>
        new(400, DisplayErrorCodes.Invalid, new Dictionary<string, string[]> { [field] = [code] });

    /// <summary>The draft with the sample data of each kind, as the preview endpoint composes it.</summary>
    public static DisplayContentDTO Compose(DisplayDraftDTO draft)
    {
        var now = DateTimeOffset.UtcNow;
        var sample = DisplaySamples.Content(now);
        var panels = sample.Pages.SelectMany(p => p.Panels).Where(p => p.Status == DisplayPanelStatus.Ok).GroupBy(p => p.Kind).ToDictionary(g => g.Key, g => g.First());
        var midnight = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        return new(Guid.Empty, 0, draft.Slug, draft.Name, draft.Theme, draft.Language, draft.RefreshSeconds, draft.TimeZone,
            new(draft.FacilityId, draft.FacilityId == FacilityId ? "Harness Arena" : null), draft.Header, draft.Footer with { SponsorAssetIds = draft.Footer.SponsorAssetIds ?? [] },
            draft.Pages.Select((page, p) => new DisplayContentPageDTO(page.Id ?? Placeholder(p, -1), p, page.Title, page.DurationSeconds, page.Layout,
                page.Panels.Select(panel =>
                {
                    var id = panel.Id ?? Placeholder(p, panel.Slot);
                    var period = panel.Settings.Period is { } set
                        ? set.Kind == DisplayPeriodKind.AllTime ? new DisplayResolvedPeriodDTO(set.Kind, null, null)
                        : set.Kind == DisplayPeriodKind.FixedWindow ? new DisplayResolvedPeriodDTO(set.Kind, set.FromUtc, set.ToUtc)
                        : new DisplayResolvedPeriodDTO(set.Kind, midnight, midnight.AddDays(1), set.Days, set.Kind is DisplayPeriodKind.Season or DisplayPeriodKind.PreviousSeason ? 2026 : null,
                            set.Kind is DisplayPeriodKind.Season or DisplayPeriodKind.PreviousSeason ? 2027 : null)
                        : null;
                    var item = panel.Settings.ItemId == LapItem ? "Lap" : null;
                    var basis = new DisplayContentPanelDTO(id, panel.Slot, panel.Kind, panel.Title, panel.Settings, DisplayPanelStatus.Ok, Period: period, ItemName: item);
                    if (panel.Kind is DisplayPanelKind.LatestResults or DisplayPanelKind.Leaderboard && item is null)
                        return basis with { Status = DisplayPanelStatus.NotConfigured, Reason = DisplayPanelStatusReason.ItemNotAtFacility };
                    return panel.Kind switch
                    {
                        DisplayPanelKind.LatestResults => basis with { LatestResults = new(panels[DisplayPanelKind.LatestResults].LatestResults!.Rows.Take(panel.Settings.Rows ?? 20).ToArray()) },
                        DisplayPanelKind.Leaderboard => basis with { Leaderboard = new(panels[DisplayPanelKind.Leaderboard].Leaderboard!.Rows.Take(panel.Settings.Rows ?? 10).ToArray()) },
                        DisplayPanelKind.LapTotals => basis with
                        {
                            LapTotals = new(true, panel.Settings.Measure ?? DisplayLapMeasure.Laps, panels[DisplayPanelKind.LapTotals].LapTotals!.Rows.Take(panel.Settings.Rows ?? 24).ToArray())
                        },
                        DisplayPanelKind.Activity when panel.Settings.Period?.Kind is DisplayPeriodKind.AllTime or DisplayPeriodKind.Season or DisplayPeriodKind.PreviousSeason =>
                            basis with { Status = DisplayPanelStatus.NotConfigured, Reason = DisplayPanelStatusReason.PeriodTooLong },
                        DisplayPanelKind.Activity => basis with { Activity = panels[DisplayPanelKind.Activity].Activity },
                        DisplayPanelKind.TrackMap => basis with { TrackMap = new([FacilityLiveSamples.Track]) },
                        DisplayPanelKind.Challenge => DisplaySamples.Challenge(basis, now),
                        DisplayPanelKind.Text => basis with { Text = new(panel.Settings.Text ?? "") },
                        DisplayPanelKind.Image => basis with { Image = new(panel.Settings.AssetId!.Value, panel.Settings.Fit ?? DisplayImageFit.Fit) },
                        _ => basis
                    };
                }).ToArray())).ToArray(),
            now, IsPreview: true);
    }

    private static Guid Placeholder(int page, int slot) => Guid.Parse($"00000000-0000-0000-{page + 1:x4}-{slot + 1:x12}");
}
