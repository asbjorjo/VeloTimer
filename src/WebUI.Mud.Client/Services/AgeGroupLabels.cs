using Microsoft.Extensions.Localization;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Localized names of the ranking age groups (docs/ranking-groups-plan.md).</summary>
public static class AgeGroupLabels
{
    public static string Label(IStringLocalizer localizer, AgeGroup group) => group.Slug switch
    {
        "u17" => localizer["AgeGroupU17"].Value,
        "junior" => localizer["AgeGroupJunior"].Value,
        "u23" => localizer["AgeGroupU23"].Value,
        "senior" => localizer["AgeGroupSenior"].Value,
        _ when group.MaxAge is null => localizer["AgeGroupOver", group.MinAge].Value,
        _ => localizer["AgeGroupMasters", group.MinAge, group.MaxAge!.Value].Value
    };
}
