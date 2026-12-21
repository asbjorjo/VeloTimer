using Dynastream.Fit;
using VeloTime.Module.Statistics.Service.DeviceData;
using DateTime = System.DateTime;
using FitDateTime = Dynastream.Fit.DateTime;

namespace VeloTime.Module.Statistics.Test;

/// <summary>FIT parsing of the device recording (api/device-recording-contract.md "Upload").</summary>
public sealed class DeviceFitReaderTests
{
    private static readonly DateTime Start = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);

    internal static byte[] Fit(DateTime start, int seconds, bool records = true, ushort product = GarminProduct.Fenix8)
    {
        using var stream = new MemoryStream();
        var encoder = new Encode(ProtocolVersion.V20);
        encoder.Open(stream);
        var fileId = new FileIdMesg();
        fileId.SetType(Dynastream.Fit.File.Activity);
        fileId.SetManufacturer(Manufacturer.Garmin);
        fileId.SetProduct(product);
        fileId.SetTimeCreated(new FitDateTime(start));
        fileId.SetSerialNumber(1234);
        encoder.Write(fileId);
        for (var i = 0; records && i < seconds; i++)
        {
            var record = new RecordMesg();
            record.SetTimestamp(new FitDateTime(start.AddSeconds(i)));
            record.SetDistance(i * 12.5f);
            record.SetEnhancedSpeed(12.5f);
            record.SetHeartRate((byte)(140 + i % 10));
            record.SetPower((ushort)300);
            record.SetCadence((byte)100);
            encoder.Write(record);
        }
        encoder.Close();
        return stream.ToArray();
    }

    [Fact]
    public void Reads_records_and_the_device_name()
    {
        var file = DeviceFitReader.Read(Fit(Start, 60));

        Assert.NotNull(file);
        Assert.Equal("Garmin Fenix 8", file.DeviceName);
        Assert.Equal(60, file.Records.Count);
        var record = file.Records[10];
        Assert.Equal(Start.AddSeconds(10), record.Time);
        Assert.Equal(DateTimeKind.Utc, record.Time.Kind);
        Assert.Equal(125, record.DistanceMetres!.Value, 3);
        Assert.Equal(12.5, record.Speed!.Value, 3);
        Assert.Equal((140, 300, 100), (record.HeartRate, record.Power, record.Cadence));
    }

    [Fact]
    public void Rejects_files_that_are_not_FIT_or_have_no_records()
    {
        Assert.Null(DeviceFitReader.Read("not a fit file at all, just text"u8.ToArray()));
        Assert.Null(DeviceFitReader.Read([]));
        Assert.Null(DeviceFitReader.Read(Fit(Start, 60, records: false)));
        var truncated = Fit(Start, 60);
        Assert.Null(DeviceFitReader.Read(truncated[..(truncated.Length / 2)]));
    }
}
