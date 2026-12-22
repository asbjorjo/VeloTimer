using VeloTime.Module.Export.Interface;
using System.Security.Cryptography;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Export.Test;

/// <summary>
/// Pins the files, texts and fingerprints of sessions without device data to their bytes from before the merged export
/// (api/export-contract.md "Device data"): with no recordings, everything VeloTime writes must stay exactly as it was, so
/// exports already sent are not flagged out of date and downloads do not change.
/// </summary>
public class ExportRegressionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid SessionId = Guid.Parse("6f1c9a2e-3b4d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly Guid FacilityId = Guid.Parse("2b000000-0000-4000-8000-000000000001");
    private static readonly Guid LayoutId = Guid.Parse("1a700000-0000-4000-8000-000000000001");
    private static readonly Guid Finish = Guid.Parse("00000000-0000-4000-8000-0000000000f1");
    private static readonly Guid Back = Guid.Parse("00000000-0000-4000-8000-0000000000b1");

    private static ExportCourse Course() => new([new ExportCourseLayout(LayoutId, LayoutOutlineBuilder.Oval(10.76, 59.9178, 35, 25, 250, 18),
        [new ExportCourseRevision(null, null,
        [
            new CourseSegmentHistoryDTO { Order = 0, StartPointId = Finish, EndPointId = Back, Length = 150 },
            new CourseSegmentHistoryDTO { Order = 1, StartPointId = Back, EndPointId = Finish, Length = 100 }
        ])])]);

    private static RiderSessionSampleDTO Sample(double startSeconds, double seconds, double metres, Guid from, Guid to) =>
        new(Start.AddSeconds(startSeconds).AddMilliseconds(137), Start.AddSeconds(startSeconds + seconds).AddMilliseconds(137),
            TimeSpan.FromSeconds(seconds), metres, metres / seconds, 250, LayoutId, from, to);

    /// <summary>Two laps, a 5 minute track exit, then one more lap, off whole seconds.</summary>
    internal static (RiderSessionSummaryDTO Session, RiderSessionSamplesDTO Samples) Session()
    {
        var samples = new List<RiderSessionSampleDTO>
        {
            Sample(0, 12.25, 150, Finish, Back), Sample(12.25, 8.5, 100, Back, Finish),
            Sample(20.75, 11, 150, Finish, Back), Sample(31.75, 7.125, 100, Back, Finish),
            Sample(38.875, 300, 250, Finish, Finish),
            Sample(338.875, 10, 150, Finish, Back), Sample(348.875, 6.25, 100, Back, Finish),
        };
        var summary = new RiderSessionSummaryDTO(SessionId, FacilityId, samples[0].TimeStart, samples[^1].TimeEnd, TimeSpan.FromSeconds(355.125),
            TimeSpan.FromSeconds(55.125), samples.Sum(s => s.DistanceMetres), 1000 / 55.125, 100 / 6.25, 3, [], "TrackCycling");
        return (summary, new RiderSessionSamplesDTO(samples, false));
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public void Files_without_device_data_are_unchanged()
    {
        var (session, samples) = Session();

        var plain = ExportActivityBuilder.Build(session, samples);
        var placed = ExportActivityBuilder.Build(session, samples, Course());
        var empty = ExportActivityBuilder.Build(session, samples, Course(), new SessionDeviceDataDTO([], [], []));

        Assert.Equal("778b8b2ac8a2308ff3dcbe014c64fa343e7b0849c1b1ef09f1b441148cd1417e", Sha(FitActivityWriter.Write(plain)));
        Assert.Equal("ce83c427a3c2527ae1a82b61928cefaa6efd865fe19032e15da90118264f7166", Sha(TcxActivityWriter.Write(plain)));
        Assert.Equal("d91136e13d26b663d93b0e9b5de75f86322c12212d2c35b01425ab4395ae7d73", Sha(FitActivityWriter.Write(placed)));
        Assert.Equal("7cc00e5162f6bd9494f9c05a4524b86560abd19d3dc3d5fb8f1a8e208a00b12d", Sha(TcxActivityWriter.Write(placed)));
        Assert.Equal(FitActivityWriter.Write(placed), FitActivityWriter.Write(empty));
        Assert.Equal(TcxActivityWriter.Write(placed), TcxActivityWriter.Write(empty));
    }

    [Fact]
    public void Fingerprints_and_texts_without_device_data_are_unchanged()
    {
        var (session, samples) = Session();
        var settings = new ExportTextSettings("en", "en-GB", "m", "km/h");

        Assert.Equal("v2b5b48603e474f6fabeac72eb4f9ec2938de6d2c8a33218d8c882dbdccb6aec", ExportContentHash.Of(session, samples));
        Assert.Equal(ExportContentHash.Of(session, samples), ExportContentHash.Of(session, samples, new SessionDeviceDataDTO([], [], [])));
        var text = ExportActivityText.Build(session, samples, "Sola Arena", settings);
        Assert.Equal("Distance: 1,000 m\nMoving time: 0:00:55\nAverage speed: 65.306 km/h\nTop speed: 57.600 km/h\nFastest flying 500 m: 0:38.875 (46.302 km/h)\n\nTimed by VeloTime", text.Description);
        Assert.Equal(text, ExportActivityText.Build(session, samples, "Sola Arena", settings, new SessionDeviceDataDTO([], [], [])));
    }
}
