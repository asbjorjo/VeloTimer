using System.Globalization;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// One format for elapsed times shown to riders: no leading zero groups, so a 17 s lap reads
/// "17.123", a kilometre "1:04.512" and a long effort "1:02:03.412". Digits beyond the shown
/// precision are truncated. The decimal separator follows the number culture.
/// </summary>
public static class TimeFormat
{
    public static string Duration(TimeSpan duration, CultureInfo culture, int decimals = 3)
    {
        if (decimals is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(decimals));
        var sign = duration < TimeSpan.Zero ? culture.NumberFormat.NegativeSign : "";
        var ticks = Math.Abs(duration.Ticks);
        // Truncate, never round: timing convention is that a shown time is never faster than measured.
        var unit = (long)Math.Pow(10, 7 - decimals);
        ticks = ticks / unit * unit;
        var value = TimeSpan.FromTicks(ticks);

        var fraction = decimals == 0
            ? ""
            : culture.NumberFormat.NumberDecimalSeparator +
              (value.Ticks % TimeSpan.TicksPerSecond / unit).ToString(new string('0', decimals), CultureInfo.InvariantCulture);
        var hours = (long)value.TotalHours;
        if (hours > 0)
            return FormattableString.Invariant($"{sign}{hours}:{value.Minutes:00}:{value.Seconds:00}{fraction}");
        if (value.Minutes > 0)
            return FormattableString.Invariant($"{sign}{value.Minutes}:{value.Seconds:00}{fraction}");
        return FormattableString.Invariant($"{sign}{value.Seconds}{fraction}");
    }
}
