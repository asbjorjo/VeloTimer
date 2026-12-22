using System.Globalization;
using Microsoft.Extensions.Localization;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Display helpers for the rider session pages; units and time zones come from the rider's display settings.</summary>
public static class RiderSessionFormat
{
    /// <summary>A result time: "m:ss.fff" below an hour, "h:mm:ss.fff" above.</summary>
    public static string Result(TimeSpan value) =>
        value.ToString(value.TotalHours >= 1 ? @"h\:mm\:ss\.fff" : @"m\:ss\.fff", CultureInfo.InvariantCulture);

    /// <summary>A span of riding: "h:mm:ss".</summary>
    public static string Span(TimeSpan value) =>
        $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}";

    public static string Speed(EffectiveDisplaySettings display, double? metresPerSecond) =>
        metresPerSecond is { } speed && double.IsFinite(speed) ? display.StatisticsSpeed(speed * 3.6) : "-";

    /// <summary>Average power in whole watts: "253 W", or "-" without power data.</summary>
    public static string Power(EffectiveDisplaySettings display, double? watts) =>
        watts is { } value && double.IsFinite(value) ? $"{value.ToString("N0", display.NumberCulture)} W" : "-";

    /// <summary>What a power best was held for: "Peak (1 s)", "15 s", "5 min".</summary>
    public static string PowerDuration(TimeSpan duration, IStringLocalizer localizer) => duration.TotalSeconds switch
    {
        <= 1 => localizer["PowerPeakSecond"],
        < 60 => $"{(int)duration.TotalSeconds} s",
        _ => $"{(int)duration.TotalMinutes} min"
    };

    /// <summary>A fixed gear as metres per crank revolution and gear inches (that distance over pi): "7.39 m · 92.6″".</summary>
    public static string Gear(EffectiveDisplaySettings display, double developmentMetres) =>
        $"{developmentMetres.ToString("N2", display.NumberCulture)} m · {(developmentMetres / Math.PI / 0.0254).ToString("N1", display.NumberCulture)}″";

    public static string Distance(EffectiveDisplaySettings display, double metres) => display.Distance(metres, "N0");

    /// <summary>Intermediate times, each with its distance from the start when known: "100 m 6.123 · 150 m 9.010".</summary>
    public static string Intermediates(EffectiveDisplaySettings display, IReadOnlyList<StatisticsIntermediateTimeDTO>? intermediates) =>
        intermediates is not { Count: > 0 } ? "-" : string.Join(" · ", intermediates.Select(intermediate =>
            intermediate.DistanceMetres is { } metres
                ? $"{Distance(display, metres)} {Result(intermediate.Elapsed)}"
                : Result(intermediate.Elapsed)));

    /// <summary>A sprint drop-off: speed lost as a percentage ("2.9 %", negative when faster at the end), with the time
    /// difference when known ("2.9 % (+0.200 s)").</summary>
    public static string DropOff(EffectiveDisplaySettings display, double? dropOff, TimeSpan? difference)
    {
        if (dropOff is not { } fraction || !double.IsFinite(fraction)) return "-";
        var percent = fraction.ToString("P1", display.NumberCulture);
        if (difference is not { } time) return percent;
        var sign = time < TimeSpan.Zero ? "-" : "+";
        return $"{percent} ({sign}{Math.Abs(time.TotalSeconds).ToString("N3", display.NumberCulture)} s)";
    }

    public static string Day(EffectiveDisplaySettings display, DateTimeOffset instant) =>
        display.Local(instant).ToString("D", display.DateTimeCulture);

    public static string Clock(EffectiveDisplaySettings display, DateTimeOffset instant) =>
        display.Local(instant).ToString("T", display.DateTimeCulture);

    /// <summary>The items to show: the rider's saved choice where it covers this session, otherwise every item ridden.</summary>
    public static IReadOnlyList<Guid> Shown(IReadOnlyList<Guid> saved, IEnumerable<Guid> ridden)
    {
        var inSession = ridden.ToList();
        var chosen = saved.Where(inSession.Contains).ToList();
        return chosen.Count > 0 ? chosen : inSession;
    }

    /// <summary>
    /// The rider's new saved choice after changing the items shown for one session: the session's chosen items in
    /// session order, then earlier choices for items this session does not have, so other sessions keep theirs.
    /// </summary>
    public static IReadOnlyList<Guid> Save(IReadOnlyList<Guid> saved, IReadOnlyList<Guid> ridden, IReadOnlyCollection<Guid> shown) =>
        ridden.Where(shown.Contains).Concat(saved.Where(id => !ridden.Contains(id))).ToList();

    public static string InvalidReasonKey(StatisticsEntryInvalidReason reason) => $"StatisticsInvalidReason{reason}";
}
