using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dynastream.Fit;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Interface.Messages;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;
using VeloTime.TestSupport;
using DateTime = System.DateTime;
using FitDateTime = Dynastream.Fit.DateTime;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>A test of two requests writing at once. The SQLite host shares one connection, and so one transaction, between
/// requests, so rolling one back undoes the other; PostgreSQL gives each its own.</summary>
public sealed class ApiPostgreSqlFactAttribute : FactAttribute
{
    public ApiPostgreSqlFactAttribute()
    {
        if (IntegrationEnvironment.IsMissing("VELOTIME_TEST_POSTGRES"))
            Skip = "Set VELOTIME_TEST_POSTGRES to run tests of concurrent requests.";
    }
}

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
            var stored = (await storage.Set<DeviceRecordingData>().SingleAsync(d => d.RecordingId == recording.Id)).Records();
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
        Assert.Equal(DeviceRecordingProblems.TooLarge, await CodeAsync(tooLarge));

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
        Assert.All(data.Samples, s => Assert.Equal(297.15, s.Temperature!.Value, 6));
        var total = laps[^1].Distance;
        Assert.All(data.Samples, s => Assert.InRange(s.DistanceMetres!.Value, 0, total));
        Assert.All(data.Samples.Skip(1).SkipLast(1), s => Assert.InRange(s.Speed!.Value, 10, 18));
        var set = Assert.Single(data.Sets);
        Assert.Equal(session.TimeStart, set.Start.UtcDateTime);
        Assert.InRange(set.ExtraDistanceRatio!.Value, -0.01, 0.01);
        Assert.Null(set.DevelopmentMetres); // the cadence does not follow the speed, so it is no fixed gear
        Assert.Equal([1, 5, 15, 30, 60, 300], data.PowerBests!.Select(b => (int)b.Duration.TotalSeconds)); // under 20 minutes
        Assert.All(data.PowerBests!, b => Assert.Equal(300, b.Power, 1e-6));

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
    public async Task Power_bests_cover_the_riders_sessions_for_the_rider_and_their_coach_only()
    {
        const string route = "/api/statistics/me/power-bests";
        using var client = Client(rider.ToString());
        var none = (await client.GetFromJsonAsync<RiderPowerBestsDTO>(route))!;
        Assert.Empty(none.Bests);
        Assert.Empty(none.Sessions);

        var (older, laps) = await SeedAsync(rider, Start.AddDays(-1));
        var (newer, _) = await SeedAsync(rider);
        await SeedAsync(rider, Start.AddDays(-2)); // no recording
        var (theirs, _) = await SeedAsync(other);
        // Harder than any minute inside the session, but before it: not counted.
        await RecordAsync(rider, older.TimeStart.AddMinutes(-3), 60, _ => 900);
        await RecordAsync(rider, older.TimeStart, 400, i => i is >= 100 and < 105 ? 800 : 200);
        await RecordAsync(rider, newer.TimeStart, 90, _ => 350);
        // A second device on the same ride: the latest upload with power wins, one without power takes nothing away.
        await RecordAsync(rider, newer.TimeStart, 90, _ => 340, uploaded: 1);
        await RecordAsync(rider, newer.TimeStart, 90, _ => null, uploaded: 2);
        await RecordAsync(other, theirs.TimeStart, 90, _ => 1500);

        var response = await client.GetAsync(route);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var data = (await response.Content.ReadFromJsonAsync<RiderPowerBestsDTO>())!;
        Assert.False(data.Truncated);
        Assert.Equal([newer.Id, older.Id], data.Sessions.Select(s => s.SessionId));
        Assert.Equal(Facility, data.Sessions[0].FacilityId);
        Assert.All(data.Sessions[0].Bests, b => Assert.Equal(340, b.Power, 1e-6));
        Assert.Equal([1, 5, 15, 30, 60, 300], data.Bests.Select(b => (int)b.Duration.TotalSeconds));
        Assert.Equal((800d, older.Id, older.TimeStart.AddSeconds(100)), (data.Bests[1].Power, data.Bests[1].SessionId, data.Bests[1].Start.UtcDateTime));
        Assert.Equal((340d, newer.Id), (data.Bests[4].Power, data.Bests[4].SessionId));
        // The session page shows the same figures.
        var page = (await client.GetFromJsonAsync<SessionDeviceDataDTO>($"/api/statistics/me/sessions/{older.Id}/device-data"))!;
        Assert.Equal(data.Sessions[1].Bests, page.PowerBests!);

        var period = (await client.GetFromJsonAsync<RiderPowerBestsDTO>($"{route}?to={Start.AddHours(-1):yyyy-MM-ddTHH:mm:ssZ}"))!;
        Assert.Equal(older.Id, Assert.Single(period.Sessions).SessionId);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.GetAsync($"{route}?from=2026-12-02T00:00:00Z&to=2026-12-01T00:00:00Z")).StatusCode);

        using var coach = Client(Coach, $"rider.view|rider|{rider:D}");
        var coachRoute = $"/api/statistics/riders/{rider}/power-bests";
        Assert.Equal(await response.Content.ReadAsStringAsync(), await (await coach.GetAsync(coachRoute)).Content.ReadAsStringAsync());
        using var stranger = Client(Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(coachRoute)).StatusCode);

        factory.Visibility.Hidden.Add(Facility);
        Assert.Empty((await client.GetFromJsonAsync<RiderPowerBestsDTO>(route))!.Sessions);
    }

    [Fact]
    public async Task Power_bests_read_the_latest_200_sessions_and_say_when_there_are_older_ones()
    {
        // The oldest session is the hardest: past the limit it is left out, from the best too.
        List<RidingSession> sessions = [];
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            for (var day = 0; day <= RiderPowerBestEndpoints.MaxSessions; day++)
            {
                var (begin, id, watts) = (Start.AddDays(-day), Guid.NewGuid(), day == RiderPowerBestEndpoints.MaxSessions ? 900 : 300);
                sessions.Add(new RidingSession
                {
                    Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = Facility, StartPassingId = Guid.NewGuid(),
                    EndPassingId = Guid.NewGuid(), TimeStart = begin, TimeEnd = begin.AddMinutes(1), PassingCount = 2, SampleCount = 1,
                    DistanceMetres = 250, MovingTime = TimeSpan.FromMinutes(1), MaxSpeed = 16, ValidEntryCount = 1, StatsProfileUserId = rider
                });
                storage.Add(new DeviceRecording
                {
                    Id = id, UserId = rider, TimeStart = begin, TimeEnd = begin.AddSeconds(4), UploadedAt = begin.AddHours(1), ContentHash = $"{id:N}{id:N}",
                    Data = DeviceRecordingData.From(id, Enumerable.Range(0, 5).Select(i => new DeviceRecord(begin.AddSeconds(i), null, null, null, watts, null)).ToList())
                });
            }
            storage.AddRange(sessions);
            await storage.SaveChangesAsync();
            await SessionPowerBests.RefreshCommittedAsync(storage, [new(rider, sessions[^1].TimeStart, sessions[0].TimeEnd)], TimeProvider.System, default);
            // Read from the stored rows alone.
            await storage.Set<DeviceRecordingData>().ExecuteDeleteAsync();
        }
        using var client = Client(rider.ToString());

        var all = (await client.GetFromJsonAsync<RiderPowerBestsDTO>("/api/statistics/me/power-bests"))!;
        Assert.True(all.Truncated);
        Assert.Equal(sessions.Take(RiderPowerBestEndpoints.MaxSessions).Select(s => s.Id), all.Sessions.Select(s => s.SessionId));
        Assert.All(all.Bests, b => Assert.Equal(300, b.Power, 1e-6));

        // Exactly the limit is not truncated.
        var older = (await client.GetFromJsonAsync<RiderPowerBestsDTO>($"/api/statistics/me/power-bests?to={Start:yyyy-MM-ddTHH:mm:ssZ}"))!;
        Assert.False(older.Truncated);
        Assert.Equal(RiderPowerBestEndpoints.MaxSessions, older.Sessions.Count);
        Assert.All(older.Bests, b => Assert.Equal(900, b.Power, 1e-6));
    }

    [Fact]
    public async Task Power_bests_follow_uploads_additions_and_deletes()
    {
        const string route = "/api/statistics/me/power-bests";
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var fit = Fit(Start.AddMinutes(-1), Start.AddMinutes(40), laps);
        async Task<DeviceRecordingDTO> UploadAsync(RidingSession to, byte[] file) =>
            (await (await client.PostAsync($"/api/statistics/me/sessions/{to.Id}/device-recordings", Form(file))).Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;

        var recording = await UploadAsync(session, fit);
        var uploaded = Assert.Single((await client.GetFromJsonAsync<RiderPowerBestsDTO>(route))!.Sessions);
        Assert.Equal(session.Id, uploaded.SessionId);
        Assert.All(uploaded.Bests, b => Assert.Equal(300, b.Power, 1e-6));

        // A session found later gets its bests when the same file adds its records.
        var (later, _) = await SeedAsync(rider, Start.AddMinutes(25));
        Assert.Equal(recording.Id, (await UploadAsync(later, fit)).Id);
        Assert.Equal([later.Id, session.Id], (await client.GetFromJsonAsync<RiderPowerBestsDTO>(route))!.Sessions.Select(s => s.SessionId));

        // Another recording stays when the first is deleted, and only its session has bests.
        var second = await UploadAsync(later, Fit(later.TimeStart, later.TimeEnd, laps, heartRate: 140));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/me/device-recordings/{recording.Id}")).StatusCode);
        Assert.Equal(later.Id, Assert.Single((await client.GetFromJsonAsync<RiderPowerBestsDTO>(route))!.Sessions).SessionId);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/me/device-recordings/{second.Id}")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<RiderPowerBestsDTO>(route))!.Sessions);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<SessionPower>().AnyAsync());
    }

    /// <summary>A stored recording with one record per second from <paramref name="from"/>.</summary>
    private async Task RecordAsync(Guid owner, DateTime from, int seconds, Func<int, int?> watts, int uploaded = 0)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        var id = Guid.NewGuid();
        storage.Add(new DeviceRecording
        {
            Id = id, UserId = owner, TimeStart = from, TimeEnd = from.AddSeconds(seconds - 1), UploadedAt = Start.AddDays(1).AddMinutes(uploaded),
            ContentHash = $"{id:N}{id:N}",
            Data = DeviceRecordingData.From(id, Enumerable.Range(0, seconds).Select(i => new DeviceRecord(from.AddSeconds(i), null, null, null, watts(i), null)).ToList())
        });
        await storage.SaveChangesAsync();
        await SessionPowerBests.RefreshCommittedAsync(storage, [new(owner, from, from.AddSeconds(seconds))], TimeProvider.System, default);
    }

    [Fact]
    public async Task The_export_service_account_reads_the_device_data_and_riders_do_not()
    {
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var fit = Fit(Start.AddMinutes(-2), Start.AddSeconds(laps[^1].Time + 60), laps, offsetSeconds: -2.3);
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit))).StatusCode);
        var route = $"/api/statistics/export/riders/{rider}/riding-sessions/{session.Id}/device-data";
        // The Export API's service account: its realm role carries statistics.sessions.export.
        using var service = Client(Guid.NewGuid().ToString());
        service.DefaultRequestHeaders.Add("X-Test-Username", "service-account-velotime.export.api");
        service.DefaultRequestHeaders.Add("X-Test-Role", "export-api");

        var response = await service.GetAsync(route);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var own = await (await client.GetAsync($"/api/statistics/me/sessions/{session.Id}/device-data")).Content.ReadAsStringAsync();
        Assert.Equal(own, await response.Content.ReadAsStringAsync());
        Assert.NotEmpty((await response.Content.ReadFromJsonAsync<SessionDeviceDataDTO>())!.Samples);
        // Not that rider's session, or no session at all.
        Assert.Equal(HttpStatusCode.NotFound,
            (await service.GetAsync($"/api/statistics/export/riders/{other}/riding-sessions/{session.Id}/device-data")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await service.GetAsync($"/api/statistics/export/riders/{rider}/riding-sessions/{Guid.NewGuid()}/device-data")).StatusCode);
        // The rider's own token, even with the export permission, is not the service account.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(route)).StatusCode);
        using var granted = Client(rider.ToString(), ExportGrant);
        Assert.Equal(HttpStatusCode.Forbidden, (await granted.GetAsync(route)).StatusCode);
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);

        factory.Visibility.Hidden.Add(Facility);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await service.GetAsync(route)).StatusCode);
    }

    [Fact]
    public async Task Uploads_additions_and_deletes_announce_the_rider_closed_sessions_they_touch()
    {
        // At two hours after Start: A (Start) and L (Start + 25 min, seeded later) have closed, B (Start + 65 min) is open.
        var now = Start.AddHours(2);
        var (a, laps) = await SeedAsync(rider);
        var (b, _) = await SeedAsync(rider, Start.AddMinutes(65));
        var (yesterday, _) = await SeedAsync(rider, Start.AddDays(-1));
        var (theirs, _) = await SeedAsync(other);
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            foreach (var descriptor in services.Where(d => d.ServiceType == typeof(TimeProvider)).ToList()) services.Remove(descriptor);
            services.AddSingleton<TimeProvider>(new FixedClock(now));
        }));
        factory.Visibility.WebsiteUntil[Facility] = DateTimeOffset.UtcNow.AddDays(1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", rider.ToString());
        List<RidingSessionChangedV1> Announced()
        {
            var events = factory.Events.Events.Where(e => e.RiderId == rider || e.SessionId == theirs.Id).ToList();
            factory.Events.Clear();
            return events;
        }
        factory.Events.Clear();

        // A file from a minute before A to 40 minutes after Start: stored up to 10 minutes after A.
        var fit = Fit(Start.AddMinutes(-1), Start.AddMinutes(40), laps);
        var created = await client.PostAsync($"/api/statistics/me/sessions/{a.Id}/device-recordings", Form(fit));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var recording = (await created.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        var announced = Assert.Single(Announced());
        Assert.Equal((a.Id, rider, Facility, RidingSessionChange.Updated), (announced.SessionId, announced.RiderId, announced.FacilityId, announced.Change));
        Assert.Equal(a.TimeEnd.AddHours(1), announced.ClosesAtUtc.UtcDateTime);
        Assert.Equal(now, announced.OccurredAtUtc.UtcDateTime);

        // The same file again adds nothing: nothing to announce.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/statistics/me/sessions/{a.Id}/device-recordings", Form(fit))).StatusCode);
        Assert.Empty(Announced());

        // A late session inside the file: the records added to it announce it, not A again.
        var (late, _) = await SeedAsync(rider, Start.AddMinutes(25));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/statistics/me/sessions/{late.Id}/device-recordings", Form(fit))).StatusCode);
        Assert.Equal([late.Id], Announced().Select(e => e.SessionId));

        // A file during the open session only: nothing yet (it is read again when it closes).
        var during = Fit(b.TimeStart.AddMinutes(-1), b.TimeEnd, laps, heartRate: 140);
        var onB = await client.PostAsync($"/api/statistics/me/sessions/{b.Id}/device-recordings", Form(during));
        Assert.Equal(HttpStatusCode.Created, onB.StatusCode);
        Assert.Empty(Announced());

        // Deleting announces every closed session the recording had records in.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/me/device-recordings/{recording.Id}")).StatusCode);
        var deleted = Announced();
        Assert.Equal(new[] { a.Id, late.Id }.Order(), deleted.Select(e => e.SessionId).Order());
        Assert.All(deleted, e => Assert.Equal(RidingSessionChange.Updated, e.Change));
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.DeleteAsync($"/api/statistics/me/device-recordings/{(await onB.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!.Id}")).StatusCode);
        Assert.Empty(Announced());
        Assert.DoesNotContain(factory.Events.Events, e => e.SessionId == yesterday.Id || e.SessionId == theirs.Id);
    }

    [Fact]
    public async Task Without_a_message_bus_the_api_starts_and_uploads_and_deletes_succeed_without_announcing()
    {
        // Until a deployment has a Service Bus connection or identity, change events are skipped, not fatal.
        await using var noBus = new StatisticsApiFactory { MessageBusConfigured = false };
        await noBus.InitializeDatabaseAsync();
        await using (var scope = noBus.Services.CreateAsyncScope())
            Assert.IsType<DisabledStatisticsEventPublisher>(scope.ServiceProvider.GetRequiredService<Messaging.IStatisticsEventPublisher>());
        // A closed session (the real clock is past its ClosesAt), so the upload and delete have events to skip.
        var (session, laps) = await SeedAsync(rider, host: noBus);
        noBus.Visibility.WebsiteUntil[Facility] = DateTimeOffset.UtcNow.AddDays(1);
        using var client = noBus.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", rider.ToString());

        var created = await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings",
            Form(Fit(Start.AddMinutes(-1), Start.AddMinutes(40), laps)));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var recording = (await created.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/me/device-recordings/{recording.Id}")).StatusCode);
        Assert.Empty(noBus.Events.Events);
    }

    private const string ExportGrant = "statistics.sessions.export|platform|";

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now, TimeSpan.Zero);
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
        Assert.False(await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<DeviceRecordingData>().AnyAsync());
        // Deleted, the same file can be uploaded again.
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit))).StatusCode);
    }

    [Fact]
    public async Task Upload_needs_records_during_the_session_not_only_around_it()
    {
        var (session, laps) = await SeedAsync(rider);
        var (later, _) = await SeedAsync(rider, Start.AddHours(2));
        using var client = Client(rider.ToString());
        var route = $"/api/statistics/me/sessions/{session.Id}/device-recordings";

        // Records before and after the session, none within 10 minutes of any session.
        var gap = Fit(Start.AddHours(-1), session.TimeEnd.AddMinutes(40), laps,
            include: t => t < Start.AddMinutes(-30) || t > session.TimeEnd.AddMinutes(30));
        var response = await client.PostAsync(route, Form(gap));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(DeviceRecordingProblems.NoOverlap, await CodeAsync(response));

        // Records before the session and during another one, none during this one.
        var other = Fit(Start.AddHours(-1), later.TimeEnd, laps, include: t => t < Start.AddMinutes(-30) || t >= later.TimeStart);
        response = await client.PostAsync(route, Form(other));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(DeviceRecordingProblems.NoOverlap, await CodeAsync(response));

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<DeviceRecording>().AnyAsync(r => r.UserId == rider));
    }

    [Fact]
    public async Task The_same_file_again_is_checked_for_overlap_and_adds_the_records_now_near_a_session()
    {
        var (session, laps) = await SeedAsync(rider);
        var (yesterday, _) = await SeedAsync(rider, Start.AddDays(-1));
        using var client = Client(rider.ToString());
        // From a minute before the session to 40 minutes after its start.
        var fit = Fit(Start.AddMinutes(-1), Start.AddMinutes(40), laps);
        var created = (await (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit)))
            .Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        Assert.Equal(session.TimeEnd.AddMinutes(10), created.TimeEnd.UtcDateTime, TimeSpan.FromSeconds(1));

        // (a) Not "already uploaded" for a session the file does not overlap.
        var elsewhere = await client.PostAsync($"/api/statistics/me/sessions/{yesterday.Id}/device-recordings", Form(fit));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, elsewhere.StatusCode);
        Assert.Equal(DeviceRecordingProblems.NoOverlap, await CodeAsync(elsewhere));

        // (b) A session that was not there at the first upload (late passings, a recompute) gets its records.
        var (later, _) = await SeedAsync(rider, Start.AddMinutes(25));
        var again = await client.PostAsync($"/api/statistics/me/sessions/{later.Id}/device-recordings", Form(fit));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var widened = (await again.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        Assert.Equal(created.Id, widened.Id);
        Assert.Equal(created.TimeStart, widened.TimeStart);
        Assert.Equal(Start.AddMinutes(40), widened.TimeEnd.UtcDateTime);
        var data = (await client.GetFromJsonAsync<SessionDeviceDataDTO>($"/api/statistics/me/sessions/{later.Id}/device-data"))!;
        Assert.Equal(created.Id, Assert.Single(data.Recordings).Id);
        Assert.NotEmpty(data.Samples);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            // Contiguous now: the minutes between the sessions are within 10 minutes of one of them.
            Assert.Equal(41 * 60 + 1, (await storage.Set<DeviceRecordingData>().SingleAsync(d => d.RecordingId == created.Id)).Records().Count);
        }

        // Nothing new: 200 with the same recording.
        var unchanged = await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit));
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        Assert.Equal(widened with { SpeedAvailable = true }, await unchanged.Content.ReadFromJsonAsync<DeviceRecordingDTO>());
    }

    [Fact]
    public async Task The_same_file_again_adds_the_temperatures_a_recording_was_stored_without()
    {
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var fit = Fit(Start.AddMinutes(-2), Start.AddSeconds(laps[^1].Time + 60), laps);
        var upload = $"/api/statistics/me/sessions/{session.Id}/device-recordings";
        var recording = (await (await client.PostAsync(upload, Form(fit))).Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // As stored before temperatures were kept.
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var data = await storage.Set<DeviceRecordingData>().SingleAsync(d => d.RecordingId == recording.Id);
            data.Set(data.Records().Select(r => r with { Temperature = null }).ToList());
            await storage.SaveChangesAsync();
        }
        var route = $"/api/statistics/me/sessions/{session.Id}/device-data";
        var before = (await client.GetFromJsonAsync<SessionDeviceDataDTO>(route))!.Samples;
        Assert.All(before, s => Assert.Null(s.Temperature));
        factory.Events.Clear();

        var again = await client.PostAsync(upload, Form(fit));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var after = (await client.GetFromJsonAsync<SessionDeviceDataDTO>(route))!.Samples;
        Assert.All(after, s => Assert.Equal(297.15, s.Temperature!.Value, 6));
        Assert.Equal(before, after.Select(s => s with { Temperature = null }));
        Assert.DoesNotContain(factory.Events.Events, e => e.RiderId == rider);
    }

    [Fact]
    public async Task A_session_takes_at_most_ten_recordings()
    {
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var route = $"/api/statistics/me/sessions/{session.Id}/device-recordings";
        for (var i = 0; i < Endpoints.DeviceRecordingEndpoints.MaxRecordingsPerSession; i++)
            Assert.Equal(HttpStatusCode.Created,
                (await client.PostAsync(route, Form(Fit(Start, session.TimeEnd, laps, heartRate: (byte)(120 + i))))).StatusCode);

        var eleventh = await client.PostAsync(route, Form(Fit(Start, session.TimeEnd, laps, heartRate: 100)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, eleventh.StatusCode);
        Assert.Equal(DeviceRecordingProblems.TooMany, await CodeAsync(eleventh));
        // A file already stored is still answered.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(route, Form(Fit(Start, session.TimeEnd, laps, heartRate: 120)))).StatusCode);
        var data = (await client.GetFromJsonAsync<SessionDeviceDataDTO>($"/api/statistics/me/sessions/{session.Id}/device-data"))!;
        Assert.Equal(Endpoints.DeviceRecordingEndpoints.MaxRecordingsPerSession, data.Recordings.Count);
    }

    [Fact]
    public async Task A_recording_spanning_a_session_without_records_in_it_is_not_on_that_session()
    {
        // Sessions A, B and C half an hour apart; the device recorded A and C and was stopped during B.
        var (a, laps) = await SeedAsync(rider);
        var (b, _) = await SeedAsync(rider, Start.AddMinutes(30));
        var (c, _) = await SeedAsync(rider, Start.AddMinutes(60));
        using var client = Client(rider.ToString());
        var route = $"/api/statistics/me/sessions/{b.Id}/device-recordings";
        for (var i = 0; i < Endpoints.DeviceRecordingEndpoints.MaxRecordingsPerSession; i++)
            Assert.Equal(HttpStatusCode.Created,
                (await client.PostAsync(route, Form(Fit(b.TimeStart, b.TimeEnd, laps, heartRate: (byte)(120 + i))))).StatusCode);
        var fit = Fit(a.TimeStart.AddMinutes(-1), c.TimeEnd.AddMinutes(1), laps,
            include: t => t <= a.TimeEnd.AddMinutes(1) || t >= c.TimeStart.AddMinutes(-1));

        // B's ten recordings do not count against it: it has no records in B.
        var created = await client.PostAsync($"/api/statistics/me/sessions/{a.Id}/device-recordings", Form(fit));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var recording = (await created.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        Assert.True(recording.TimeStart.UtcDateTime < b.TimeStart && recording.TimeEnd.UtcDateTime > b.TimeEnd);

        var onA = (await client.GetFromJsonAsync<SessionDeviceDataDTO>($"/api/statistics/me/sessions/{a.Id}/device-data"))!;
        Assert.Equal(recording.Id, Assert.Single(onA.Recordings).Id);
        var onC = (await client.GetFromJsonAsync<SessionDeviceDataDTO>($"/api/statistics/me/sessions/{c.Id}/device-data"))!;
        Assert.Equal(recording.Id, Assert.Single(onC.Recordings).Id);
        // Not on B, and not one of B's ten either.
        var onB = (await client.GetFromJsonAsync<SessionDeviceDataDTO>($"/api/statistics/me/sessions/{b.Id}/device-data"))!;
        Assert.Equal(Endpoints.DeviceRecordingEndpoints.MaxRecordingsPerSession, onB.Recordings.Count);
        Assert.DoesNotContain(onB.Recordings, r => r.Id == recording.Id);
    }

    [Fact]
    public async Task A_failed_save_of_the_same_file_again_is_not_answered_as_success()
    {
        var (session, laps) = await SeedAsync(rider);
        var fit = Fit(Start.AddMinutes(-1), Start.AddMinutes(40), laps);
        using (var client = Client(rider.ToString()))
            Assert.Equal(HttpStatusCode.Created,
                (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit))).StatusCode);
        var (later, _) = await SeedAsync(rider, Start.AddMinutes(25));
        var failing = new FailingDataSave();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<StatisticsDbContext>(options => options.AddInterceptors(failing))));
        factory.Visibility.WebsiteUntil[Facility] = DateTimeOffset.UtcNow.AddDays(1);
        using var failingClient = host.CreateClient();
        failingClient.DefaultRequestHeaders.Add("X-Test-Subject", rider.ToString());

        HttpStatusCode? status = null;
        try
        {
            using var response = await failingClient.PostAsync($"/api/statistics/me/sessions/{later.Id}/device-recordings", Form(fit));
            status = response.StatusCode;
        }
        catch (DbUpdateException)
        {
            // The test server rethrows the unhandled failure to the client.
        }

        Assert.True(failing.Fired);
        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.NotEqual(HttpStatusCode.Created, status);
    }

    [ApiPostgreSqlFact]
    public async Task The_same_file_again_concurrently_is_answered_with_the_stored_recording()
    {
        var (session, laps) = await SeedAsync(rider);
        var fit = Fit(Start.AddMinutes(-1), Start.AddMinutes(40), laps);
        DeviceRecordingDTO created;
        using (var client = Client(rider.ToString()))
            created = (await (await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit)))
                .Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        var (later, _) = await SeedAsync(rider, Start.AddMinutes(25));
        // The other request stores one of the new records just before this one saves, so this one saves over a newer revision.
        DeviceRecord? theirs = null;
        var racing = new FailingDataSave(async data =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var other = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var stored = await other.Set<DeviceRecordingData>().SingleAsync(d => d.RecordingId == data.RecordingId);
            var records = stored.Records();
            theirs = data.Records()[^1] with { HeartRate = 99 };
            stored.Set([.. records, theirs.Value]);
            await other.SaveChangesAsync();
        });
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<StatisticsDbContext>(options => options.AddInterceptors(racing))));
        factory.Visibility.WebsiteUntil[Facility] = DateTimeOffset.UtcNow.AddDays(1);
        using var racingClient = host.CreateClient();
        racingClient.DefaultRequestHeaders.Add("X-Test-Subject", rider.ToString());

        var again = await racingClient.PostAsync($"/api/statistics/me/sessions/{later.Id}/device-recordings", Form(fit));

        Assert.True(racing.Fired);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var widened = (await again.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        Assert.Equal(created.Id, widened.Id);
        Assert.Equal(Start.AddMinutes(40), widened.TimeEnd.UtcDateTime);
        await using var check = factory.Services.CreateAsyncScope();
        var kept = (await check.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<DeviceRecordingData>()
            .SingleAsync(d => d.RecordingId == created.Id)).Records();
        // Theirs is kept and the rest added: neither request overwrote the other.
        Assert.Equal(41 * 60 + 1, kept.Count);
        Assert.Equal(theirs, kept[^1]);
    }

    [ApiPostgreSqlFact]
    public async Task A_new_file_stored_concurrently_without_its_records_still_gets_them()
    {
        var (session, laps) = await SeedAsync(rider);
        // A pod of the release before stores the recording first; its records are not in the new table.
        var id = Guid.NewGuid();
        var fit = Fit(Start.AddMinutes(-1), session.TimeEnd.AddMinutes(1), laps);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(fit));
        var racing = new FailingDataSave(async data =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var other = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            other.Add(new DeviceRecording
            {
                Id = id, UserId = rider, TimeStart = data.TimeStart, TimeEnd = data.Times()[^1], UploadedAt = Start, ContentHash = hash
            });
            await other.SaveChangesAsync();
        }, EntityState.Added);
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<StatisticsDbContext>(options => options.AddInterceptors(racing))));
        factory.Visibility.WebsiteUntil[Facility] = DateTimeOffset.UtcNow.AddDays(1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", rider.ToString());

        var response = await client.PostAsync($"/api/statistics/me/sessions/{session.Id}/device-recordings", Form(fit));

        Assert.True(racing.Fired);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, (await response.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!.Id);
        await using var check = factory.Services.CreateAsyncScope();
        var stored = await check.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<DeviceRecordingData>().SingleAsync(d => d.RecordingId == id);
        Assert.NotEmpty(stored.Records());
    }

    /// <summary>Intercepts the save that adds records to an existing recording (or stores a new one, by <paramref name="state"/>): by default fails it with an error that is
    /// neither a conflict nor a unique violation, or runs <paramref name="before"/> with the data being saved first.</summary>
    private sealed class FailingDataSave(Func<DeviceRecordingData, Task>? before = null, EntityState state = EntityState.Modified) : SaveChangesInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var entries = eventData.Context!.ChangeTracker.Entries().ToList();
            if (!Fired && entries.FirstOrDefault(e => e.Entity is DeviceRecordingData && e.State == state)?.Entity
                    is DeviceRecordingData changed)
            {
                Fired = true;
                if (before is null)
                    throw new DbUpdateException("injected save failure", new InvalidOperationException("not a unique violation"));
                await before(changed);
            }
            return result;
        }
    }

    [Fact]
    public async Task A_zipped_FIT_file_is_read_and_is_the_same_file_as_the_FIT_file()
    {
        var (session, laps) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var route = $"/api/statistics/me/sessions/{session.Id}/device-recordings";
        var fit = Fit(Start.AddMinutes(-1), session.TimeEnd.AddMinutes(1), laps);

        var zipped = await client.PostAsync(route, Form(Zip(("12345_ACTIVITY.fit", fit)), "12345.zip"));
        Assert.Equal(HttpStatusCode.Created, zipped.StatusCode);
        var recording = (await zipped.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!;
        Assert.Equal("Garmin Fenix 8", recording.DeviceName);
        var plain = await client.PostAsync(route, Form(fit));
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(recording.Id, (await plain.Content.ReadFromJsonAsync<DeviceRecordingDTO>())!.Id);

        var two = await client.PostAsync(route, Form(Zip(("a.fit", fit), ("b.fit", fit)), "two.zip"));
        Assert.Equal(HttpStatusCode.BadRequest, two.StatusCode);
        Assert.Equal(DeviceRecordingProblems.Unreadable, await CodeAsync(two));
        // Named .fit, but a ZIP whose entry decompresses past 10 MB.
        var bomb = await client.PostAsync(route, Form(Zip(("ride.fit", new byte[Endpoints.DeviceRecordingEndpoints.MaxFileBytes + 1])), "ride.fit"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, bomb.StatusCode);
        Assert.Equal(DeviceRecordingProblems.TooLarge, await CodeAsync(bomb));
    }

    [Fact]
    public async Task A_body_over_the_framework_limits_gets_the_coded_413()
    {
        var (session, _) = await SeedAsync(rider);
        using var client = Client(rider.ToString());
        var route = $"/api/statistics/me/sessions/{session.Id}/device-recordings";
        var large = new byte[Endpoints.DeviceRecordingEndpoints.MaxRequestBytes + 1024 * 1024];

        // With a Content-Length, and chunked (read until the form reader's limit).
        var sized = await client.PostAsync(route, Form(large));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, sized.StatusCode);
        Assert.Equal(DeviceRecordingProblems.TooLarge, await CodeAsync(sized));
        using var chunked = new UnsizedContent(Form(large));
        var streamed = await client.PostAsync(route, chunked);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, streamed.StatusCode);
        Assert.Equal(DeviceRecordingProblems.TooLarge, await CodeAsync(streamed));

        // A malformed multipart body is unreadable, not too large.
        using var malformed = new ByteArrayContent("--x\r\nnot a part"u8.ToArray());
        malformed.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=x");
        var broken = await client.PostAsync(route, malformed);
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Equal(DeviceRecordingProblems.Unreadable, await CodeAsync(broken));

        // A body that ends inside the file part.
        using var truncated = new ByteArrayContent("--b\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.fit\"\r\n\r\nabc"u8.ToArray());
        truncated.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=b");
        var cut = await client.PostAsync(route, truncated);
        Assert.Equal(HttpStatusCode.BadRequest, cut.StatusCode);
        Assert.Equal(DeviceRecordingProblems.Unreadable, await CodeAsync(cut));
    }

    /// <summary>A body sent without a Content-Length.</summary>
    private sealed class UnsizedContent : HttpContent
    {
        private readonly HttpContent inner;

        public UnsizedContent(HttpContent inner)
        {
            this.inner = inner;
            Headers.ContentType = inner.Headers.ContentType;
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => inner.CopyToAsync(stream);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        return stream.ToArray();
    }

    /// <summary>A session of <see cref="Laps"/> 250 m laps with lap times varying between about 16 and 20 seconds.</summary>
    private async Task<(RidingSession Session, List<(double Time, double Distance)> Laps)> SeedAsync(Guid owner, DateTime? start = null,
        StatisticsApiFactory? host = null)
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
        await using var scope = (host ?? factory).Services.CreateAsyncScope();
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
    private static byte[] Fit(DateTime from, DateTime to, List<(double Time, double Distance)> laps, double offsetSeconds = 0, bool records = true,
        Func<DateTime, bool>? include = null, byte heartRate = 150)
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
            if (include is not null && !include(time)) continue;
            var record = new RecordMesg();
            record.SetTimestamp(new FitDateTime(time));
            record.SetDistance((float)(100_000 + Truth((time - Start).TotalSeconds - offsetSeconds)));
            record.SetHeartRate(heartRate);
            record.SetPower(300);
            record.SetCadence(95);
            record.SetTemperature(24);
            encoder.Write(record);
        }
        encoder.Close();
        return stream.ToArray();
    }

    private static MultipartFormDataContent Form(byte[] content, string fileName = "ride.fit")
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.ant.fit");
        return new MultipartFormDataContent { { file, "file", fileName } };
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
