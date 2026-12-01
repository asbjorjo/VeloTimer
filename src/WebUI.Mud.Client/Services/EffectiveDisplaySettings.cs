using System.Globalization;
using UnitsNet;
using VeloTime.Module.Profiles.Interface;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Immutable boundary. Statistics API speeds are km/h; API distances are metres.</summary>
public sealed record EffectiveDisplaySettings(DisplayPreferenceDTO Preference, TimeZoneInfo? Zone, CultureInfo NumberCulture, CultureInfo DateTimeCulture)
{
    public static EffectiveDisplaySettings Unresolved { get; } = new(new("m", "km/h", "browser", null), null, CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);
    public bool IsReady => Zone is not null;
    public string DistanceUnit => Preference.DistanceUnit;
    public string SpeedUnit => Preference.SpeedUnit;
    public string ZoneLabel => Zone?.Id ?? "";
    public static EffectiveDisplaySettings Create(DisplayPreferenceDTO value, string browserZone, string browserLocale, CultureInfo? uiCulture = null)
    {
        if (!ProfileDateTimeCultureCodes.IsSupportedPreference(value.DateTimeCulture) ||
            !ProfileHourCycleCodes.IsSupportedPreference(value.HourCycle) ||
            !ProfileDateFormatCodes.IsSupportedPreference(value.DateFormat)) throw new PresentationValidationException("DisplaySettingsInvalid");
        if (value.TimeMode != "timeZone" && value.TimeZoneId is not null) throw new PresentationValidationException("DisplaySettingsInvalid");
        if (value.DistanceUnit is not ("m" or "ft") || value.SpeedUnit is not ("km/h" or "mph" or "m/s")) throw new PresentationValidationException("DisplaySettingsInvalid");
        var id = value.TimeMode switch { "utc" => "UTC", "browser" => browserZone, "timeZone" => value.TimeZoneId, _ => throw new PresentationValidationException("DisplaySettingsInvalid") };
        if (string.IsNullOrWhiteSpace(id)) throw new PresentationValidationException("DisplaySettingsInvalid");
        // Never use TimeZoneInfo.Local: it can be the server zone.
        var dateTimeCulture = value.DateTimeCulture switch
        {
            null => uiCulture ?? CultureInfo.CurrentUICulture,
            ProfileDateTimeCultureCodes.Browser => CultureInfo.GetCultureInfo(browserLocale),
            _ => CultureInfo.GetCultureInfo(value.DateTimeCulture)
        };
        return new(value, TimeZoneInfo.FindSystemTimeZoneById(id), CultureInfo.GetCultureInfo(browserLocale),
            ClockFormat.WithDateFormat(ClockFormat.WithHourCycle(dateTimeCulture, value.HourCycle), value.DateFormat));
    }
    public double DistanceFromMetres(double metres) => DistanceUnit == "ft" ? Length.FromMeters(metres).Feet : Length.FromMeters(metres).Meters;
    public double DistanceToMetres(double value) => DistanceUnit == "ft" ? Length.FromFeet(value).Meters : Length.FromMeters(value).Meters;
    public double SpeedFromKilometresPerHour(double value)
    {
        var speed = Speed.FromKilometersPerHour(value);
        return SpeedUnit switch { "mph" => speed.MilesPerHour, "m/s" => speed.MetersPerSecond, _ => speed.KilometersPerHour };
    }
    public double SpeedToKilometresPerHour(double value) => (SpeedUnit switch { "mph" => Speed.FromMilesPerHour(value), "m/s" => Speed.FromMetersPerSecond(value), _ => Speed.FromKilometersPerHour(value) }).KilometersPerHour;
    /// <summary>Distances over 10 km (10 mi when the rider shows feet) read in kilometres (miles) with one decimal; shorter ones stay in metres (feet).</summary>
    public const double LongDistanceThreshold = 10;
    /// <summary>Over 100 km (100 mi) the kilometres (miles) show without decimals.</summary>
    public const double WholeDistanceThreshold = 100;
    /// <summary>A distance as value and unit, for tiles that show the unit apart. See <see cref="Distance"/>.</summary>
    public (string Value, string Unit) DistanceParts(double metres, string format = "G")
    {
        var length = Length.FromMeters(metres);
        var (large, largeUnit) = DistanceUnit == "ft" ? (length.Miles, "mi") : (metres / 1000, "km");
        // Decide on the rounded value so the text never reads "10.0 km" while the number shown in metres would be over 10,000.
        var rounded = double.IsFinite(large) ? Math.Abs(Math.Round(large, 1)) : 0;
        if (rounded > WholeDistanceThreshold) return (Math.Round(large, MidpointRounding.AwayFromZero).ToString("N0", NumberCulture), largeUnit);
        if (rounded > LongDistanceThreshold) return (large.ToString("N1", NumberCulture), largeUnit);
        return (DistanceFromMetres(metres).ToString(format, NumberCulture), DistanceUnit);
    }
    /// <summary>A distance in the rider's unit; over 10 km (10 mi) it switches to kilometres (miles), whole numbers over 100.</summary>
    public string Distance(double metres, string format = "G") => DistanceParts(metres, format) is var (value, unit) ? $"{value} {unit}" : "";
    public string Duration(TimeSpan duration, int decimals = 3) => TimeFormat.Duration(duration, NumberCulture, decimals);
    public string StatisticsSpeed(double kmh) => $"{SpeedFromKilometresPerHour(kmh).ToString("N3", NumberCulture)} {SpeedUnit}";
    /// <summary>The <see cref="StatisticsSpeed"/> number without its unit, for table cells whose header names the unit.</summary>
    public string StatisticsSpeedValue(double kmh) => SpeedFromKilometresPerHour(kmh).ToString("N3", NumberCulture);
    public string SpeedDraft(double? kmh) => kmh.HasValue ? SpeedFromKilometresPerHour(kmh.Value).ToString("R", NumberCulture) : "";
    public bool TrySpeedDraft(string text, out double? kmh)
    {
        kmh = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text, NumberStyles.Float, NumberCulture, out var number) || !double.IsFinite(number) || number < 0) return false;
        var canonical = SpeedToKilometresPerHour(number);
        if (!double.IsFinite(canonical)) return false;
        kmh = canonical;
        return true;
    }
    public bool ValidDistance(double value, double minimumMetres = 0.001) => double.IsFinite(value) && double.IsFinite(DistanceToMetres(value)) && value >= DistanceFromMetres(minimumMetres);
    public DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Zone ?? throw new PresentationValidationException("DisplaySettingsLoading"));
    public DateTimeOffset Local(DateTime utc) => Local(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)));
    public string Timestamp(DateTimeOffset? instant) => instant.HasValue ? $"{Local(instant.Value).ToString("G", DateTimeCulture)} {Local(instant.Value).ToString("zzz", CultureInfo.InvariantCulture)} [{ZoneLabel}]" : "-";
    /// <summary>Date and short time in the display zone, for table cells; <see cref="Timestamp(DateTimeOffset?)"/> gives the full form.</summary>
    public string ShortTimestamp(DateTimeOffset instant) => Local(instant).ToString("g", DateTimeCulture);
    /// <summary>Short date and short time in the display zone, as separate parts for cells that stack them on narrow screens.</summary>
    public (string Date, string Time) ShortDateAndTime(DateTimeOffset instant)
    {
        var local = Local(instant);
        return (local.ToString("d", DateTimeCulture), local.ToString("t", DateTimeCulture));
    }
    public string Timestamp(DateTime? utc) => Timestamp(utc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc)) : null);
    public DateOnly CalendarDate(DateTimeOffset instant) => DateOnly.FromDateTime(Local(instant).DateTime);
    public TimeSpan[] Offsets(DateTime wall)
    {
        var zone = Zone ?? throw new PresentationValidationException("DisplaySettingsLoading");
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) throw new PresentationValidationException("LocalTimeGap");
        return zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).OrderDescending().ToArray() : [zone.GetUtcOffset(wall)];
    }
    public DateTimeOffset ToUtc(DateTime wall, TimeSpan? selectedOffset = null)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        var offsets = Offsets(wall);
        if (offsets.Length > 1 && (!selectedOffset.HasValue || !offsets.Contains(selectedOffset.Value))) throw new PresentationValidationException("LocalTimeRepeated");
        return new DateTimeOffset(wall, offsets.Length == 1 ? offsets[0] : selectedOffset!.Value).ToUniversalTime();
    }
    public UtcInstantRange DayRange(DateOnly day, TimeSpan? startOffset = null, TimeSpan? endOffset = null) => new(ToUtc(day.ToDateTime(TimeOnly.MinValue), startOffset), ToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), endOffset));
    public string RegistrationDescription(DateTimeOffset start, DateTimeOffset? end) => $"{Timestamp(start)} — {(end.HasValue ? Timestamp(end.Value.AddTicks(-1)) : "∞")}";
}

public sealed class PresentationValidationException(string resourceKey) : Exception(resourceKey)
{
    public string ResourceKey { get; } = resourceKey;
}

/// <summary>Untouched instants retain precision and repeated-hour offset. Wall edits clear the choice.</summary>
public sealed class ZonedInstantDraft
{
    public DateTime? Date { get; set; }
    public TimeSpan? Time { get; set; } = TimeSpan.Zero;
    public TimeSpan? Offset { get; set; }
    public bool NextDay { get; init; }
    private DateTimeOffset? _original;
    private DateTime? _originalWall;
    private TimeSpan? _originalOffset;
    public DateTime? Wall => Date.HasValue && Time.HasValue ? DateTime.SpecifyKind(Date.Value.Date.AddDays(NextDay ? 1 : 0).Add(Time.Value), DateTimeKind.Unspecified) : null;
    public void Changed() => Offset = Wall == _originalWall ? _originalOffset : null;
    public static ZonedInstantDraft FromInstant(DateTimeOffset instant, EffectiveDisplaySettings settings)
    {
        var local = settings.Local(instant);
        return new() { Date = local.Date, Time = local.TimeOfDay, Offset = local.Offset, _original = instant, _originalWall = local.DateTime, _originalOffset = local.Offset };
    }
    public DateTimeOffset Resolve(EffectiveDisplaySettings settings)
    {
        if (!Wall.HasValue) throw new PresentationValidationException("RequiredError");
        if (Wall == _originalWall && _original.HasValue && Offset == _originalOffset) return _original.Value.ToUniversalTime();
        return settings.ToUtc(Wall.Value, Offset);
    }
}

/// <summary>Captures editor units and exact stored SI value; untouched saves never round-trip conversions.</summary>
public sealed class DistanceEditorValue(double metres, EffectiveDisplaySettings settings)
{
    public EffectiveDisplaySettings Settings { get; } = settings;
    private readonly double _originalMetres = metres;
    private readonly double _originalDisplay = settings.DistanceFromMetres(metres);
    public double Value { get; set; } = settings.DistanceFromMetres(metres);
    public double Metres => Value == _originalDisplay ? _originalMetres :
        Value == Settings.DistanceFromMetres(0.001) ? 0.001 : Settings.DistanceToMetres(Value);
    public bool IsValid => Settings.ValidDistance(Value);
}
