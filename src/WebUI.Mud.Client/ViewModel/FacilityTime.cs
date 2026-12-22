using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>When and where a result was ridden, as shown with a rider's bests.</summary>
public static class FacilityTime
{
    /// <summary>
    /// The date and clock time where it was ridden: in the facility's time zone (the visitor's display zone when the
    /// facility is unknown), with the visitor's date format and 12/24-hour clock.
    /// </summary>
    public static (string Date, string Time) When(DateTimeOffset instant, Guid facilityId, IReadOnlyList<FacilityView> facilities,
        EffectiveDisplaySettings display)
    {
        var zone = IanaTimeZones.Find(facilities.FirstOrDefault(f => f.Id == facilityId)?.TimeZone) ?? display.Zone ?? TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        return (local.ToString("d", display.DateTimeCulture), local.ToString("t", display.DateTimeCulture));
    }

    public static string Name(Guid id, IReadOnlyList<FacilityView> facilities) => facilities.FirstOrDefault(f => f.Id == id)?.Name ?? "-";
}
