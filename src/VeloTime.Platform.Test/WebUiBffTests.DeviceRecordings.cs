using System.Net;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using Wire = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

/// <summary>Device recordings through the BFF (api/device-recording-contract.md): the browser client, the BFF routes and
/// the server service against a fake Statistics client.</summary>
public sealed partial class WebUiBffTests
{
    private static readonly Guid DeviceSession = Guid.Parse("de71ce00-0000-4000-8000-0000000000a1");
    private static readonly Guid DeviceRider = Guid.Parse("de71ce00-0000-4000-8000-0000000000a2");
    private static readonly Guid DeviceRecording = Guid.Parse("de71ce00-0000-4000-8000-0000000000a3");
    private static readonly DateTimeOffset DeviceStart = new(2026, 12, 20, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DeviceRecordings_ReadOwnAndCoachedSessionsWithNoStore()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) => method.Name switch
        {
            nameof(Wire.IStatisticsClient.GetOwnSessionDeviceDataAsync) when (Guid)args[0]! == DeviceSession => WireData("Garmin Edge 1050"),
            nameof(Wire.IStatisticsClient.GetRiderSessionDeviceDataAsync) when (Guid)args[0]! == DeviceRider && (Guid)args[1]! == DeviceSession =>
                WireData(null),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(statisticsClient: statistics, configure: services =>
            services.AddScoped<IDeviceRecordingService, DeviceRecordingService>());
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var browser = new DeviceRecordingHttpService(client);

        var own = await browser.GetAsync(null, DeviceSession);
        var recording = Assert.Single(own.Recordings);
        Assert.Equal("Garmin Edge 1050", recording.DeviceName);
        Assert.True(recording.SpeedAvailable);
        var sample = Assert.Single(own.Samples);
        Assert.Equal(DeviceStart.AddSeconds(0.37), sample.Time); // the session's clock, not a whole second
        Assert.Equal((152, 310, 98), (sample.HeartRate, sample.Power, sample.Cadence));
        Assert.Equal(0.013, Assert.Single(own.Sets).ExtraDistanceRatio);
        Assert.Equal(7.39, own.Sets[0].DevelopmentMetres);
        Assert.Equal(new DevicePowerBestDTO(TimeSpan.FromSeconds(5), 993.4, DeviceStart.AddMinutes(3)), Assert.Single(own.PowerBests!));

        var coached = await browser.GetAsync(DeviceRider, DeviceSession);
        Assert.Null(Assert.Single(coached.Recordings).DeviceName);

        using var response = await client.GetAsync(DeviceRecordingRoutes.DataUrl(DeviceSession));
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task PowerBests_ReadOwnAndCoachedWithNoStore()
    {
        Wire.RiderPowerBestsDTO Bests() => new()
        {
            Bests = [new Wire.RiderPowerBestDTO { Duration = "00:20:00", Power = 254.5, Start = DeviceStart, SessionId = DeviceSession, FacilityId = DeviceRecording }],
            Sessions = [new Wire.RiderSessionPowerDTO { SessionId = DeviceSession, FacilityId = DeviceRecording, TimeStart = DeviceStart, Bests = [WireBest()] }],
            Truncated = true
        };
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) => method.Name switch
        {
            nameof(Wire.IStatisticsClient.GetOwnPowerBestsAsync) => new Wire.RiderPowerBestsDTO { Bests = [], Sessions = [] },
            nameof(Wire.IStatisticsClient.GetRiderPowerBestsAsync) when (Guid)args[0]! == DeviceRider => Bests(),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(statisticsClient: statistics, configure: services =>
            services.AddScoped<IDeviceRecordingService, DeviceRecordingService>());
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var browser = new DeviceRecordingHttpService(client);

        Assert.Empty((await browser.GetPowerBestsAsync(null)).Bests);
        var coached = await browser.GetPowerBestsAsync(DeviceRider);
        Assert.Equal(new RiderPowerBestDTO(TimeSpan.FromMinutes(20), 254.5, DeviceStart, DeviceSession, DeviceRecording), Assert.Single(coached.Bests));
        Assert.Equal(993.4, Assert.Single(Assert.Single(coached.Sessions).Bests).Power);
        Assert.True(coached.Truncated);
        using var response = await client.GetAsync(DeviceRecordingRoutes.PowerBestsUrl(null));
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task DeviceRecordings_UploadStreamsTheFileAndKeepsProblemCodes()
    {
        var sent = new List<(string? Name, string? Type, byte[] Bytes)>();
        var uploadedAt = DateTimeOffset.UtcNow;
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) =>
        {
            if (method.Name != nameof(Wire.IStatisticsClient.UploadOwnDeviceRecordingAsync)) throw new NotSupportedException(method.Name);
            var file = (Wire.FileParameter)args[1]!;
            using var buffer = new MemoryStream();
            file.Data.CopyTo(buffer);
            sent.Add((file.FileName, file.ContentType, buffer.ToArray()));
            return file.FileName switch
            {
                "garbage.fit" => throw Problem(400, DeviceRecordingProblems.Unreadable),
                "elsewhere.fit" => throw Problem(422, DeviceRecordingProblems.NoOverlap),
                "crowded.fit" => throw Problem(422, DeviceRecordingProblems.TooMany),
                "missing.fit" => throw new Wire.ApiException("Not Found", 404, "", new Dictionary<string, IEnumerable<string>>(), null),
                "again.fit" => WireRecording(uploadedAt.AddDays(-2)),
                _ => WireRecording(uploadedAt)
            };
        });
        await using var app = await CreateAppAsync(statisticsClient: statistics, configure: services =>
            services.AddScoped<IDeviceRecordingService, DeviceRecordingService>());
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var browser = new DeviceRecordingHttpService(client);
        byte[] fit = [0x0e, 0x10, 0x43, 0x08, 0x2e, 0x46, 0x49, 0x54];

        var created = await browser.UploadAsync(DeviceSession, new MemoryStream(fit), "ride.fit", "application/octet-stream");
        Assert.False(created.AlreadyUploaded);
        Assert.Equal(DeviceRecording, created.Recording.Id);
        Assert.Equal("ride.fit", sent[^1].Name);
        Assert.Equal("application/octet-stream", sent[^1].Type);
        Assert.Equal(fit, sent[^1].Bytes);

        // A ZIP ("Export original") passes through whatever its name or type; Statistics recognises it by content.
        byte[] zip = [0x50, 0x4b, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00];
        foreach (var (name, type) in new[] { ("ride.zip", "application/zip"), ("ride.zip", "application/x-zip-compressed"),
                     ("activity", "application/octet-stream") })
        {
            Assert.False((await browser.UploadAsync(DeviceSession, new MemoryStream(zip), name, type)).AlreadyUploaded);
            Assert.Equal((name, type), (sent[^1].Name, sent[^1].Type));
            Assert.Equal(zip, sent[^1].Bytes);
        }

        var again = await browser.UploadAsync(DeviceSession, new MemoryStream(fit), "again.fit", null);
        Assert.True(again.AlreadyUploaded);

        var unreadable = await Assert.ThrowsAsync<DeviceRecordingFailure>(() => browser.UploadAsync(DeviceSession, new MemoryStream(fit), "garbage.fit", null));
        Assert.Equal((HttpStatusCode.BadRequest, DeviceRecordingProblems.Unreadable), (unreadable.StatusCode, unreadable.Code));
        Assert.Equal("DeviceUploadUnreadable", DeviceRecordingRoutes.ErrorKey(unreadable));

        var elsewhere = await Assert.ThrowsAsync<DeviceRecordingFailure>(() => browser.UploadAsync(DeviceSession, new MemoryStream(fit), "elsewhere.fit", null));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, DeviceRecordingProblems.NoOverlap), (elsewhere.StatusCode, elsewhere.Code));
        Assert.Equal("DeviceUploadNoOverlap", DeviceRecordingRoutes.ErrorKey(elsewhere));

        var crowded = await Assert.ThrowsAsync<DeviceRecordingFailure>(() => browser.UploadAsync(DeviceSession, new MemoryStream(fit), "crowded.fit", null));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, DeviceRecordingProblems.TooMany), (crowded.StatusCode, crowded.Code));
        Assert.Equal("DeviceUploadTooMany", DeviceRecordingRoutes.ErrorKey(crowded));

        var missing = await Assert.ThrowsAsync<DeviceRecordingFailure>(() => browser.UploadAsync(DeviceSession, new MemoryStream(fit), "missing.fit", null));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("SessionNotFound", DeviceRecordingRoutes.ErrorKey(missing));

        // Over 10 MB is refused by the BFF before it reaches Statistics.
        var calls = sent.Count;
        var tooLarge = await Assert.ThrowsAsync<DeviceRecordingFailure>(() =>
            browser.UploadAsync(DeviceSession, new MemoryStream(new byte[DeviceRecordingRoutes.MaxFileBytes + 1]), "huge.fit", null));
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, DeviceRecordingProblems.TooLarge), (tooLarge.StatusCode, tooLarge.Code));
        Assert.Equal(calls, sent.Count);

        // A request without the file part is unreadable.
        using var empty = await client.PostAsync(DeviceRecordingRoutes.UploadUrl(DeviceSession), new MultipartFormDataContent { { new StringContent("x"), "other" } });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains(DeviceRecordingProblems.Unreadable, await empty.Content.ReadAsStringAsync());

        // A malformed body, and one that ends inside the file part, are unreadable too, not too large or a bad gateway.
        foreach (var body in new[] { "--b\r\nnot a part", "--b\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.fit\"\r\n\r\nabc" })
        {
            using var broken = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(body));
            broken.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=b");
            using var refused = await client.PostAsync(DeviceRecordingRoutes.UploadUrl(DeviceSession), broken);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains(DeviceRecordingProblems.Unreadable, await refused.Content.ReadAsStringAsync());
        }
        Assert.Equal(calls, sent.Count);
    }

    [Fact]
    public async Task DeviceRecordings_UploadAndDeleteNeedTheAntiforgeryToken()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, _) => throw new NotSupportedException(method.Name));
        await using var app = await CreateAppAsync(statisticsClient: statistics, configure: services =>
            services.AddScoped<IDeviceRecordingService, DeviceRecordingService>());
        using var client = CreateClient(app, antiforgery: false);
        await client.GetAsync("signin");

        using var form = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), DeviceRecordingRoutes.FilePart, "ride.fit" } };
        using var upload = await client.PostAsync(DeviceRecordingRoutes.UploadUrl(DeviceSession), form);
        Assert.Equal(HttpStatusCode.BadRequest, upload.StatusCode);
        using var delete = await client.DeleteAsync(DeviceRecordingRoutes.DeleteUrl(DeviceRecording));
        Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
    }

    [Fact]
    public async Task DeviceRecordings_DeleteReportsAMissingRecording()
    {
        var deleted = new List<Guid>();
        var statistics = PlatformServiceTests.TestProxy.Create<Wire.IStatisticsClient>((method, args) =>
        {
            if (method.Name != nameof(Wire.IStatisticsClient.DeleteOwnDeviceRecordingAsync)) throw new NotSupportedException(method.Name);
            var id = (Guid)args[0]!;
            if (id != DeviceRecording) throw new Wire.ApiException("Not Found", 404, "", new Dictionary<string, IEnumerable<string>>(), null);
            deleted.Add(id);
            return null;
        });
        await using var app = await CreateAppAsync(statisticsClient: statistics, configure: services =>
            services.AddScoped<IDeviceRecordingService, DeviceRecordingService>());
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var browser = new DeviceRecordingHttpService(client);

        Assert.True(await browser.DeleteAsync(DeviceRecording));
        Assert.Equal([DeviceRecording], deleted);
        Assert.False(await browser.DeleteAsync(Guid.NewGuid()));
    }

    private static Wire.ApiException Problem(int status, string code) =>
        new("Problem", status, $$"""{"status":{{status}},"title":"Refused","detail":"Refused.","code":"{{code}}"}""",
            new Dictionary<string, IEnumerable<string>>(), null);

    private static Wire.DeviceRecordingDTO WireRecording(DateTimeOffset uploadedAt, string? device = "Garmin Edge 1050") => new()
    {
        Id = DeviceRecording,
        Source = DeviceRecordingSources.Upload,
        DeviceName = device!,
        TimeStart = DeviceStart,
        TimeEnd = DeviceStart.AddHours(1),
        UploadedAt = uploadedAt,
        SpeedAvailable = true
    };

    private static Wire.DevicePowerBestDTO WireBest() => new() { Duration = "00:00:05", Power = 993.4, Start = DeviceStart.AddMinutes(3) };

    private static Wire.SessionDeviceDataDTO WireData(string? device) => new()
    {
        Recordings = [WireRecording(DeviceStart.AddHours(2), device)],
        Samples = [new Wire.DeviceSampleDTO { Time = DeviceStart.AddSeconds(0.37), DistanceMetres = 3.2, Speed = 12.4, HeartRate = 152, Power = 310, Cadence = 98 }],
        Sets = [new Wire.DeviceSetDTO { Start = DeviceStart, End = DeviceStart.AddMinutes(20), ExtraDistanceRatio = 0.013, DevelopmentMetres = 7.39 }],
        PowerBests = [WireBest()]
    };
}
