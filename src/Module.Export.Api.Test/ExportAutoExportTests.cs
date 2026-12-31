using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Service;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Interface.Messages;

namespace VeloTime.Module.Export.Api.Test;

/// <summary>Auto-export (docs/session-export-plan.md, phase 3): session events, the auto-export worker and title updates.</summary>
public sealed class ExportAutoExportTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly Guid RiderId = Guid.Parse("0b6f5d1e-6a52-4d2c-9a39-2a9b5d1e0c11");
    private static readonly Guid SessionId = Guid.Parse("5e0c1b2a-3d4e-4f50-8a61-7b8c9d0e1f20");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ExportTextSettings Text = new("en", "en-GB", "m", "km/h");
    private ExportApiFactory factory = null!;

    public async Task InitializeAsync()
    {
        if (database.ConnectionString is null) return;
        await database.ResetAsync();
        factory = new ExportApiFactory(database);
    }

    public Task DisposeAsync()
    {
        factory?.Dispose();
        return Task.CompletedTask;
    }

    private async Task ConnectAsync(HttpClient client)
    {
        using var authorize = await client.PostAsJsonAsync("/api/export/me/connections/strava/authorize", new StartExportConnectionRequest("/me"));
        var url = (await authorize.Content.ReadFromJsonAsync<ExportAuthorizeDTO>(Json))!.AuthorizeUrl;
        var state = Uri.UnescapeDataString(new Uri(url).Query.TrimStart('?').Split('&').Single(p => p.StartsWith("state=")).Split('=', 2)[1]);
        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-1", "refresh-1", factory.Time.Now.AddDays(30), 98765));
        using var response = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
            new CompleteExportConnectionRequest("the-code", state, "read,activity:write", null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SetAutoExportAsync(HttpClient client, bool enabled, ExportTextSettings? text = null) =>
        await client.PutAsJsonAsync("/api/export/me/connections/strava/auto-export", new UpdateAutoExportRequest(enabled, text ?? Text));

    /// <summary>A session starting <paramref name="startsIn"/> from now with laps of the given seconds; closes an hour after its end.</summary>
    private ExportSessionData Session(TimeSpan startsIn, params double[] laps)
    {
        var start = factory.Time.Now + startsIn;
        var samples = new List<RiderSessionSampleDTO>();
        var at = 0.0;
        foreach (var seconds in laps)
        {
            samples.Add(new(start.AddSeconds(at), start.AddSeconds(at + seconds), TimeSpan.FromSeconds(seconds), 250, 250 / seconds, 250));
            at += seconds;
        }
        var end = start.AddSeconds(at);
        var summary = new RiderSessionSummaryDTO(SessionId, Guid.NewGuid(), start, end, TimeSpan.FromSeconds(at), TimeSpan.FromSeconds(at),
            250 * laps.Length, 250 * laps.Length / at, laps.Max(l => 250 / l), 3, [], ClosesAt: end.AddHours(1));
        var data = new ExportSessionData(new RiderSessionDetailDTO(summary, []), new RiderSessionSamplesDTO(samples, false), "Sola Arena",
            ExportCourse.Empty);
        factory.Sessions.Sessions[SessionId] = data;
        return data;
    }

    private static RidingSessionChangedV1 Changed(ExportSessionData data, RidingSessionChange change = RidingSessionChange.Created) =>
        new(Guid.NewGuid(), SessionId, RiderId, data.Detail.Session.FacilityId, data.Detail.Session.TimeStart, data.Detail.Session.TimeEnd,
            data.Detail.Session.ClosesAt!.Value, change, DateTimeOffset.UtcNow);

    private async Task<List<ExportJobDTO>> ExportsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!;

    [PostgresFact]
    public async Task Turning_auto_export_on_needs_a_connection_and_valid_text_settings()
    {
        using var client = factory.Rider(RiderId);
        using (var notConnected = await SetAutoExportAsync(client, true)) Assert.Equal(HttpStatusCode.Conflict, notConnected.StatusCode);

        await ConnectAsync(client);
        using (var invalid = await SetAutoExportAsync(client, true, Text with { SpeedUnit = "knots" }))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var on = await SetAutoExportAsync(client, true))
        {
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
            var connection = (await on.Content.ReadFromJsonAsync<ExportConnectionDTO>(Json))!;
            Assert.True(connection.AutoExport);
            Assert.True(connection.AutoExportAvailable);
        }

        await using var db = factory.Db();
        var stored = await db.Connections.SingleAsync();
        Assert.Equal(factory.Time.Now.UtcDateTime, stored.AutoExportFrom);
        Assert.Equal(Text, stored.Text);

        using var off = await SetAutoExportAsync(client, false, null);
        Assert.False((await off.Content.ReadFromJsonAsync<ExportConnectionDTO>(Json))!.AutoExport);
    }

    [PostgresFact]
    public async Task A_closed_session_is_sent_once_with_a_title_written_by_export()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18, 17, 16);
        var conditions = new RiderSessionConditionsDTO(SessionId, data.Detail.Session.FacilityId, "Indoor", 1, 1.184, 1.184, 1.184, false, null,
            101_325, 294.55, 0.45, "FacilitySensor", null, null);
        factory.Sessions.Sessions[SessionId] = data = data with { Conditions = conditions };

        await factory.HandleAsync(Changed(data));
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        Assert.False(await factory.RunAutoExportAsync());

        // Ten minutes after the session closes.
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());
        Assert.False(await factory.RunAutoExportAsync());

        var job = Assert.Single(await ExportsAsync(client));
        Assert.True(job.Automatic);
        Assert.Equal(ExportJobStatus.Queued, job.Status);
        await using (var db = factory.Db())
        {
            var stored = await db.Jobs.SingleAsync();
            Assert.Equal("Track session at Sola Arena", stored.Name);
            Assert.StartsWith("Distance: 1,000 m\n", stored.Description);
            Assert.Contains("\nConditions: 21.4 °C, humidity 45 %, 1,013 hPa, air density 1.184 kg/m³.", stored.Description);
            Assert.Equal(FitActivityWriter.Write(ExportActivityBuilder.Build(data.Detail.Session, data.Samples, data.Course, conditions: conditions)), stored.File);
            Assert.Equal(ExportContentHash.Of(data.Detail.Session, data.Samples), stored.ContentHash);
            Assert.Empty(db.SessionWatches);
        }

        // Another event for the same session never sends it twice.
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.Single(await ExportsAsync(client));
    }

    [PostgresFact]
    public async Task Automatic_sends_split_laps_at_the_riders_saved_points_for_the_facility()
    {
        var (finish, red) = (Guid.NewGuid(), Guid.NewGuid());
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 9, 9, 9, 9);
        data = data with
        {
            Samples = new RiderSessionSamplesDTO(data.Samples.Samples.Select((sample, i) => sample with
            {
                CoursePointStartId = i % 2 == 0 ? finish : red, CoursePointEndId = i % 2 == 0 ? red : finish
            }).ToList(), false)
        };
        factory.Sessions.Sessions[SessionId] = data;
        // Another facility's choice, and another rider's for this one, don't count.
        (await SaveLapPointsAsync(client, Guid.NewGuid(), finish)).Dispose();
        using (var other = factory.Rider(Guid.NewGuid())) (await SaveLapPointsAsync(other, data.Detail.Session.FacilityId, finish)).Dispose();
        (await SaveLapPointsAsync(client, data.Detail.Session.FacilityId, red)).Dispose();

        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());

        await using var db = factory.Db();
        var stored = await db.Jobs.SingleAsync();
        byte[] File(params Guid[] points) =>
            FitActivityWriter.Write(ExportActivityBuilder.Build(data.Detail.Session, data.Samples, data.Course, lapPoints: points));
        Assert.Equal(File(red), stored.File);
        Assert.NotEqual(File(), stored.File);
        Assert.NotEqual(File(finish), stored.File);
        // The choice is no part of what makes an export out of date.
        Assert.Equal(ExportContentHash.Of(data.Detail.Session, data.Samples), stored.ContentHash);
    }

    private static Task<HttpResponseMessage> SaveLapPointsAsync(HttpClient client, Guid facilityId, params Guid[] points) =>
        client.PutAsJsonAsync($"/api/export/me/lap-points/{facilityId}", new UpdateExportLapPointsRequest(points));

    [PostgresFact]
    public async Task Lap_points_are_saved_per_rider_and_facility()
    {
        using var client = factory.Rider(RiderId);
        async Task<List<ExportLapPointsDTO>> Saved(HttpClient rider) =>
            (await rider.GetFromJsonAsync<List<ExportLapPointsDTO>>("/api/export/me/lap-points", Json))!;
        var (facility, sprint, finish) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.Empty(await Saved(client));

        // No connection is needed: downloads start with the points too.
        (await SaveLapPointsAsync(client, facility, sprint)).Dispose();
        using (var replaced = await SaveLapPointsAsync(client, facility, sprint, finish, sprint))
            Assert.Equal([sprint, finish], (await replaced.Content.ReadFromJsonAsync<ExportLapPointsDTO>(Json))!.CoursePointIds);
        var saved = Assert.Single(await Saved(client));
        Assert.Equal(facility, saved.FacilityId);
        Assert.Equal([sprint, finish], saved.CoursePointIds);
        using (var other = factory.Rider(Guid.NewGuid())) Assert.Empty(await Saved(other));

        using (var empty = await SaveLapPointsAsync(client, facility, Guid.Empty)) Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        using (var many = await SaveLapPointsAsync(client, facility, Enumerable.Range(0, ExportLimits.MaximumLapPoints + 1).Select(_ => Guid.NewGuid()).ToArray()))
            Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        using (var none = await client.PutAsJsonAsync($"/api/export/me/lap-points/{facility}", new { })) Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Single(await Saved(client));

        (await SaveLapPointsAsync(client, facility)).Dispose();
        Assert.Empty(await Saved(client));

        await using (var db = factory.Db())
        {
            db.LapPointChoices.AddRange(Enumerable.Range(0, ExportLimits.MaximumLapPointFacilities - 1).Select(_ =>
                new Model.ExportLapPointChoice { UserId = RiderId, FacilityId = Guid.NewGuid(), CoursePointIds = [sprint] }));
            await db.SaveChangesAsync();
        }
        using (var last = await SaveLapPointsAsync(client, facility, sprint)) Assert.Equal(HttpStatusCode.OK, last.StatusCode);
        using (var full = await SaveLapPointsAsync(client, Guid.NewGuid(), sprint)) Assert.Equal(HttpStatusCode.BadRequest, full.StatusCode);
        using (var change = await SaveLapPointsAsync(client, facility, finish)) Assert.Equal(HttpStatusCode.OK, change.StatusCode);
    }

    [PostgresFact]
    public async Task Sessions_are_not_watched_or_sent_unless_the_rider_asked_for_it()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        var data = Session(TimeSpan.FromMinutes(5), 18, 18);

        // Auto-export off and never sent: the event is dropped.
        await factory.HandleAsync(Changed(data));
        await using (var db = factory.Db()) Assert.Empty(db.SessionWatches);

        // Turned on after the session started: not sent.
        factory.Time.Advance(TimeSpan.FromMinutes(10));
        (await SetAutoExportAsync(client, true)).Dispose();
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromHours(1);
        Assert.True(await factory.RunAutoExportAsync());
        Assert.Empty(await ExportsAsync(client));
    }

    [PostgresFact]
    public async Task A_session_that_grew_is_looked_at_again_once_it_closes()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var first = Session(TimeSpan.FromMinutes(5), 18, 18);
        await factory.HandleAsync(Changed(first));

        factory.Time.Now = first.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        // The rider came back before the first close (the event for that is still on its way).
        var grown = Session(TimeSpan.FromMinutes(-60), Enumerable.Repeat(18.0, 200).ToArray());
        Assert.True(await factory.RunAutoExportAsync());
        Assert.Empty(await ExportsAsync(client));
        await using (var db = factory.Db())
            Assert.Equal((grown.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10)).UtcDateTime, (await db.SessionWatches.SingleAsync()).DueAt);

        factory.Time.Now = grown.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());
        Assert.Single(await ExportsAsync(client));
    }

    [PostgresFact]
    public async Task A_recompute_after_sending_flags_the_export_and_updates_the_title_on_strava()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18, 17);
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());
        Assert.Equal(ExportJobStatus.Done, Assert.Single(await ExportsAsync(client)).Status);

        // A configuration change recomputes the session: one lap faster.
        var recomputed = Session(TimeSpan.Zero, 18, 18, 15);
        recomputed = recomputed with
        {
            Detail = recomputed.Detail with { Session = recomputed.Detail.Session with { TimeStart = data.Detail.Session.TimeStart } }
        };
        factory.Sessions.Sessions[SessionId] = recomputed;
        factory.Time.Advance(TimeSpan.FromDays(1));
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        Assert.True(await factory.RunAutoExportAsync());

        var job = Assert.Single(await ExportsAsync(client));
        Assert.True(job.OutOfDate);
        Assert.Equal(ExportJobStatus.Done, job.Status);

        factory.Strava.Reply(HttpStatusCode.OK, """{"id":3030}""");
        Assert.True(await factory.RunWorkerAsync());
        var update = factory.Strava.Requests[^1];
        Assert.Equal(HttpMethod.Put, update.Method);
        Assert.Equal("/api/v3/activities/3030", update.Path);
        Assert.Contains("name=Track+session+at+Sola+Arena", update.Body);
        Assert.Contains("description=", update.Body);
        Assert.False(await factory.RunWorkerAsync());
        await using var db = factory.Db();
        Assert.Null((await db.Jobs.SingleAsync()).UpdateDueAt);
    }

    /// <summary>A device recording covering the session: heart rate 150 and power 300 every second, half a second past the passings.</summary>
    private static SessionDeviceDataDTO Device(ExportSessionData data, DateTimeOffset uploadedAt)
    {
        var session = data.Detail.Session;
        var seconds = (int)(session.TimeEnd - session.TimeStart).TotalSeconds;
        return new([new DeviceRecordingDTO(Guid.Parse("de000000-0000-4000-8000-000000000002"), DeviceRecordingSources.Upload, "Garmin Fenix 8",
                session.TimeStart, session.TimeEnd, uploadedAt, false)],
            Enumerable.Range(0, seconds).Select(k => new DeviceSampleDTO(session.TimeStart.AddSeconds(k + 0.5), null, null, 150, 300, null)).ToList(),
            []);
    }

    [PostgresFact]
    public async Task A_session_with_device_data_is_sent_merged_and_flagged_when_its_recording_goes()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var plain = Session(TimeSpan.FromMinutes(5), 18, 18, 17, 16);
        var data = plain with { Device = Device(plain, factory.Time.Now) };
        factory.Sessions.Sessions[SessionId] = data;
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());

        await using (var db = factory.Db())
        {
            var stored = await db.Jobs.SingleAsync();
            Assert.Equal(ExportContentHash.Of(data.Detail.Session, data.Samples, data.Device), stored.ContentHash);
            Assert.NotEqual(ExportContentHash.Of(data.Detail.Session, data.Samples), stored.ContentHash);
            Assert.EndsWith("\nHeart rate and power: Garmin Fenix 8\n\nTimed by VeloTime", stored.Description);
            // The file is the merged activity.
            var merged = ExportActivityBuilder.Build(data.Detail.Session, data.Samples, data.Course, data.Device);
            Assert.Equal(FitActivityWriter.Write(merged), stored.File);
            Assert.NotEqual(FitActivityWriter.Write(ExportActivityBuilder.Build(data.Detail.Session, data.Samples, data.Course)), stored.File);
        }
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());

        // The rider deletes the recording: Statistics announces the session again.
        factory.Sessions.Sessions[SessionId] = data with { Device = new SessionDeviceDataDTO([], [], []) };
        factory.Time.Advance(TimeSpan.FromHours(1));
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        Assert.True(await factory.RunAutoExportAsync());

        var job = Assert.Single(await ExportsAsync(client));
        Assert.True(job.OutOfDate);
        await using var check = factory.Db();
        var updated = await check.Jobs.SingleAsync();
        // The activity on Strava still holds the device data it was sent with: its description keeps saying so.
        Assert.EndsWith("\nHeart rate and power: Garmin Fenix 8\n\nTimed by VeloTime", updated.Description);
        Assert.Null(updated.UpdateDueAt);
        Assert.False(await factory.RunWorkerAsync());
    }

    [PostgresFact]
    public async Task A_recording_added_after_a_send_flags_the_export_but_leaves_its_text()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18, 17, 16);
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());
        string sent;
        await using (var db = factory.Db()) sent = (await db.Jobs.SingleAsync()).Description!;

        // The rider uploads a device file: Statistics announces the session again.
        factory.Sessions.Sessions[SessionId] = data with { Device = Device(data, factory.Time.Now) };
        factory.Time.Advance(TimeSpan.FromHours(1));
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        Assert.True(await factory.RunAutoExportAsync());

        Assert.True(Assert.Single(await ExportsAsync(client)).OutOfDate);
        await using var check = factory.Db();
        var job = await check.Jobs.SingleAsync();
        // Strava has the timing-only file until the rider sends it again: no device line.
        Assert.Equal(sent, job.Description);
        Assert.DoesNotContain("Garmin", job.Description);
        Assert.Null(job.UpdateDueAt);
        Assert.False(await factory.RunWorkerAsync());
        Assert.DoesNotContain(factory.Strava.Requests, r => r.Method == HttpMethod.Put);
    }

    [PostgresFact]
    public async Task A_recompute_of_a_session_sent_with_device_data_updates_the_timing_and_keeps_the_device_line()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var plain = Session(TimeSpan.FromMinutes(5), 18, 18, 17, 16);
        var data = plain with { Device = Device(plain, factory.Time.Now) };
        factory.Sessions.Sessions[SessionId] = data;
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());

        // A recompute changes the top speed; the recording was deleted meanwhile, so the session has no device data.
        var recomputed = data with
        {
            Detail = data.Detail with { Session = data.Detail.Session with { MaxSpeed = 20 } },
            Device = new SessionDeviceDataDTO([], [], []),
        };
        factory.Sessions.Sessions[SessionId] = recomputed;
        factory.Time.Advance(TimeSpan.FromHours(1));
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        Assert.True(await factory.RunAutoExportAsync());

        await using (var db = factory.Db())
        {
            var job = await db.Jobs.SingleAsync();
            Assert.NotNull(job.OutOfDateAt);
            Assert.NotNull(job.UpdateDueAt);
            Assert.Contains("Top speed: 72.000 km/h", job.Description);
            Assert.EndsWith("\nHeart rate and power: Garmin Fenix 8\n\nTimed by VeloTime", job.Description);
        }
        factory.Strava.Reply(HttpStatusCode.OK, """{"id":3030}""");
        Assert.True(await factory.RunWorkerAsync());
        var update = factory.Strava.Requests[^1];
        Assert.Equal(HttpMethod.Put, update.Method);
        Assert.Contains(Uri.EscapeDataString("Heart rate and power: Garmin Fenix 8").Replace("%20", "+"), update.Body);
    }

    [PostgresFact]
    public async Task Statistics_failures_are_retried_with_backoff()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18);
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        factory.Sessions.Failure = new HttpRequestException("statistics down");

        Assert.True(await factory.RunAutoExportAsync());
        Assert.False(await factory.RunAutoExportAsync());
        await using (var db = factory.Db())
        {
            var watch = await db.SessionWatches.SingleAsync();
            Assert.Equal(1, watch.Attempts);
            Assert.Equal(factory.Time.Now.UtcDateTime + TimeSpan.FromMinutes(2), watch.DueAt);
        }

        factory.Sessions.Failure = null;
        factory.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.True(Assert.Single(await ExportsAsync(client)).Automatic);
    }

    [PostgresFact]
    public async Task Conditions_that_stay_unreadable_neither_stop_a_send_nor_strip_a_sent_line()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18);
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        factory.Sessions.ConditionsDown = true;

        async Task RunToTheLastAttemptAsync()
        {
            for (var attempt = 1; attempt <= AutoExportWorker.MaximumAttempts; attempt++)
            {
                Assert.True(await factory.RunAutoExportAsync());
                factory.Time.Advance(TimeSpan.FromMinutes(Math.Pow(2, attempt)));
            }
            Assert.False(await factory.RunAutoExportAsync());
        }
        await RunToTheLastAttemptAsync();

        const string sent = "Conditions: 21.4 °C. Weather data: MET Norway (CC BY 4.0)";
        await using (var db = factory.Db())
        {
            var job = await db.Jobs.SingleAsync();
            Assert.Equal(ExportJobStatus.Queued, job.Status);
            Assert.DoesNotContain("Conditions:", job.Description);
            // As sent with conditions; then a recompute changes a sample.
            (job.Status, job.RemoteActivityId, job.Description) = (ExportJobStatus.Done, "3030", sent);
            await db.SaveChangesAsync();
        }
        factory.Sessions.Sessions[SessionId] = data with
        {
            Samples = new(data.Samples.Samples.Select(sample => sample with { DistanceMetres = 251 }).ToList(), false)
        };
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        factory.Time.Advance(TimeSpan.FromMinutes(10));
        await RunToTheLastAttemptAsync();

        await using var after = factory.Db();
        var kept = await after.Jobs.SingleAsync();
        Assert.NotNull(kept.OutOfDateAt);
        Assert.Equal(sent, kept.Description);
        Assert.Null(kept.UpdateDueAt);
    }

    [PostgresFact]
    public async Task A_refused_grant_tells_an_auto_export_rider_to_reconnect_once()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18);
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());
        factory.Strava.Reply(HttpStatusCode.Unauthorized, """{"message":"Authorization Error"}""");
        Assert.True(await factory.RunWorkerAsync());

        factory.Notices.Failure = new HttpRequestException("notifications down");
        Assert.True(await factory.RunAutoExportAsync());
        Assert.Empty(factory.Notices.Sent);
        Assert.False(await factory.RunAutoExportAsync());

        factory.Notices.Failure = null;
        factory.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.False(await factory.RunAutoExportAsync());
        var notice = Assert.Single(factory.Notices.Sent);
        Assert.Equal((RiderId, ExportProviders.Strava), (notice.UserId, notice.Provider));

        await using var db = factory.Db();
        var connection = await db.Connections.SingleAsync();
        Assert.Equal(ExportConnectionStatus.ReconnectNeeded, connection.Status);
        Assert.Null(connection.ReconnectNoticeId);
    }

    [PostgresFact]
    public async Task Riders_without_auto_export_get_no_reconnect_notice()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports",
            new QueueSessionExportRequest(ExportProviders.Strava, "fit", [0x0E, 0x10], "Track session", null, "abc"));
        factory.Strava.Reply(HttpStatusCode.Unauthorized, """{"message":"Authorization Error"}""");
        Assert.True(await factory.RunWorkerAsync());

        while (await factory.RunAutoExportAsync()) { } // the manual send's own watch
        Assert.Empty(factory.Notices.Sent);
    }

    [PostgresFact]
    public async Task A_late_event_for_the_previous_owner_does_not_take_the_watch_back()
    {
        var newOwner = Guid.Parse("2b3c4d5e-6f70-4812-9a3b-4c5d6e7f8091");
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18);
        var older = Changed(data) with { OccurredAtUtc = factory.Time.Now };
        var newer = Changed(data, RidingSessionChange.OwnerChanged) with { RiderId = newOwner, OccurredAtUtc = factory.Time.Now.AddMinutes(1) };

        await factory.HandleAsync(newer with { RiderId = RiderId }); // relevant: the old owner's watch exists after this
        await using (var db = factory.Db())
            await db.Database.ExecuteSqlRawAsync("UPDATE export.session_watch SET user_id = {0}", newOwner);
        await factory.HandleAsync(older);

        await using var check = factory.Db();
        var watch = await check.SessionWatches.SingleAsync();
        Assert.Equal(newOwner, watch.UserId);
        Assert.Equal(newer.OccurredAtUtc.UtcDateTime, watch.OwnerAt);
    }

    [PostgresFact]
    public async Task A_session_that_comes_back_to_what_was_sent_gets_its_title_back()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        (await SetAutoExportAsync(client, true)).Dispose();
        var data = Session(TimeSpan.FromMinutes(5), 18, 18, 17);
        await factory.HandleAsync(Changed(data));
        factory.Time.Now = data.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());
        string original;
        await using (var db = factory.Db()) original = (await db.Jobs.SingleAsync()).Description!;

        // Recomputed to something else, then back.
        var changed = data with { Samples = new RiderSessionSamplesDTO(
            [.. data.Samples.Samples.Take(2), data.Samples.Samples[2] with { DistanceMetres = 260 }], false) };
        foreach (var (version, reply) in new[] { (changed, """{"id":3030}"""), (data, """{"id":3030}""") })
        {
            factory.Sessions.Sessions[SessionId] = version;
            factory.Time.Advance(TimeSpan.FromHours(1));
            await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
            Assert.True(await factory.RunAutoExportAsync());
            factory.Strava.Reply(HttpStatusCode.OK, reply);
            Assert.True(await factory.RunWorkerAsync());
        }

        await using var check = factory.Db();
        var job = await check.Jobs.SingleAsync();
        Assert.Null(job.OutOfDateAt);
        Assert.Equal(original, job.Description);
        Assert.Equal(2, factory.Strava.Requests.Count(r => r.Method == HttpMethod.Put));
    }

    private async Task<ExportSessionData> SendByHandAsync(HttpClient client, ExportSessionData data)
    {
        using var queued = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports",
            new QueueSessionExportRequest(ExportProviders.Strava, "fit", [0x0E, 0x10], "Track session", "By hand",
                ExportContentHash.Of(data.Detail.Session, data.Samples)));
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());
        return data;
    }

    [PostgresFact]
    public async Task A_session_sent_by_hand_while_open_is_checked_once_it_closes()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        var partial = await SendByHandAsync(client, Session(TimeSpan.FromMinutes(-10), 18, 18));

        // The rider kept riding after sending: no event, but the send left a watch.
        var final = Session(TimeSpan.FromMinutes(-10), 18, 18, 18, 18);
        Assert.True(await factory.RunAutoExportAsync());
        Assert.False(Assert.Single(await ExportsAsync(client)).OutOfDate);
        factory.Time.Now = final.Detail.Session.ClosesAt!.Value + TimeSpan.FromMinutes(10);
        Assert.True(await factory.RunAutoExportAsync());

        var job = Assert.Single(await ExportsAsync(client));
        Assert.True(job.OutOfDate);
        Assert.False(job.Automatic);
        Assert.NotEqual(ExportContentHash.Of(partial.Detail.Session, partial.Samples), ExportContentHash.Of(final.Detail.Session, final.Samples));
    }

    [PostgresFact]
    public async Task Exports_of_a_session_merged_away_or_left_without_samples_are_out_of_date()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        var data = await SendByHandAsync(client, Session(TimeSpan.FromHours(-3), 18, 18));
        while (await factory.RunAutoExportAsync()) { }

        // A recompute left the session without samples it can use.
        factory.Sessions.Sessions[SessionId] = data with { Samples = new RiderSessionSamplesDTO([], false) };
        await factory.HandleAsync(Changed(data, RidingSessionChange.Updated));
        factory.Time.Advance(TimeSpan.FromHours(2));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.True(Assert.Single(await ExportsAsync(client)).OutOfDate);

        // Merged into another session: gone, flagged by the look the event makes due at once.
        await using (var db = factory.Db())
            await db.Jobs.ExecuteUpdateAsync(set => set.SetProperty(j => j.OutOfDateAt, (DateTime?)null));
        factory.Sessions.Sessions.Clear();
        await factory.HandleAsync(Changed(data, RidingSessionChange.Removed));
        Assert.False(Assert.Single(await ExportsAsync(client)).OutOfDate);
        Assert.True(await factory.RunAutoExportAsync());
        Assert.True(Assert.Single(await ExportsAsync(client)).OutOfDate);
        Assert.False(await factory.RunAutoExportAsync());
    }

    [PostgresFact]
    public async Task A_late_removal_of_a_session_that_came_back_changes_nothing()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        var data = await SendByHandAsync(client, Session(TimeSpan.FromHours(-3), 18, 18));
        while (await factory.RunAutoExportAsync()) { }

        // The session was merged away and split back out under the same id before the Removed event arrived.
        await factory.HandleAsync(Changed(data, RidingSessionChange.Removed));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.False(Assert.Single(await ExportsAsync(client)).OutOfDate);
    }

    [PostgresFact]
    public async Task A_session_merged_away_while_open_is_checked_at_once()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        // Sent by hand while open: its watch waits for the close time.
        var data = await SendByHandAsync(client, Session(TimeSpan.FromMinutes(-10), 18, 18));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.False(await factory.RunAutoExportAsync());

        factory.Sessions.Sessions.Clear();
        await factory.HandleAsync(Changed(data, RidingSessionChange.Removed));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.True(Assert.Single(await ExportsAsync(client)).OutOfDate);
    }

    [PostgresFact]
    public async Task A_session_removed_while_its_export_is_being_sent_is_flagged_once_it_is_done()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        var data = Session(TimeSpan.FromHours(-3), 18, 18);
        using (var queued = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports",
                   new QueueSessionExportRequest(ExportProviders.Strava, "fit", [0x0E, 0x10], "Track session", "By hand",
                       ExportContentHash.Of(data.Detail.Session, data.Samples))))
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);

        factory.Sessions.Sessions.Clear();
        await factory.HandleAsync(Changed(data, RidingSessionChange.Removed));
        Assert.True(await factory.RunAutoExportAsync());
        Assert.Equal(ExportJobStatus.Queued, Assert.Single(await ExportsAsync(client)).Status);

        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());
        factory.Time.Advance(AutoExportWorker.BusyDelay);
        Assert.True(await factory.RunAutoExportAsync());
        var job = Assert.Single(await ExportsAsync(client));
        Assert.Equal(ExportJobStatus.Done, job.Status);
        Assert.True(job.OutOfDate);
    }
}
