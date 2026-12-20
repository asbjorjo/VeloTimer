using VeloTime.Module.Displays.Interface;

namespace VeloTime.WebUI.Mud.Client.Components.Displays;

/// <summary>Column headers shared by the result panels. Speed carries the unit, since cells show only the number.</summary>
public static class DisplayColumns
{
    public static string Header(DisplayFormat format, DisplayResultColumn column) => column switch
    {
        DisplayResultColumn.Time => format["ScreenColumnTime"],
        DisplayResultColumn.Speed => format.SpeedUnit,
        DisplayResultColumn.Split => format["ScreenColumnSplit"],
        DisplayResultColumn.ClockTime => format["ScreenColumnClockTime"],
        DisplayResultColumn.DayBest => format["ScreenColumnDayBest"],
        DisplayResultColumn.LapsToday => format["ScreenColumnLapsToday"],
        _ => ""
    };
}
