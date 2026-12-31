using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;

namespace VeloTime.Module.Statistics.Test;

/// <summary>The one-row form of a device recording gives back what went in.</summary>
public class DeviceRecordingDataTests
{
    private static readonly DateTime Start = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Records_come_back_as_stored_with_gaps_in_time_and_values()
    {
        List<DeviceRecord> records =
        [
            new(Start, null, null, null, null, null),
            new(Start.AddSeconds(1), 28591.81, 15.441, 150, 990, 122, 297.15),
            new(Start.AddSeconds(2), null, null, null, 0, 0, 270.15),
            // The device's distance starts again: a negative change.
            new(Start.AddHours(3), 0.07, 0, 151, null, null),
            new(Start.AddHours(3).AddSeconds(1), 12.5, 12.43, null, 65534, null),
        ];

        var data = DeviceRecordingData.From(Guid.NewGuid(), records);

        Assert.Equal(records, data.Records());
        Assert.Equal(records.Select(r => r.Time), data.Times());
        Assert.All(data.Times(), t => Assert.Equal(DateTimeKind.Utc, t.Kind));
        Assert.Equal(records.Count, data.DistanceDeltas!.Length);
    }

    [Fact]
    public void A_quantity_no_record_has_takes_no_array()
    {
        var data = DeviceRecordingData.From(Guid.NewGuid(), [new(Start, null, null, 140, null, null), new(Start.AddSeconds(1), null, null, null, null, null)]);

        Assert.Null(data.DistanceDeltas);
        Assert.Null(data.Speed);
        Assert.Null(data.Power);
        Assert.Null(data.Cadence);
        Assert.Null(data.Temperature);
        Assert.Equal([(short)140, null], data.HeartRate);
    }

    [Fact]
    public void Values_no_device_records_are_left_out_instead_of_failing()
    {
        // The largest values the FIT fields can carry, and what a broken file could decode to.
        var data = DeviceRecordingData.From(Guid.NewGuid(),
        [
            new(Start, 42_949_672.94, 4_294_967.294, 254, 65534, 254),
            new(Start.AddSeconds(1), 100, 10, null, null, null),
            new(Start.AddSeconds(2), double.NaN, -1, null, null, null),
        ]);

        Assert.Equal(new double?[] { null, 100, null }, data.Records().Select(r => r.DistanceMetres));
        Assert.Equal(new double?[] { null, 10, null }, data.Records().Select(r => r.Speed));
        Assert.Equal(254, data.Records()[0].HeartRate);
    }

    [Fact]
    public void Set_replaces_the_records_and_raises_the_revision()
    {
        var data = DeviceRecordingData.From(Guid.NewGuid(), [new(Start, 1, 1, 1, 1, 1)]);
        var revision = data.Revision;

        data.Set([new(Start.AddSeconds(-5), null, null, null, 200, null)]);

        Assert.Equal(revision + 1, data.Revision);
        Assert.Equal(Start.AddSeconds(-5), data.TimeStart);
        Assert.Equal(200, Assert.Single(data.Records()).Power);
        Assert.Null(data.HeartRate);
    }

    [Fact]
    public void Temperatures_that_no_longer_line_up_with_the_records_are_left_out()
    {
        // The release before the column widened the recording and left its temperatures as they were.
        var data = DeviceRecordingData.From(Guid.NewGuid(), [new(Start, null, null, 140, null, null, 297.15)]);
        var longer = DeviceRecordingData.From(Guid.NewGuid(), [new(Start, null, null, 140, null, null), new(Start.AddSeconds(1), null, null, 141, null, null)]);
        typeof(DeviceRecordingData).GetProperty(nameof(DeviceRecordingData.Temperature))!.SetValue(longer, data.Temperature);

        Assert.Equal([null, null], longer.Records().Select(r => r.Temperature));
        Assert.Equal([140, 141], longer.Records().Select(r => r.HeartRate));
    }

    [Fact]
    public void Records_must_be_on_whole_seconds_in_ascending_order()
    {
        DeviceRecord At(double seconds) => new(Start.AddSeconds(seconds), null, null, null, 200, null);

        Assert.Throws<ArgumentException>(() => DeviceRecordingData.From(Guid.NewGuid(), []));
        Assert.Throws<ArgumentException>(() => DeviceRecordingData.From(Guid.NewGuid(), [At(0.5)]));
        Assert.Throws<ArgumentException>(() => DeviceRecordingData.From(Guid.NewGuid(), [At(1), At(1)]));
        Assert.Throws<ArgumentException>(() => DeviceRecordingData.From(Guid.NewGuid(), [At(1), At(0)]));
    }
}
