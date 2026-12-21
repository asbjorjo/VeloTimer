using System.Reflection;
using System.Text;
using Dynastream.Fit;
using DateTime = System.DateTime;

namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>A device file read for its records: the device's name and its records in time order, one per second.</summary>
public sealed record DeviceFile(string? DeviceName, IReadOnlyList<DeviceRecord> Records);

/// <summary>
/// Reads a FIT activity (Garmin FIT SDK) for the device recording: record messages (timestamp, distance, enhanced speed
/// or speed, heart rate, power, cadence) and the device name from <c>file_id</c> or the creator's <c>device_info</c>.
/// </summary>
public static class DeviceFitReader
{
    private static readonly Lazy<Dictionary<ushort, string>> Manufacturers = new(() => Constants(typeof(Manufacturer)));
    private static readonly Lazy<Dictionary<ushort, string>> GarminProducts = new(() => Constants(typeof(GarminProduct)));

    /// <summary>The file's records, or null when it is not a FIT file with at least one timestamped record.</summary>
    public static DeviceFile? Read(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            var decode = new Decode();
            if (!decode.IsFIT(stream)) return null;
            stream.Position = 0;
            var listener = new FitListener();
            decode.MesgEvent += listener.OnMesg;
            if (!decode.Read(stream)) return null;
            var messages = listener.FitMessages;

            var records = new SortedDictionary<DateTime, DeviceRecord>();
            foreach (var record in messages.RecordMesgs)
            {
                if (record.GetTimestamp() is not { } timestamp) continue;
                var time = DateTime.SpecifyKind(timestamp.GetDateTime(), DateTimeKind.Utc);
                // A repeated second keeps its last record.
                records[time] = new DeviceRecord(time,
                    Finite(record.GetDistance()),
                    Finite(record.GetEnhancedSpeed()) ?? Finite(record.GetSpeed()),
                    record.GetHeartRate() is { } heartRate and > 0 ? heartRate : null,
                    record.GetPower() is { } power ? power : null,
                    record.GetCadence() is { } cadence ? cadence : null);
            }
            if (records.Count == 0) return null;
            return new DeviceFile(DeviceName(messages), records.Values.ToList());
        }
        catch (FitException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or EndOfStreamException or ArgumentException
                                              or IndexOutOfRangeException or InvalidCastException or OverflowException)
        {
            // The SDK reads malformed input without guarding every field; such a file is unreadable.
            return null;
        }
    }

    private static double? Finite(float? value) => value is { } v && float.IsFinite(v) ? v : null;

    /// <summary>"Garmin Fenix 8": the product name the file carries, else manufacturer and product from the SDK's profile.</summary>
    internal static string? DeviceName(FitMessages messages)
    {
        var creator = messages.DeviceInfoMesgs.FirstOrDefault(d => d.GetDeviceIndex() == DeviceIndex.Creator);
        foreach (var (manufacturer, product, garminProduct, productName) in new[]
                 {
                     messages.FileIdMesgs.FirstOrDefault() is { } fileId
                         ? (fileId.GetManufacturer(), fileId.GetProduct(), fileId.GetGarminProduct(), fileId.GetProductNameAsString())
                         : default,
                     creator is not null
                         ? (creator.GetManufacturer(), creator.GetProduct(), creator.GetGarminProduct(), creator.GetProductNameAsString())
                         : default,
                 })
        {
            var make = manufacturer is { } m && Manufacturers.Value.TryGetValue(m, out var name) ? name : null;
            var model = Clean(productName);
            if (model is null && IsGarmin(manufacturer) && (garminProduct ?? product) is { } p && GarminProducts.Value.TryGetValue(p, out var known))
                model = known;
            if (model is null && make is null) continue;
            if (make is null || model is null) return make ?? model;
            return model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
        }
        return null;
    }

    private static bool IsGarmin(ushort? manufacturer) =>
        manufacturer is Manufacturer.Garmin or Manufacturer.Dynastream or Manufacturer.DynastreamOem;

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim('\0', ' ');
        return trimmed.Length == 0 ? null : trimmed.Length > 60 ? trimmed[..60] : trimmed;
    }

    /// <summary>The SDK's profile constants by value, as words ("Fenix8Solar" → "Fenix 8 Solar"); the first name wins.</summary>
    private static Dictionary<ushort, string> Constants(Type type)
    {
        var names = new Dictionary<ushort, string>();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType != typeof(ushort) || !field.IsLiteral || field.Name == "Invalid") continue;
            names.TryAdd((ushort)field.GetRawConstantValue()!, Words(field.Name));
        }
        return names;
    }

    private static string Words(string name)
    {
        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0)
            {
                var previous = name[i - 1];
                var boundary = (char.IsDigit(c) && char.IsLetter(previous)) || (char.IsLetter(c) && char.IsDigit(previous))
                    || (char.IsUpper(c) && char.IsLower(previous));
                if (boundary) builder.Append(' ');
            }
            builder.Append(c);
        }
        return builder.ToString();
    }
}
