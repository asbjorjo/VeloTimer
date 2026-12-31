using System.Globalization;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export;

/// <summary>An activity's title and description.</summary>
public sealed record ExportActivityTexts(string Name, string Description);

/// <summary>
/// Writes the activity title and description when Export sends or updates an activity itself (docs/session-export-plan.md,
/// phase 3), in the rider's language and units. It matches what the session page writes for a manual send
/// (WebUI.Mud.Client Sessions/Detail.razor ExportName and ExportDescription): the same strings, distance and speed
/// formats, and fastest flying 500 m and 1 km.
/// </summary>
public static class ExportActivityText
{
    public static readonly IReadOnlyList<double> FlyingDistances = [500, 1000];
    /// <summary>The temperature source of a hall's typical value, entered by an admin rather than measured.</summary>
    internal const string TypicalTemperature = "Typical";
    /// <summary>The temperature source of a sensor at the track.</summary>
    internal const string SensorTemperature = "FacilitySensor";
    /// <summary>The environment of a facility in the open, where the weather is the air at the track.</summary>
    internal const string OutdoorEnvironment = "Outdoor";
    private static readonly TimeSpan MovingPause = TimeSpan.FromMinutes(2);

    /// <param name="device">The session's device data: with recordings, a line names the device and the channels it
    /// recorded (api/export-contract.md "Device data").</param>
    /// <param name="conditions">The conditions during the session, for the conditions line ("Conditions").</param>
    public static ExportActivityTexts Build(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples, string? facilityName,
        ExportTextSettings text, SessionDeviceDataDTO? device = null, RiderSessionConditionsDTO? conditions = null)
    {
        var strings = StringsFor(text);
        return Build(session, samples, facilityName, text, strings, DeviceLine(device, strings), conditions);
    }

    /// <summary>
    /// The texts for an activity already on the service, after a recompute: the timing text follows the session, the device
    /// line stays as it was sent (api/export-contract.md "Device data"). Strava keeps the uploaded file, so a recording added
    /// or deleted since does not change what the activity holds; the line (or its absence) is read back from
    /// <paramref name="sentDescription"/>, the description the activity carries, and written in the rider's current language. The conditions line follows <paramref name="conditions"/>, as the timing does.
    /// </summary>
    public static ExportActivityTexts Rebuild(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples, string? facilityName,
        ExportTextSettings text, string? sentDescription, RiderSessionConditionsDTO? conditions = null)
    {
        var strings = StringsFor(text);
        return Build(session, samples, facilityName, text, strings, SentDeviceLine(sentDescription, strings), conditions);
    }

    private static ExportActivityTexts Build(RiderSessionSummaryDTO session, RiderSessionSamplesDTO samples, string? facilityName,
        ExportTextSettings text, Strings strings, string? deviceLine, RiderSessionConditionsDTO? conditions)
    {
        var culture = Culture(text.NumberLocale);
        var feet = text.DistanceUnit == "ft";
        var skating = Enum.TryParse<SportType>(session.Sport, out var sport)
            && sport is SportType.LongTrackSkating or SportType.ShortTrackSkating or SportType.InlineSkating;
        var name = string.IsNullOrWhiteSpace(facilityName)
            ? (skating ? strings.NameNoFacilitySkating : strings.NameNoFacility)
            : string.Format(culture, skating ? strings.NameSkating : strings.Name, facilityName.Trim());

        var lines = new List<string>
        {
            $"{strings.Distance}: {Distance(session.DistanceMetres, feet, culture)}",
            $"{strings.MovingTime}: {Span(session.MovingTime)}",
            $"{strings.AverageSpeed}: {Speed(session.AverageSpeed, text.SpeedUnit, culture)}",
            $"{strings.TopSpeed}: {Speed(session.MaxSpeed, text.SpeedUnit, culture)}",
        };
        foreach (var metres in FlyingDistances)
            if (FastestFlying(samples.Samples, metres) is { } flying)
                lines.Add($"{string.Format(culture, strings.FastestFlying, Distance(metres, feet, culture))}: {Result(flying.Time)} ({Speed(flying.Speed, text.SpeedUnit, culture)})");
        if (deviceLine is not null) lines.Add(deviceLine);
        if (ConditionsLine(conditions, strings, culture) is { } conditionsLine) lines.Add(conditionsLine);
        lines.Add("");
        lines.Add(strings.TimedBy);
        return new(Clip(name, ExportLimits.MaximumNameLength), Clip(string.Join("\n", lines), ExportLimits.MaximumDescriptionLength));
    }

    /// <summary>A result time: "m:ss.fff" below an hour, "h:mm:ss.fff" above (WebUI RiderSessionFormat.Result).</summary>
    public static string Result(TimeSpan value) =>
        value.ToString(value.TotalHours >= 1 ? @"h\:mm\:ss\.fff" : @"m\:ss\.fff", CultureInfo.InvariantCulture);

    /// <summary>A span of riding: "h:mm:ss" (WebUI RiderSessionFormat.Span).</summary>
    public static string Span(TimeSpan value) => $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}";

    /// <summary>Speed in the rider's unit with three decimals (WebUI EffectiveDisplaySettings.StatisticsSpeed).</summary>
    public static string Speed(double? metresPerSecond, string unit, CultureInfo culture)
    {
        if (metresPerSecond is not { } speed || !double.IsFinite(speed)) return "-";
        var value = unit switch { "mph" => speed * 3600 / 1609.344, "m/s" => speed, _ => speed * 3.6 };
        return $"{value.ToString("N3", culture)} {unit}";
    }

    /// <summary>Metres or feet, switching to km or miles above 10 (WebUI DistanceFormat.Parts with format N0).</summary>
    public static string Distance(double metres, bool feet, CultureInfo culture)
    {
        var (large, largeUnit) = feet ? (metres / 1609.344, "mi") : (metres / 1000, "km");
        var rounded = double.IsFinite(large) ? Math.Abs(Math.Round(large, 1)) : 0;
        if (rounded > 100) return $"{Math.Round(large, MidpointRounding.AwayFromZero).ToString("N0", culture)} {largeUnit}";
        if (rounded > 10) return $"{large.ToString("N1", culture)} {largeUnit}";
        return $"{(feet ? metres / 0.3048 : metres).ToString("N0", culture)} {(feet ? "ft" : "m")}";
    }

    /// <summary>
    /// The fastest run of consecutive moving samples covering at least <paramref name="metres"/> without crossing a pause
    /// (WebUI RiderSessionExtras.FastestFlying): its average speed over exactly the target distance.
    /// </summary>
    public static (TimeSpan Time, double Speed)? FastestFlying(IEnumerable<RiderSessionSampleDTO> samples, double metres)
    {
        (TimeSpan Time, double Speed)? best = null;
        var window = new Queue<RiderSessionSampleDTO>();
        double distance = 0, seconds = 0;
        DateTimeOffset? previousEnd = null;
        foreach (var sample in samples.OrderBy(s => s.TimeStart))
        {
            var moving = sample.Duration > TimeSpan.Zero && sample.Duration < MovingPause
                && sample.DistanceMetres > 0 && double.IsFinite(sample.DistanceMetres);
            if (!moving || (previousEnd is { } end && sample.TimeStart != end))
            {
                window.Clear();
                distance = seconds = 0;
            }
            previousEnd = sample.TimeEnd;
            if (!moving) continue;
            window.Enqueue(sample);
            distance += sample.DistanceMetres;
            seconds += sample.Duration.TotalSeconds;
            while (window.Count > 1 && distance - window.Peek().DistanceMetres >= metres)
            {
                var first = window.Dequeue();
                distance -= first.DistanceMetres;
                seconds -= first.Duration.TotalSeconds;
            }
            if (distance < metres) continue;
            var speed = distance / seconds;
            if (best is null || speed > best.Value.Speed) best = (TimeSpan.FromSeconds(metres / speed), speed);
        }
        return best;
    }

    /// <summary>
    /// "Conditions: 21.4 °C, humidity 45 %, 1,013 hPa, air density 1.184 kg/m³. Weather data: MET Norway (CC BY 4.0)" (WebUI
    /// ExportConditionsLine): what is known of the air riders met, saying so when it rests on the hall's typical values,
    /// with the credit MET Norway's licence asks for; null when nothing is known.
    /// </summary>
    private static string? ConditionsLine(RiderSessionConditionsDTO? conditions, Strings strings, CultureInfo culture)
    {
        if (conditions is null) return null;
        var parts = new List<string>();
        if (conditions.Temperature is { } kelvin)
        {
            var celsius = Math.Round(kelvin - 273.15, 1, MidpointRounding.AwayFromZero);
            var value = (celsius < 0 ? "−" : "") + Math.Abs(celsius).ToString("N1", culture);
            parts.Add(string.Format(culture, conditions.TemperatureSource == TypicalTemperature ? strings.TypicalTemperature : "{0} °C", value));
            // Indoors an unmeasured humidity is assumed, which shows only as an estimated density (or none to tell by).
            if (conditions.RelativeHumidity is { } humidity
                && conditions is { Environment: OutdoorEnvironment } or { AirDensity: not null, AirDensityEstimated: false })
                parts.Add(string.Format(culture, strings.Humidity, (humidity * 100).ToString("N0", culture)));
        }
        if (conditions.Pressure is { } pressure) parts.Add($"{(pressure / 100).ToString("N0", culture)} hPa");
        if (conditions.AirDensity is { } density)
            parts.Add(string.Format(culture, conditions.AirDensityEstimated ? strings.EstimatedDensity : strings.Density, density.ToString("N3", culture)));
        return parts.Count == 0 ? null : string.Format(culture, strings.Conditions, string.Join(", ", parts));
    }

    /// <summary>
    /// "Heart rate and power: Garmin Fenix 8": the channels the device samples have (heart rate, power, cadence) and the
    /// recordings' device names; null without recordings or without any of those channels. No calibration figures.
    /// </summary>
    private static string? DeviceLine(SessionDeviceDataDTO? device, Strings strings)
    {
        if (device is not { Recordings.Count: > 0 }) return null;
        var channels = (device.Samples.Any(s => s.HeartRate is not null) ? Channel.HeartRate : 0)
            | (device.Samples.Any(s => s.Power is not null) ? Channel.Power : 0)
            | (device.Samples.Any(s => s.Cadence is not null) ? Channel.Cadence : 0);
        var names = device.Recordings.Select(r => r.DeviceName?.Trim()).Where(n => !string.IsNullOrEmpty(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return DeviceLine(channels, names.Count > 0 ? string.Join(", ", names) : null, strings);
    }

    private static string? DeviceLine(Channel channels, string? deviceNames, Strings strings)
    {
        var list = new List<string>();
        if (channels.HasFlag(Channel.HeartRate)) list.Add(strings.HeartRate);
        if (channels.HasFlag(Channel.Power)) list.Add(strings.Power);
        if (channels.HasFlag(Channel.Cadence)) list.Add(strings.Cadence);
        if (list.Count == 0) return null;
        // "Heart rate, power and cadence": the first as written, the rest in lower case.
        var named = list.Select((channel, index) => index == 0 ? channel : channel.ToLowerInvariant()).ToList();
        var joined = named.Count == 1 ? named[0] : $"{string.Join(", ", named[..^1])} {strings.And} {named[^1]}";
        return $"{joined}: {deviceNames ?? strings.UnnamedDevice}";
    }

    /// <summary>
    /// The device line of a description Export or the session page wrote (in either language), written again in
    /// <paramref name="strings"/>; null when it has none. A device line is the only line whose label is a list of the
    /// channel names in their fixed order (heart rate, power, cadence).
    /// </summary>
    private static string? SentDeviceLine(string? description, Strings strings)
    {
        if (string.IsNullOrEmpty(description)) return null;
        foreach (var line in description.Split('\n'))
        {
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            if (colon <= 0) continue;
            var label = line[..colon];
            var names = line[(colon + 2)..];
            foreach (var written in new[] { English, Norwegian })
            {
                if (Channels(label, written) is not { } channels) continue;
                return DeviceLine(channels, names == written.UnnamedDevice ? null : names, strings);
            }
        }
        return null;
    }

    /// <summary>The channels a device line label lists ("Heart rate, power and cadence"), or null when it is no such label.</summary>
    private static Channel? Channels(string label, Strings strings)
    {
        var and = $" {strings.And} ";
        var last = label.LastIndexOf(and, StringComparison.Ordinal);
        string[] parts = last < 0 ? [label] : [.. label[..last].Split(", "), label[(last + and.Length)..]];
        Channel channels = 0;
        var previous = 0;
        foreach (var part in parts)
        {
            Channel channel;
            if (part.Equals(strings.HeartRate, StringComparison.OrdinalIgnoreCase)) channel = Channel.HeartRate;
            else if (part.Equals(strings.Power, StringComparison.OrdinalIgnoreCase)) channel = Channel.Power;
            else if (part.Equals(strings.Cadence, StringComparison.OrdinalIgnoreCase)) channel = Channel.Cadence;
            else return null;
            if ((int)channel <= previous) return null;
            previous = (int)channel;
            channels |= channel;
        }
        return channels;
    }

    [Flags]
    private enum Channel { HeartRate = 1, Power = 2, Cadence = 4 }

    private static Strings StringsFor(ExportTextSettings text) =>
        text.Language.StartsWith("nb", StringComparison.OrdinalIgnoreCase) ? Norwegian : English;

    private static CultureInfo Culture(string locale)
    {
        try { return CultureInfo.GetCultureInfo(locale); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..length];

    private sealed record Strings(string Name, string NameNoFacility, string NameSkating, string NameNoFacilitySkating, string Distance,
        string MovingTime, string AverageSpeed, string TopSpeed, string FastestFlying, string TimedBy,
        string HeartRate, string Power, string Cadence, string And, string UnnamedDevice,
        string Conditions, string TypicalTemperature, string Humidity, string Density, string EstimatedDensity);

    // The WebUI's SharedResource strings for the same keys (ExportActivityName*, Distance, Session*, ExportTimedBy, and
    // ExportDeviceHeartRate, ExportDevicePower, ExportDeviceCadence, ExportDeviceAnd, ExportDeviceUnnamed, and ExportConditions*).
    private static readonly Strings English = new("Track session at {0}", "Track session", "Skating session at {0}", "Skating session",
        "Distance", "Moving time", "Average speed", "Top speed", "Fastest flying {0}", "Timed by VeloTime",
        "Heart rate", "Power", "Cadence", "and", "unnamed device",
        "Conditions: {0}. Weather data: MET Norway (CC BY 4.0)", "{0} °C (typical)", "humidity {0} %", "air density {0} kg/m³", "air density {0} kg/m³ (estimated)");
    private static readonly Strings Norwegian = new("Baneøkt på {0}", "Baneøkt", "Skøyteøkt på {0}", "Skøyteøkt",
        "Distanse", "Tid i bevegelse", "Snittfart", "Toppfart", "Raskeste flygende {0}", "Tidtatt av VeloTime",
        "Puls", "Effekt", "Tråkkfrekvens", "og", "ukjent enhet",
        "Forhold: {0}. Værdata: MET Norway (CC BY 4.0)", "{0} °C (vanlig)", "luftfuktighet {0} %", "lufttetthet {0} kg/m³", "lufttetthet {0} kg/m³ (anslått)");
}
