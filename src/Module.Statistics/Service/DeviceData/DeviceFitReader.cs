using System.Reflection;
using System.Text;
using Dynastream.Fit;
using DateTime = System.DateTime;

namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>A device file read for its records: the device's name and its records in time order, one per second.</summary>
public sealed record DeviceFile(string? DeviceName, IReadOnlyList<DeviceRecord> Records);

/// <summary>
/// Reads a FIT activity (Garmin FIT SDK) for the device recording: record messages (timestamp, distance, enhanced speed
/// or speed, heart rate, power, cadence, temperature) and the device name from <c>file_id</c> or the creator's <c>device_info</c>.
/// </summary>
public static class DeviceFitReader
{
    private static readonly Lazy<Dictionary<ushort, string>> Manufacturers = new(() => Constants(typeof(Manufacturer)));
    private static readonly Lazy<Dictionary<ushort, string>> GarminProducts = new(() => Constants(typeof(GarminProduct)));

    /// <summary>
    /// Record messages read from one file at most (about 55 hours at one a second): a file over it is unreadable. Each
    /// message is handled as it is decoded and only the records, the <c>file_id</c> and the creator's <c>device_info</c>
    /// are kept, so a crafted file can't make the reader hold every message it carries.
    /// </summary>
    public const int MaxRecordMessages = 200_000;

    /// <summary>The file's records, or null when it is not a FIT file with at least one timestamped record, or carries
    /// more than <see cref="MaxRecordMessages"/> record messages.</summary>
    public static DeviceFile? Read(byte[] content, CancellationToken cancellationToken = default)
    {
        var reader = new StreamingReader(cancellationToken);
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            var decode = new Decode();
            if (!decode.IsFIT(stream)) return null;
            stream.Position = 0;
            decode.MesgEvent += reader.OnMesg;
            if (!decode.Read(stream) || reader.OverCap) return null;
            if (reader.Records.Count == 0) return null;
            return new DeviceFile(DeviceName(reader.FileId, reader.Creator), reader.Records.Values.ToList());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (FitException)
        {
            cancellationToken.ThrowIfCancellationRequested(); // the SDK may wrap a handler's exception
            return null;
        }
        catch (StopDecoding)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or EndOfStreamException or ArgumentException
                                              or IndexOutOfRangeException or InvalidCastException or OverflowException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The SDK reads malformed input without guarding every field; such a file is unreadable.
            return null;
        }
    }

    /// <summary>Thrown from the message handler to stop decoding a file over <see cref="MaxRecordMessages"/>.</summary>
    private sealed class StopDecoding : Exception;

    /// <summary>Keeps the records (one per second, a repeated second keeps its last), the first <c>file_id</c> and the first
    /// creator <c>device_info</c> as they are decoded; every other message is dropped at once.</summary>
    private sealed class StreamingReader(CancellationToken cancellationToken)
    {
        public SortedDictionary<DateTime, DeviceRecord> Records { get; } = new();
        public FileIdMesg? FileId { get; private set; }
        public DeviceInfoMesg? Creator { get; private set; }
        public bool OverCap { get; private set; }
        private int recordMessages;

        public void OnMesg(object sender, MesgEventArgs e)
        {
            switch (e.mesg.Num)
            {
                case MesgNum.Record:
                    if (++recordMessages > MaxRecordMessages)
                    {
                        OverCap = true;
                        throw new StopDecoding();
                    }
                    if (recordMessages % 4096 == 0) cancellationToken.ThrowIfCancellationRequested();
                    var record = new RecordMesg(e.mesg);
                    if (record.GetTimestamp() is not { } timestamp) return;
                    var time = DateTime.SpecifyKind(timestamp.GetDateTime(), DateTimeKind.Utc);
                    Records[time] = new DeviceRecord(time,
                        Finite(record.GetDistance()),
                        Finite(record.GetEnhancedSpeed()) ?? Finite(record.GetSpeed()),
                        record.GetHeartRate() is { } heartRate and > 0 ? heartRate : null,
                        record.GetPower() is { } power ? power : null,
                        record.GetCadence() is { } cadence ? cadence : null,
                        // 127 is the format's "no value", which the SDK hands on when the message carries the field.
                        record.GetTemperature() is { } celsius and not sbyte.MaxValue ? celsius + 273.15 : null);
                    return;
                case MesgNum.FileId when FileId is null:
                    FileId = new FileIdMesg(e.mesg);
                    return;
                case MesgNum.DeviceInfo when Creator is null:
                    var info = new DeviceInfoMesg(e.mesg);
                    if (info.GetDeviceIndex() == DeviceIndex.Creator) Creator = info;
                    return;
            }
        }
    }

    private static double? Finite(float? value) => value is { } v && float.IsFinite(v) ? v : null;

    /// <summary>"Garmin Fenix 8": the product name the file carries, else manufacturer and product from the SDK's profile.</summary>
    private static string? DeviceName(FileIdMesg? fileId, DeviceInfoMesg? creator)
    {
        foreach (var (manufacturer, product, garminProduct, productName) in new[]
                 {
                     fileId is not null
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
