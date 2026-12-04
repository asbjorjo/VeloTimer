using System.Globalization;
using System.Text;
using VeloTime.Module.Profiles.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Forces a 12- or 24-hour clock, or a numeric date format, onto a date/time culture without changing anything
/// else about it (month names, separators of the other part). Every shown time and date formats through
/// <see cref="EffectiveDisplaySettings.DateTimeCulture"/> with the standard "t", "T", "g" and "G"
/// and "d" specifiers, so rewriting the culture's patterns applies the choice everywhere.
/// </summary>
public static class ClockFormat
{
    /// <summary>Returns <paramref name="culture"/> itself for null (follow the culture), otherwise a read-only copy.</summary>
    public static CultureInfo WithHourCycle(CultureInfo culture, string? hourCycle)
    {
        if (hourCycle is null) return culture;
        if (!ProfileHourCycleCodes.IsSupportedPreference(hourCycle))
            throw new ArgumentOutOfRangeException(nameof(hourCycle), hourCycle, "Hour cycle must be null, 'h12' or 'h23'.");
        var twelveHour = hourCycle == ProfileHourCycleCodes.TwelveHour;
        var copy = (CultureInfo)culture.Clone();
        var format = copy.DateTimeFormat;
        format.ShortTimePattern = Rewrite(format.ShortTimePattern, twelveHour);
        format.LongTimePattern = Rewrite(format.LongTimePattern, twelveHour);
        if (twelveHour && (string.IsNullOrEmpty(format.AMDesignator) || string.IsNullOrEmpty(format.PMDesignator)))
        {
            // Cultures without a 12-hour tradition may have no designators; English ones are understood everywhere.
            format.AMDesignator = "AM";
            format.PMDesignator = "PM";
        }
        return CultureInfo.ReadOnly(copy);
    }

    /// <summary>
    /// Returns <paramref name="culture"/> itself for null (follow the culture), otherwise a read-only copy whose short
    /// date pattern is the chosen numeric format. Month names, long dates and the clock are untouched.
    /// </summary>
    public static CultureInfo WithDateFormat(CultureInfo culture, string? dateFormat)
    {
        if (dateFormat is null) return culture;
        if (!ProfileDateFormatCodes.IsSupportedPreference(dateFormat))
            throw new ArgumentOutOfRangeException(nameof(dateFormat), dateFormat, "Unsupported date format.");
        var copy = (CultureInfo)culture.Clone();
        copy.DateTimeFormat.ShortDatePattern = ShortDatePattern(dateFormat);
        return CultureInfo.ReadOnly(copy);
    }

    /// <summary>The .NET pattern for a date-format code. "/" is quoted, since unquoted it means the culture's separator.</summary>
    public static string ShortDatePattern(string dateFormat) => dateFormat.Replace("/", "'/'", StringComparison.Ordinal);

    /// <summary>Rewrites hour specifiers in a time pattern, leaving quoted literals untouched.</summary>
    public static string Rewrite(string pattern, bool twelveHour)
    {
        if (twelveHour ? !HasUnquoted(pattern, 'H') : !HasUnquoted(pattern, 'h') && !HasUnquoted(pattern, 't'))
            return pattern;

        var output = new StringBuilder(pattern.Length + 3);
        var hadDesignator = false;
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c is '\'' or '"')
            {
                var end = pattern.IndexOf(c, i + 1);
                end = end < 0 ? pattern.Length - 1 : end;
                output.Append(pattern, i, end - i + 1);
                i = end;
                continue;
            }
            if (c == '\\' && i + 1 < pattern.Length)
            {
                output.Append(pattern, i, 2);
                i++;
                continue;
            }
            if (c is 'h' or 'H')
            {
                var run = Run(pattern, i, c);
                // 12-hour times read "1:05 PM", 24-hour times "13:05" / "09:05".
                output.Append(twelveHour ? "h" : "HH");
                i += run - 1;
                continue;
            }
            if (c == 't')
            {
                hadDesignator = true;
                var run = Run(pattern, i, c);
                i += run - 1;
                if (twelveHour) output.Append("tt");
                continue;
            }
            output.Append(c);
        }

        var result = output.ToString();
        if (!twelveHour)
            return CollapseSpaces(result);
        return hadDesignator ? result : result.TrimEnd() + " tt";
    }

    private static int Run(string pattern, int start, char c)
    {
        var end = start;
        while (end < pattern.Length && pattern[end] == c) end++;
        return end - start;
    }

    private static bool HasUnquoted(string pattern, char wanted)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c is '\'' or '"')
            {
                var end = pattern.IndexOf(c, i + 1);
                if (end < 0) return false;
                i = end;
            }
            else if (c == '\\') i++;
            else if (c == wanted) return true;
        }
        return false;
    }

    // Removing an AM/PM designator leaves the space that separated it; trim it and any doubled spaces.
    private static string CollapseSpaces(string pattern)
    {
        var output = new StringBuilder(pattern.Length);
        foreach (var c in pattern.Trim())
        {
            if (char.IsWhiteSpace(c) && output.Length > 0 && char.IsWhiteSpace(output[^1])) continue;
            output.Append(c);
        }
        return output.ToString();
    }
}
