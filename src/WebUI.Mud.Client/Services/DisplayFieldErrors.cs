using Microsoft.Extensions.Localization;
using VeloTime.Module.Displays.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Localized messages for the Displays validation codes (<see cref="DisplayRules"/> and the asset upload codes),
/// keyed by the camelCase JSON path the API and <see cref="DisplayRules.Normalize"/> report.
/// </summary>
public static class DisplayFieldErrors
{
    public static string Message(IStringLocalizer L, string field, string code)
    {
        var name = Leaf(field);
        return code switch
        {
            DisplayRules.Required => L["RequiredError"],
            DisplayRules.TooLong => L["DisplaysFieldTooLong", MaximumLength(field)],
            DisplayRules.OutOfRange when Range(field) is { } range => L["DisplaysFieldOutOfRange", range.Minimum, range.Maximum],
            DisplayRules.OutOfRange => L["DisplaysFieldOutOfRangeGeneral"],
            DisplayRules.Invalid when name == "slug" => L["DisplaysSlugInvalid"],
            DisplayRules.Invalid when name == "timeZone" => L["DisplaysTimeZoneInvalid"],
            DisplayRules.Invalid when name == "data" => L["DisplaysUploadInvalid"],
            DisplayRules.NotAllowed => L["DisplaysFieldNotAllowed"],
            DisplayRules.Duplicate => L["DisplaysFieldDuplicate"],
            DisplayRules.TooMany when name == "pages" => L["DisplaysTooManyPages", DisplayLimits.MaximumPages],
            DisplayRules.TooMany when name == "sponsorAssetIds" => L["DisplaysTooManySponsors", DisplayLimits.MaximumSponsorAssets],
            DisplayRules.TooMany => L["DisplaysTooManyPanels"],
            DisplayRules.EndBeforeStart => L["DisplaysFieldEndBeforeStart"],
            DisplayRules.Taken => L["DisplaysSlugTaken"],
            DisplayRules.NotFound when name == "facilityId" => L["DisplaysFacilityNotFound"],
            DisplayRules.NotFound => L["DisplaysImageNotFound"],
            "empty" => L["DisplaysUploadEmpty"],
            "too_large" => L["DisplaysUploadTooLarge", DisplayLimits.MaximumAssetBytes / 1024 / 1024],
            "unsupported_type" => L["DisplaysUploadUnsupported"],
            "malformed" => L["DisplaysUploadMalformed"],
            "not_svg" => L["DisplaysUploadNotSvg"],
            "no_size" => L["DisplaysUploadNoSize"],
            "invalid_size" => L["DisplaysUploadInvalidSize", DisplayLimits.MaximumAssetDimension],
            "mismatch" => L["DisplaysUploadMismatch"],
            _ => L["DisplaysFieldInvalid"]
        };
    }

    /// <summary>The last property name of a path, e.g. <c>rows</c> for <c>pages[0].panels[1].settings.rows</c>.</summary>
    public static string Leaf(string field)
    {
        var name = field[(field.LastIndexOf('.') + 1)..];
        var bracket = name.IndexOf('[');
        return bracket >= 0 ? name[..bracket] : name;
    }

    private static int MaximumLength(string field) => Leaf(field) switch
    {
        "slug" => DisplayLimits.MaximumSlugLength,
        "subtitle" => DisplayLimits.MaximumSubtitleLength,
        "text" when field.StartsWith("footer.", StringComparison.Ordinal) => DisplayLimits.MaximumFooterTextLength,
        "text" => DisplayLimits.MaximumPanelTextLength,
        "timeZone" => DisplayLimits.MaximumTimeZoneLength,
        "title" => DisplayLimits.MaximumTitleLength,
        _ => DisplayLimits.MaximumNameLength
    };

    private static (int Minimum, int Maximum)? Range(string field) => Leaf(field) switch
    {
        "refreshSeconds" => (DisplayLimits.MinimumRefreshSeconds, DisplayLimits.MaximumRefreshSeconds),
        "durationSeconds" => (DisplayLimits.MinimumPageDurationSeconds, DisplayLimits.MaximumPageDurationSeconds),
        "seasonStartMonth" or "seasonEndMonth" => (1, 12),
        "highlightSeconds" => (0, DisplayLimits.MaximumHighlightSeconds),
        "seconds" => (0, DisplayLimits.MaximumThresholdSeconds),
        "columnCount" => (DisplayLimits.MinimumColumnCount, DisplayLimits.MaximumColumnCount),
        "days" => (1, DisplayLimits.MaximumLastNDays),
        _ => null
    };

}
