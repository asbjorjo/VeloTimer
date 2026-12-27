using System.Text.RegularExpressions;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.Module.Displays.Interface;

/// <summary>
/// Authoring validation and normalisation shared by the API and the admin editor. Keys are camelCase field paths
/// matching the JSON request (for example <c>pages[0].panels[1].settings.rows</c>); values are stable error codes
/// the UI localizes. Asset existence and slug uniqueness need storage and are checked by the API.
/// </summary>
public static partial class DisplayRules
{
    public const string Required = "required";
    public const string TooLong = "too_long";
    public const string Invalid = "invalid";
    public const string OutOfRange = "out_of_range";
    public const string NotAllowed = "not_allowed";
    public const string Duplicate = "duplicate";
    public const string TooMany = "too_many";
    public const string EndBeforeStart = "end_before_start";
    public const string Taken = "taken";
    public const string NotFound = "not_found";

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    public static bool IsValidSlug(string? slug) =>
        slug is { Length: > 0 and <= DisplayLimits.MaximumSlugLength } && SlugPattern().IsMatch(slug);

    /// <summary>Returns the normalised draft, or null with errors. Normalising a normalised draft is a no-op.</summary>
    public static DisplayDraftDTO? Normalize(DisplayDraftDTO? draft, out IReadOnlyDictionary<string, string[]> errors)
    {
        var e = new Dictionary<string, string[]>(StringComparer.Ordinal);
        errors = e;
        if (draft is null)
        {
            e[""] = [Required];
            return null;
        }

        if (draft.FacilityId == Guid.Empty) e["facilityId"] = [Required];
        var slug = draft.Slug?.Trim();
        if (string.IsNullOrEmpty(slug)) e["slug"] = [Required];
        else if (slug.Length > DisplayLimits.MaximumSlugLength) e["slug"] = [TooLong];
        else if (!IsValidSlug(slug)) e["slug"] = [Invalid];
        var name = Text(e, "name", draft.Name, DisplayLimits.MaximumNameLength, required: true);
        if (!Enum.IsDefined(draft.Theme)) e["theme"] = [Invalid];
        if (!Enum.IsDefined(draft.Language)) e["language"] = [Invalid];
        var timeZone = draft.TimeZone?.Trim();
        if (string.IsNullOrEmpty(timeZone)) e["timeZone"] = [Required];
        else if (timeZone.Length > DisplayLimits.MaximumTimeZoneLength || !IsIanaTimeZone(timeZone)) e["timeZone"] = [Invalid];
        Range(e, "seasonStartMonth", draft.SeasonStartMonth, 1, 12);
        Range(e, "seasonEndMonth", draft.SeasonEndMonth, 1, 12);
        Range(e, "refreshSeconds", draft.RefreshSeconds, DisplayLimits.MinimumRefreshSeconds, DisplayLimits.MaximumRefreshSeconds);

        var header = Header(e, draft.Header);
        var footer = Footer(e, draft.Footer);
        var pages = Pages(e, draft.Pages);

        if (e.Count > 0) return null;
        return draft with
        {
            Slug = slug!, Name = name!, TimeZone = timeZone!, Header = header!, Footer = footer!, Pages = pages!
        };
    }

    /// <summary>Every asset id the draft references, distinct, in first-use order.</summary>
    public static IReadOnlyList<Guid> AssetIds(DisplayDraftDTO draft)
    {
        var ids = new List<Guid?>
        {
            draft.Header?.LeftAssetId, draft.Header?.TitleAssetId, draft.Header?.RightAssetId
        };
        ids.AddRange((draft.Footer?.SponsorAssetIds ?? []).Select(id => (Guid?)id));
        ids.AddRange((draft.Pages ?? []).SelectMany(p => p.Panels ?? []).Select(p => p.Settings?.AssetId));
        return ids.Where(id => id is { } value && value != Guid.Empty).Select(id => id!.Value).Distinct().ToArray();
    }

    /// <summary>The JSON paths in a draft that reference an asset id, for field-level "not_found" errors.</summary>
    public static IEnumerable<(string Path, Guid AssetId)> AssetPaths(DisplayDraftDTO draft)
    {
        if (draft.Header?.LeftAssetId is { } left) yield return ("header.leftAssetId", left);
        if (draft.Header?.TitleAssetId is { } title) yield return ("header.titleAssetId", title);
        if (draft.Header?.RightAssetId is { } right) yield return ("header.rightAssetId", right);
        var sponsors = draft.Footer?.SponsorAssetIds ?? [];
        for (var i = 0; i < sponsors.Count; i++) yield return ($"footer.sponsorAssetIds[{i}]", sponsors[i]);
        var pages = draft.Pages ?? [];
        for (var p = 0; p < pages.Count; p++)
        {
            var panels = pages[p].Panels ?? [];
            for (var s = 0; s < panels.Count; s++)
                if (panels[s].Settings?.AssetId is { } asset) yield return ($"pages[{p}].panels[{s}].settings.assetId", asset);
        }
    }

    /// <summary>True for IANA ids the host knows (tzdata). Windows ids are refused.</summary>
    public static bool IsIanaTimeZone(string id)
    {
        if (id is "UTC" or "Etc/UTC") return true;
        if (!id.Contains('/') || id.Any(char.IsWhiteSpace)) return false;
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId;
    }

    private static DisplayHeaderDTO? Header(Dictionary<string, string[]> e, DisplayHeaderDTO? header)
    {
        if (header is null)
        {
            e["header"] = [Required];
            return null;
        }
        var title = Text(e, "header.title", header.Title, DisplayLimits.MaximumTitleLength, required: false);
        var subtitle = Text(e, "header.subtitle", header.Subtitle, DisplayLimits.MaximumSubtitleLength, required: false);
        Asset(e, "header.leftAssetId", header.LeftAssetId);
        Asset(e, "header.titleAssetId", header.TitleAssetId);
        Asset(e, "header.rightAssetId", header.RightAssetId);
        if (!Enum.IsDefined(header.Style)) e["header.style"] = [Invalid];
        return header with { Title = title, Subtitle = subtitle };
    }

    private static DisplayFooterDTO? Footer(Dictionary<string, string[]> e, DisplayFooterDTO? footer)
    {
        if (footer is null)
        {
            e["footer"] = [Required];
            return null;
        }
        var text = Text(e, "footer.text", footer.Text, DisplayLimits.MaximumFooterTextLength, required: false);
        if (!Enum.IsDefined(footer.Style)) e["footer.style"] = [Invalid];
        var sponsors = footer.SponsorAssetIds ?? [];
        if (sponsors.Count > DisplayLimits.MaximumSponsorAssets) e["footer.sponsorAssetIds"] = [TooMany];
        for (var i = 0; i < sponsors.Count; i++) Asset(e, $"footer.sponsorAssetIds[{i}]", sponsors[i]);
        return footer with { Text = text, SponsorAssetIds = sponsors.ToArray() };
    }

    private static IReadOnlyList<DisplayPageDTO>? Pages(Dictionary<string, string[]> e, IReadOnlyList<DisplayPageDTO>? pages)
    {
        if (pages is null)
        {
            e["pages"] = [Required];
            return null;
        }
        if (pages.Count > DisplayLimits.MaximumPages) e["pages"] = [TooMany];
        var pageIds = new HashSet<Guid>();
        var panelIds = new HashSet<Guid>();
        var result = new List<DisplayPageDTO>(pages.Count);
        for (var p = 0; p < pages.Count; p++)
        {
            var path = $"pages[{p}]";
            var page = pages[p];
            if (page is null)
            {
                e[path] = [Required];
                continue;
            }
            if (page.Id is { } pageId && (pageId == Guid.Empty || !pageIds.Add(pageId))) e[path + ".id"] = [Duplicate];
            var layoutValid = Enum.IsDefined(page.Layout);
            if (!layoutValid) e[path + ".layout"] = [Invalid];
            Range(e, path + ".durationSeconds", page.DurationSeconds,
                DisplayLimits.MinimumPageDurationSeconds, DisplayLimits.MaximumPageDurationSeconds);
            var title = Text(e, path + ".title", page.Title, DisplayLimits.MaximumTitleLength, required: false);

            var slots = layoutValid ? DisplayLimits.SlotCount(page.Layout) : int.MaxValue;
            var panels = page.Panels ?? [];
            if (panels.Count == 0) e[path + ".panels"] = [Required];
            else if (panels.Count > slots) e[path + ".panels"] = [TooMany];
            var usedSlots = new HashSet<int>();
            var normalised = new List<DisplayPanelDTO>(panels.Count);
            for (var s = 0; s < panels.Count; s++)
            {
                var panelPath = $"{path}.panels[{s}]";
                var panel = panels[s];
                if (panel is null)
                {
                    e[panelPath] = [Required];
                    continue;
                }
                if (panel.Id is { } panelId && (panelId == Guid.Empty || !panelIds.Add(panelId))) e[panelPath + ".id"] = [Duplicate];
                if (panel.Slot < 0 || panel.Slot >= slots) e[panelPath + ".slot"] = [OutOfRange];
                else if (!usedSlots.Add(panel.Slot)) e[panelPath + ".slot"] = [Duplicate];
                var panelTitle = Text(e, panelPath + ".title", panel.Title, DisplayLimits.MaximumTitleLength, required: false);
                var settings = Settings(e, panelPath, panel.Kind, panel.Settings);
                normalised.Add(panel with { Title = panelTitle, Settings = settings! });
            }
            result.Add(page with { Title = title, Panels = normalised.OrderBy(panel => panel.Slot).ToArray() });
        }
        return result;
    }

    private static DisplayPanelSettingsDTO? Settings(Dictionary<string, string[]> e, string panelPath, DisplayPanelKind kind,
        DisplayPanelSettingsDTO? settings)
    {
        if (!Enum.IsDefined(kind))
        {
            e[panelPath + ".kind"] = [Invalid];
            return settings;
        }
        var path = panelPath + ".settings";
        settings ??= new();
        var normalised = new DisplayPanelSettingsDTO(HideTitle: settings.HideTitle == true ? true : null);

        if (kind is DisplayPanelKind.LatestResults or DisplayPanelKind.Leaderboard)
        {
            if (settings.ItemId is not { } item || item == Guid.Empty) e[path + ".itemId"] = [Required];
            normalised = normalised with { ItemId = settings.ItemId };
        }
        if (kind is DisplayPanelKind.Leaderboard or DisplayPanelKind.LapTotals or DisplayPanelKind.Activity)
            normalised = normalised with { Period = Period(e, path + ".period", settings.Period) };
        if (DisplayLimits.Rows(kind) is { } rows)
        {
            var value = settings.Rows ?? rows.Default;
            Range(e, path + ".rows", value, rows.Minimum, rows.Maximum);
            normalised = normalised with { Rows = value };
        }
        if (kind is DisplayPanelKind.LatestResults or DisplayPanelKind.Leaderboard)
        {
            var columns = settings.Columns ?? [DisplayResultColumn.Time, DisplayResultColumn.Speed];
            if (columns.Count == 0) e[path + ".columns"] = [Required];
            else if (columns.Any(c => !Enum.IsDefined(c))) e[path + ".columns"] = [Invalid];
            else if (columns.Distinct().Count() != columns.Count) e[path + ".columns"] = [Duplicate];
            else if (kind == DisplayPanelKind.Leaderboard && columns.Any(DisplayColumnRules.LatestResultsOnly)) e[path + ".columns"] = [NotAllowed];
            normalised = normalised with
            {
                Columns = columns.ToArray(), Threshold = Threshold(e, path + ".threshold", settings.Threshold),
                ExcludeDernyPaced = settings.ExcludeDernyPaced == true ? true : null
            };
        }
        if (kind == DisplayPanelKind.LatestResults)
        {
            if (settings.HighlightSeconds is { } highlight) Range(e, path + ".highlightSeconds", highlight, 0, DisplayLimits.MaximumHighlightSeconds);
            normalised = normalised with
            {
                HighlightSeconds = settings.HighlightSeconds is 0 ? null : settings.HighlightSeconds,
                HideBestOfDay = settings.HideBestOfDay == true ? true : null
            };
        }
        if (kind == DisplayPanelKind.TrackMap && settings.RiderValues is { Count: > 0 } values)
        {
            if (values.Any(value => !Enum.IsDefined(value))) e[path + ".riderValues"] = [Invalid];
            else if (values.Distinct().Count() != values.Count) e[path + ".riderValues"] = [Duplicate];
            normalised = normalised with { RiderValues = values.ToArray() };
            if (values.Contains(DisplayRiderValue.Time))
            {
                if (settings.ItemId is not { } item || item == Guid.Empty) e[path + ".itemId"] = [Required];
                normalised = normalised with { ItemId = settings.ItemId };
            }
        }
        if (kind is DisplayPanelKind.LapTotals or DisplayPanelKind.Challenge)
        {
            var columnCount = settings.ColumnCount ?? 1;
            Range(e, path + ".columnCount", columnCount, DisplayLimits.MinimumColumnCount, DisplayLimits.MaximumColumnCount);
            normalised = normalised with { ColumnCount = columnCount };
        }
        if (kind == DisplayPanelKind.Challenge)
        {
            if (settings.ChallengeId is not { } challenge || challenge == Guid.Empty) e[path + ".challengeId"] = [Required];
            var view = settings.ChallengeView ?? DisplayChallengeView.Ranking;
            if (!Enum.IsDefined(view)) e[path + ".challengeView"] = [Invalid];
            normalised = normalised with { ChallengeId = settings.ChallengeId, ChallengeView = view, ChallengeTeams = settings.ChallengeTeams == true ? true : null };
        }
        if (kind == DisplayPanelKind.LapTotals)
        {
            var measure = settings.Measure ?? DisplayLapMeasure.Laps;
            if (!Enum.IsDefined(measure)) e[path + ".measure"] = [Invalid];
            normalised = normalised with { Measure = measure };
        }
        if (kind == DisplayPanelKind.Text)
            normalised = normalised with { Text = Text(e, path + ".text", settings.Text, DisplayLimits.MaximumPanelTextLength, required: true, trim: false) };
        if (kind == DisplayPanelKind.Image)
        {
            if (settings.AssetId is not { } asset || asset == Guid.Empty) e[path + ".assetId"] = [Required];
            var fit = settings.Fit ?? DisplayImageFit.Fit;
            if (!Enum.IsDefined(fit)) e[path + ".fit"] = [Invalid];
            normalised = normalised with { AssetId = settings.AssetId, Fit = fit };
        }
        return normalised;
    }

    /// <summary>Optional; seconds are rounded to milliseconds and must be above 0 and at most a day.</summary>
    private static DisplayThresholdDTO? Threshold(Dictionary<string, string[]> e, string path, DisplayThresholdDTO? threshold)
    {
        if (threshold is null) return null;
        if (!Enum.IsDefined(threshold.Direction)) e[path + ".direction"] = [Invalid];
        if (!double.IsFinite(threshold.Seconds))
        {
            e[path + ".seconds"] = [Invalid];
            return threshold;
        }
        var seconds = Math.Round(threshold.Seconds, 3, MidpointRounding.AwayFromZero);
        if (seconds <= 0 || seconds > DisplayLimits.MaximumThresholdSeconds) e[path + ".seconds"] = [OutOfRange];
        return threshold with { Seconds = seconds };
    }

    private static DisplayPeriodDTO? Period(Dictionary<string, string[]> e, string path, DisplayPeriodDTO? period)
    {
        if (period is null)
        {
            e[path] = [Required];
            return null;
        }
        if (!Enum.IsDefined(period.Kind))
        {
            e[path + ".kind"] = [Invalid];
            return period;
        }
        switch (period.Kind)
        {
            case DisplayPeriodKind.LastNDays:
                if (period.Days is not { } days) e[path + ".days"] = [Required];
                else Range(e, path + ".days", days, 1, DisplayLimits.MaximumLastNDays);
                return new(period.Kind, Days: period.Days);
            case DisplayPeriodKind.FixedWindow:
                if (period.FromUtc is null) e[path + ".fromUtc"] = [Required];
                if (period.ToUtc is null) e[path + ".toUtc"] = [Required];
                var from = period.FromUtc?.ToUniversalTime();
                var to = period.ToUtc?.ToUniversalTime();
                if (from is { } f && to is { } t && t <= f) e[path + ".toUtc"] = [EndBeforeStart];
                return new(period.Kind, FromUtc: from, ToUtc: to);
            default:
                return new(period.Kind);
        }
    }

    private static void Asset(Dictionary<string, string[]> e, string path, Guid? id)
    {
        if (id == Guid.Empty) e[path] = [Invalid];
    }

    private static string? Text(Dictionary<string, string[]> e, string path, string? value, int maximum, bool required, bool trim = true)
    {
        var text = trim ? value?.Trim() : value;
        if (string.IsNullOrWhiteSpace(text))
        {
            if (required) e[path] = [Required];
            return null;
        }
        if (text.Length > maximum) e[path] = [TooLong];
        return text;
    }

    private static void Range(Dictionary<string, string[]> e, string path, int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum) e[path] = [OutOfRange];
    }
}
