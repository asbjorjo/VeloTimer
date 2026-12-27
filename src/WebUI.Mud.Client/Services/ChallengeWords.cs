using System.Globalization;
using Microsoft.Extensions.Localization;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Components.Ui;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>How the challenge pages word names, states, scores and field errors.</summary>
public static class ChallengeWords
{
    /// <summary>The name in the page's language.</summary>
    public static string Name(string english, string norwegian) => CultureInfo.CurrentUICulture.Name == "nb-NO" ? norwegian : english;

    public static StatusTone Tone(ChallengeState state) => state switch
    {
        ChallengeState.Upcoming => StatusTone.Info,
        ChallengeState.Running => StatusTone.Live,
        ChallengeState.Settling => StatusTone.Warning,
        ChallengeState.Final => StatusTone.Success,
        _ => StatusTone.Neutral
    };

    /// <summary>A score or goal with its unit.</summary>
    public static string Score(IStringLocalizer L, EffectiveDisplaySettings display, ChallengeMetric metric, double score) => metric switch
    {
        ChallengeMetric.Laps => L["ChallengesLapsValue", score.ToString("N0", display.NumberCulture)],
        ChallengeMetric.ActiveDays => L["ChallengesDaysValue", score.ToString("N0", display.NumberCulture)],
        ChallengeMetric.Distance => display.Distance(score, "N0"),
        _ => display.Duration(TimeSpan.FromSeconds(score))
    };

    public static string Trophy(IStringLocalizer L, ChallengeTrophyKind kind, int level) =>
        kind == ChallengeTrophyKind.Goal ? L["ChallengesGoalLevel", level] : L[$"ChallengesPlace{level}"];

    /// <summary>The message under a field, by its path and <see cref="ChallengeFieldCodes"/> value.</summary>
    public static string FieldError(IStringLocalizer L, string field, string code) => (field, code) switch
    {
        ("facilityIds", ChallengeFieldCodes.Required) => L["ChallengesFacilitiesRequired"],
        ("facilityIds", ChallengeFieldCodes.TooMany) => L["ChallengesFacilitiesTooMany", ChallengeLimits.MaximumFacilities],
        ("facilityIds", ChallengeFieldCodes.OtherSport) => L["ChallengesFacilitiesOtherSport"],
        ("facilityIds", ChallengeFieldCodes.NotFound) => L["ChallengesFacilitiesNotFound"],
        ("statisticsItemId", ChallengeFieldCodes.NotFound) => L["ChallengesItemNotFound"],
        ("to", ChallengeFieldCodes.EndsBeforeStart) => L["ChallengesEndsBeforeStart"],
        ("to", ChallengeFieldCodes.TooLong) => L["ChallengesPeriodTooLong", ChallengeLimits.MaximumDays],
        ("goals", _) => L["ChallengesGoalsInvalid"],
        ("timeZone", _) => L["DisplaysTimeZoneInvalid"],
        ("settlingHours", _) => L["ChallengesSettlingInvalid", ChallengeLimits.MaximumSettlingHours],
        ("enrolment", ChallengeFieldCodes.AlreadyEnded) => L["ChallengesAlreadyEnded"],
        (_, ChallengeFieldCodes.Required) => L["RequiredError"],
        (_, ChallengeFieldCodes.TooLong) => L["ChallengesTooLong", field.EndsWith("description", StringComparison.Ordinal)
            ? ChallengeLimits.MaximumDescriptionLength : ChallengeLimits.MaximumNameLength],
        _ => L["ChallengesFieldInvalid"]
    };
}
