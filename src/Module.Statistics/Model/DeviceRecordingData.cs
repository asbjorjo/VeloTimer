using VeloTime.Module.Statistics.Service.DeviceData;

namespace VeloTime.Module.Statistics.Model;

/// <summary>
/// The recorded seconds of one <see cref="DeviceRecording"/> as one row: an array per quantity, one element per second in
/// time order, which PostgreSQL compresses out of line (about 7 bytes a second, against about 150 for a row per second). Read
/// and written whole through <see cref="Records"/> and <see cref="Set"/>; a session's part is picked out in memory.
/// Values are integers in the resolution FIT files carry them in, so nothing a device recorded is lost.
/// </summary>
public class DeviceRecordingData
{
    public Guid RecordingId { get; init; }
    /// <summary>Raised by every <see cref="Set"/>: two uploads adding to the same recording never overwrite each other.</summary>
    public int Revision { get; private set; }
    /// <summary>The first record (UTC, whole seconds).</summary>
    public DateTime TimeStart { get; private set; }
    /// <summary>Seconds since the previous record; 0 for the first.</summary>
    public int[] TimeDeltas { get; private set; } = [];
    /// <summary>The device's cumulative distance as the change since the previous record that has one, in centimetres (the
    /// first is the distance itself). Null when no record has a distance, as for the quantities below.</summary>
    public int?[]? DistanceDeltas { get; private set; }
    /// <summary>Millimetres per second.</summary>
    public int?[]? Speed { get; private set; }
    /// <summary>Beats per minute.</summary>
    public short?[]? HeartRate { get; private set; }
    /// <summary>Watts.</summary>
    public int?[]? Power { get; private set; }
    /// <summary>Revolutions per minute.</summary>
    public short?[]? Cadence { get; private set; }
    /// <summary>The device's own temperature in hundredths of a kelvin. Added later than the others: null for recordings
    /// stored before, until the same file is uploaded again.</summary>
    public int?[]? Temperature { get; private set; }

    /// <summary>The data of recording <paramref name="recordingId"/>; see <see cref="Set"/>.</summary>
    public static DeviceRecordingData From(Guid recordingId, IReadOnlyList<DeviceRecord> records)
    {
        var data = new DeviceRecordingData { RecordingId = recordingId };
        data.Set(records);
        return data;
    }

    /// <summary>Replaces the records: at least one, on whole seconds in strictly ascending time order.</summary>
    public void Set(IReadOnlyList<DeviceRecord> records)
    {
        if (records.Count == 0) throw new ArgumentException("A device recording has at least one record.", nameof(records));
        var deltas = new int[records.Count];
        for (var i = 0; i < records.Count; i++)
        {
            if (records[i].Time.Ticks % TimeSpan.TicksPerSecond != 0)
                throw new ArgumentException("Device records are on whole seconds.", nameof(records));
            if (i == 0) continue;
            deltas[i] = checked((int)((records[i].Time - records[i - 1].Time).Ticks / TimeSpan.TicksPerSecond));
            if (deltas[i] <= 0) throw new ArgumentException("Device records are in ascending time order.", nameof(records));
        }
        TimeStart = records[0].Time;
        TimeDeltas = deltas;
        var distance = Column(records, r => Scaled(r.DistanceMetres, 100));
        if (distance is not null)
        {
            var previous = 0;
            for (var i = 0; i < distance.Length; i++)
                if (distance[i] is { } centimetres) (distance[i], previous) = (centimetres - previous, centimetres);
        }
        DistanceDeltas = distance;
        Speed = Column(records, r => Scaled(r.Speed, 1000));
        HeartRate = Column(records, r => (short?)r.HeartRate);
        Power = Column(records, r => r.Power);
        Cadence = Column(records, r => (short?)r.Cadence);
        Temperature = Column(records, r => Scaled(r.Temperature, 100));
        Revision++;
    }

    /// <summary>The times of the records, in order.</summary>
    public DateTime[] Times() => Times(TimeStart, TimeDeltas);

    /// <summary>As <see cref="Times()"/>, for a query that reads only the two time columns.</summary>
    public static DateTime[] Times(DateTime timeStart, int[] timeDeltas)
    {
        var times = new DateTime[timeDeltas.Length];
        var time = DateTime.SpecifyKind(timeStart, DateTimeKind.Utc);
        for (var i = 0; i < times.Length; i++) times[i] = time = time.AddSeconds(timeDeltas[i]);
        return times;
    }

    /// <summary>The records, in time order.</summary>
    public List<DeviceRecord> Records()
    {
        var records = new List<DeviceRecord>(TimeDeltas.Length);
        var time = DateTime.SpecifyKind(TimeStart, DateTimeKind.Utc);
        var centimetres = 0;
        // A pod of the release before the column adds records without it, which leaves the array too short to line up.
        var temperature = Temperature?.Length == TimeDeltas.Length ? Temperature : null;
        for (var i = 0; i < TimeDeltas.Length; i++)
        {
            time = time.AddSeconds(TimeDeltas[i]);
            var delta = DistanceDeltas?[i];
            centimetres += delta ?? 0;
            records.Add(new DeviceRecord(time, delta is null ? null : centimetres / 100.0, Speed?[i] / 1000.0, HeartRate?[i], Power?[i], Cadence?[i],
                temperature?[i] / 100.0));
        }
        return records;
    }

    private static T?[]? Column<T>(IReadOnlyList<DeviceRecord> records, Func<DeviceRecord, T?> value) where T : struct
    {
        var column = new T?[records.Count];
        var any = false;
        for (var i = 0; i < column.Length; i++) any |= (column[i] = value(records[i])) is not null;
        return any ? column : null;
    }

    /// <summary>In units of 1/<paramref name="scale"/>; null for a value no device can have recorded (negative, not a
    /// number, or past what fits: 21,000 km or 2,100 km/s).</summary>
    private static int? Scaled(double? value, int scale) =>
        value is { } v && Math.Round(v * scale) is >= 0 and <= int.MaxValue and var scaled ? (int)scaled : null;
}
