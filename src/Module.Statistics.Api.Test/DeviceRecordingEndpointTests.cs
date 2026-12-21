using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dynastream.Fit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;
using DateTime = System.DateTime;
using FitDateTime = Dynastream.Fit.DateTime;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Device recordings: FIT upload, the session's device data for the rider and their coach, and delete
/// (api/device-recording-contract.md).</summary>
public sealed class DeviceRecordingEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private static readonly DateTime Start = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Facility = Guid.Parse("10000000-0000-0000-0000-0000000000d1");
    private const string Coach = "8ebd6131-4f50-4182-9cde-3f4a5b6c7d8e";
    private const int Laps = 30;
    private readonly Guid rider = Guid.NewGuid();
    private readonly Guid other = Guid.NewGuid();

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync()
    {
        factory.Visibility.Reset();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Upload_stores_the_part_near_the_rider_sessions_and_returns_the_same_recording_for_the_same_file()
    {
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        // From an hour before the session to two minutes after it: only the last 10 minutes before it are kept.
        var fit = Fit(Start.AddHours(-1), Start.AddSeconds(laps[^1].Time + 120), laps, offsetSeconds: 1.4);

        var created = await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("no-store", created.Headers.CacheControl?.ToString());
        var recording = (await created.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        Assert.Equal(DeviceRecordingSources.Upload, recording.Source);
        Assert.Equal("Garmin Fenix 8", recording.DeviceName);
        Assert.True(recording.SpeedAvailable);
        Assert.Equal(Start.AddMinutes(-10), recording.TimeStart.UtcDateTime);
        Assert.Equal(Start.AddSeconds(Math.Floor(laps[^1].Time + 120)), recording.TimeEnd.UtcDateTime);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var stored = await storage.Set<DeviceSample>().Where(s => s.RecordingId == recording.Id).OrderBy(s => s.Time).ToListAsync();
            Assert.Equal(Start.AddMinutes(-10), stored[0].Time);
            Assert.Equal((int)(recording.TimeEnd - recording.TimeStart).TotalSeconds + 1, stored.Count);
            Assert.Equal(64, (await storage.Set<DeviceRecording>().SingleAsync(r => r.Id == recording.Id)).ContentHash.Length);
        }

        var again = await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(recording.Id, (await again.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!.Id);
    }

    [Fact]
    public async Task Upload_rejects_unreadable_and_non_overlapping_files_and_other_riders_sessions()
    {
        var (session, laps) = await SeedAsync(rider);
        var (theirs, _) = await SeedAsync(other, Start.AddDays(-1));
        using var client = Client(rider.ToString());
        var route = $"/api/statistics/me/sessions/{session.Id}/device-recordings";

        var text = await client.PostAsync(route, Form("this is not a FIT file"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        Assert.Equal(DeviceRecordingProblems.Unreadable, await CodeAsync(text));
        var empty = await client.PostAsync(route, Form(Fit(Start, Start.AddMinutes(1), laps, records: false)));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(DeviceRecordingProblems.Unreadable, await CodeAsync(empty));
        using (var noFile = new MultipartFormDataContent { { new StringContent("x"), "other" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(route, noFile)).StatusCode);

        var earlier = await client.PostAsync(route, Form(Fit(Start.AddHours(-3), Start.AddHours(-2), laps)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, earlier.StatusCode);
        Assert.Equal(DeviceRecordingProblems.NoOverlap, await CodeAsync(earlier));

        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync($"/api/statistics/me/sessions/{theirs.Id}/device-recordings", Form(Fit(Start, Start.AddMinutes(5), laps)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync($"/api/statistics/me/sessions/{Guid.NewGuid()}/device-recordings", Form(Fit(Start, Start.AddMinutes(5), laps)))).StatusCode);

        var large = new byte[Endpoints.DeviceRecordingEndpoints.MaxFileBytes + 1];
        var tooLarge = await client.PostAsync(route, Form(large));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<DeviceRecording>().AnyAsync());
    }

    [Fact]
    public async Task Device_data_is_pinned_to_the_session_for_the_rider_and_their_coach_only()
    {
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var route = $"/api/statistics/me/sessions/{session.Id}/device-data";

        var none = (await client.GetFromJsonAsync<SessionDeviceDataDTO>(route))!;
        Assert.Empty(none.Recordings);
        Assert.Empty(none.Samples);
        Assert.Empty(none.Sets);

        var fit = Fit(Start.AddMinutes(-2), Start.AddSeconds(laps[^1].Time + 60), laps, offsetSeconds: -2.3);
        var uploaded = (await (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit)))
            .Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;

        var response = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var data = (await response.Content.ReadFromJsonAsync<SessionDeviceDataDTO>())!;
        var recording = Assert.Single(data.Recordings);
        Assert.Equal(uploaded.Id, recording.Id);
        Assert.True(recording.SpeedAvailable);
        Assert.NotEmpty(data.Samples);
        Assert.All(data.Samples, s => Assert.InRange(s.Time.UtcDateTime, session.TimeStart, session.TimeEnd));
        Assert.Equal(data.Samples.OrderBy(s => s.Time).Select(s => s.Time), data.Samples.Select(s => s.Time));
        // The device clock runs 2.3 s behind: the samples sit 0.3 s past whole seconds of the session clock.
        Assert.All(data.Samples, s => Assert.Equal(300, s.Time.UtcDateTime.Millisecond, 20d));
        Assert.All(data.Samples, s => Assert.Equal((150, 300, 95), (s.HeartRate, s.Power, s.Cadence)));
        var total = laps[^1].Distance;
        Assert.All(data.Samples, s => Assert.InRange(s.DistanceMetres!.Value, 0, total));
        Assert.All(data.Samples.Skip(1).SkipLast(1), s => Assert.InRange(s.Speed!.Value, 10, 18));
        var set = Assert.Single(data.Sets);
        Assert.Equal(session.TimeStart, set.Start.UtcDateTime);
        Assert.InRange(set.ExtraDistanceRatio!.Value, -0.01, 0.01);

        using var coach = Client(Coach, $"rider.view|rider|{rider:D}");
        var coachRoute = $"/api/statistics/riders/{rider}/riding-sessions/{session.Id}/device-data";
        Assert.Equal(await (await client.GetAsync(route)).Content.ReadAsStringAsync(), await (await coach.GetAsync(coachRoute)).Content.ReadAsStringAsync());
        using var stranger = Client(Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(coachRoute)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/statistics/me/sessions/{session.Id}/device-data")).StatusCode);
        // Coaches can't upload or delete: the /me routes read the caller's own sessions and recordings.
        Assert.Equal(HttpStatusCode.NotFound, (await coach.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await coach.DeleteAsync($"/api/statistics/me/device-recordings/{uploaded.Id}")).StatusCode);

        factory.Visibility.Hidden.Add(Facility);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await client.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await coach.GetAsync(coachRoute)).StatusCode);
    }

    [Fact]
    public async Task A_rider_deletes_their_own_recording_only()
    {
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var fit = Fit(Start.AddMinutes(-1), Start.AddSeconds(laps[^1].Time + 30), laps);
        var uploaded = (await (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit)))
            .Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;

        using var someoneElse = Client(other.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await someoneElse.DeleteAsync($"/api/statistics/me/device-recordings/{uploaded.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/me/device-recordings/{uploaded.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/statistics/me/device-recordings/{uploaded.Id}")).StatusCode);

        var data = (await client.GetFromJsonAsync<SessionDeviceDataDTO>($"/api/statistics/me/sessions/{session.Id}/device-data"))!;
        Assert.Empty(data.Recordings);
        Assert.Empty(data.Samples);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<DeviceSample>().AnyAsync());
        // Deleted, the same file can be uploaded again.
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit))).StatusCode);
    }

    /// <summary>A session of <see cref="Laps"/> 250 m laps with lap times varying between about 16 and 20 seconds.</summary>
    private async Task<(RidingSession Session, List<(double Time, double Distance)> Laps)> SeedAsync(Guid owner, DateTime? start = null)
    {
        var begin = start ?? Start;
        var laps = new List<(double Time, double Distance)> { (0, 0) };
        for (var n = 1; n <= Laps; n++)
            laps.Add((Math.Round(laps[^1].Time + 18 + 2 * Math.Sin(n * 0.7), 3), n * 250.0));
        var session = new RidingSession
        {
            Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = Facility, StartPassingId = Guid.NewGuid(),
            EndPassingId = Guid.NewGuid(), TimeStart = begin, TimeEnd = begin.AddSeconds(laps[^1].Time), PassingCount = Laps + 1,
            SampleCount = Laps, DistanceMetres = Laps * 250, MovingTime = TimeSpan.FromSeconds(laps[^1].Time), MaxSpeed = 16,
            ValidEntryCount = 1, StatsProfileUserId = owner
        };
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.Add(session);
        storage.AddRange(laps.Zip(laps.Skip(1)).Select(p => new Sample
        {
            Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(), SessionId = session.Id,
            TransponderId = session.TransponderId, CoursePointStartId = Guid.NewGuid(), CoursePointEndId = Guid.NewGuid(),
            TimeStart = begin.AddSeconds(p.First.Time), TimeEnd = begin.AddSeconds(p.Second.Time),
            Duration = TimeSpan.FromSeconds(p.Second.Time - p.First.Time), Distance = 250,
            Speed = 250 / (p.Second.Time - p.First.Time), ClosedLoopDistanceMetres = 250
        }));
        await storage.SaveChangesAsync();
        return (session, laps);
    }

    /// <summary>
    /// A FIT activity with one record per second from <paramref name="from"/> to <paramref name="to"/>: the device clock
    /// runs <paramref name="offsetSeconds"/> ahead of the timing clock and its wheel reads the measuring line.
    /// </summary>
    private static byte[] Fit(DateTime from, DateTime to, List<(double Time, double Distance)> laps, double offsetSeconds = 0, bool records = true)
    {
        // The rider rolls onto the line and on past the last passing at the speed of the first and last laps.
        double Truth(double t)
        {
            var i = Math.Clamp(laps.FindLastIndex(l => l.Time <= t), 0, laps.Count - 2);
            var (a, b) = (laps[i], laps[i + 1]);
            return a.Distance + (b.Distance - a.Distance) * (t - a.Time) / (b.Time - a.Time);
        }

        using var stream = new MemoryStream();
        var encoder = new Encode(ProtocolVersion.V20);
        encoder.Open(stream);
        var fileId = new FileIdMesg();
        fileId.SetType(Dynastream.Fit.File.Activity);
        fileId.SetManufacturer(Manufacturer.Garmin);
        fileId.SetProduct(GarminProduct.Fenix8);
        fileId.SetTimeCreated(new FitDateTime(from));
        fileId.SetSerialNumber(4321);
        encoder.Write(fileId);
        for (var time = from; records && time <= to; time = time.AddSeconds(1))
        {
            var record = new RecordMesg();
            record.SetTimestamp(new FitDateTime(time));
            record.SetDistance((float)(100_000 + Truth((time - Start).TotalSeconds - offsetSeconds)));
            record.SetHeartRate(150);
            record.SetPower(300);
            record.SetCadence(95);
            encoder.Write(record);
        }
        encoder.Close();
        return stream.ToArray();
    }

    private static MultipartFormDataContent Form(byte[] content)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.ant.fit");
        return new MultipartFormDataContent { { file, "file", "ride.fit" } };
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private HttpClient Client(string subject, string? grant = null)
    {
        factory.Visibility.WebsiteUntil[Facility] = DateTimeOffset.UtcNow.AddDays(1);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
        if (grant is not null) client.DefaultRequestHeaders.Add("X-Test-Grant", grant);
        return client;
    }
}
