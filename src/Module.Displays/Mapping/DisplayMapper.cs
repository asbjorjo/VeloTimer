using System.Text.Json;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Displays.Model;

namespace VeloTime.Module.Displays.Mapping;

public static class DisplayMapper
{
    /// <summary>Panel settings are stored camelCase without nulls; enums use their string codes.</summary>
    public static readonly JsonSerializerOptions SettingsJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>PostgreSQL keeps microseconds; truncate so a returned value equals the stored one.</summary>
    public static DateTimeOffset Microseconds(DateTimeOffset value) =>
        new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);

    public static DisplayDraftDTO ToDraft(this Display d) => new(
        d.FacilityId, d.Slug, d.Name, d.IsEnabled, d.Theme, d.Language, d.TimeZone, d.SeasonStartMonth, d.SeasonEndMonth,
        d.RefreshSeconds, d.Header.ToDto(), d.Footer.ToDto(), d.Pages.ToDtos());

    public static DisplayAdministrationDTO ToAdministrationDto(this Display d) =>
        new(d.Id, d.Version, d.ToDraft(), d.UpdatedAtUtc, d.UpdatedBy);

    public static PublicDisplayDTO ToPublicDto(this Display d) => new(
        d.Id, d.Version, d.FacilityId, d.Slug, d.Name, d.Theme, d.Language, d.TimeZone, d.SeasonStartMonth,
        d.SeasonEndMonth, d.RefreshSeconds, d.Header.ToDto(), d.Footer.ToDto(), d.Pages.ToDtos(), d.UpdatedAtUtc);

    public static DisplayAssetDTO ToDto(this DisplayAsset a) =>
        new(a.Id, a.Name, a.ContentType, a.Bytes.Length, a.Width, a.Height, a.Sha256, a.UploadedAtUtc);

    public static DisplayHeaderDTO ToDto(this DisplayHeader h) =>
        new(h.Enabled, h.LeftAssetId, h.Title, h.TitleAssetId, h.Subtitle, h.RightAssetId, h.ShowClock, h.Style ?? DisplayBarStyle.Standard);

    public static DisplayFooterDTO ToDto(this DisplayFooter f) =>
        new(f.Enabled, f.Text, f.SponsorAssetIds.ToArray(), f.ShowUpdatedTime, f.ShowVeloTimeMark, f.Style ?? DisplayBarStyle.Standard,
            f.ShowNotices ?? true);

    private static IReadOnlyList<DisplayPageDTO> ToDtos(this IEnumerable<DisplayPage> pages) =>
        pages.OrderBy(p => p.Order).Select(p => new DisplayPageDTO(p.Layout, p.DurationSeconds,
            p.Panels.OrderBy(x => x.Slot).Select(x => new DisplayPanelDTO(x.Slot, x.Kind,
                JsonSerializer.Deserialize<DisplayPanelSettingsDTO>(x.Settings, SettingsJson)!, x.Title, x.Id)).ToArray(),
            p.Title, p.Id)).ToArray();

    /// <summary>Copies a normalised draft onto the display row (children are written separately).</summary>
    public static void Apply(this Display d, DisplayDraftDTO draft)
    {
        d.FacilityId = draft.FacilityId;
        d.Slug = draft.Slug;
        d.Name = draft.Name;
        d.IsEnabled = draft.IsEnabled;
        d.Theme = draft.Theme;
        d.Language = draft.Language;
        d.TimeZone = draft.TimeZone;
        d.SeasonStartMonth = draft.SeasonStartMonth;
        d.SeasonEndMonth = draft.SeasonEndMonth;
        d.RefreshSeconds = draft.RefreshSeconds;
        d.Header = new()
        {
            Enabled = draft.Header.Enabled, LeftAssetId = draft.Header.LeftAssetId, Title = draft.Header.Title,
            TitleAssetId = draft.Header.TitleAssetId, Subtitle = draft.Header.Subtitle,
            RightAssetId = draft.Header.RightAssetId, ShowClock = draft.Header.ShowClock,
            Style = draft.Header.Style
        };
        d.Footer = new()
        {
            Enabled = draft.Footer.Enabled, Text = draft.Footer.Text,
            SponsorAssetIds = (draft.Footer.SponsorAssetIds ?? []).ToList(),
            ShowUpdatedTime = draft.Footer.ShowUpdatedTime, ShowVeloTimeMark = draft.Footer.ShowVeloTimeMark,
            Style = draft.Footer.Style, ShowNotices = draft.Footer.ShowNotices
        };
    }

    /// <summary>
    /// New page and panel rows for a normalised draft. A supplied id is kept only when it is in
    /// <paramref name="reusableIds"/> (the display's current page and panel ids); others are generated.
    /// </summary>
    public static List<DisplayPage> ToPages(this DisplayDraftDTO draft, Guid displayId, IReadOnlySet<Guid> reusableIds)
    {
        Guid Id(Guid? supplied) => supplied is { } id && reusableIds.Contains(id) ? id : Guid.CreateVersion7();
        return draft.Pages.Select((page, order) =>
        {
            var pageId = Id(page.Id);
            return new DisplayPage
            {
                Id = pageId, DisplayId = displayId, Order = order, Title = page.Title, DurationSeconds = page.DurationSeconds,
                Layout = page.Layout,
                Panels = page.Panels.Select(panel => new DisplayPanel
                {
                    Id = Id(panel.Id), PageId = pageId, Slot = panel.Slot, Kind = panel.Kind,
                    Title = panel.Title, Settings = JsonSerializer.Serialize(panel.Settings, SettingsJson)
                }).ToList()
            };
        }).ToList();
    }
}
