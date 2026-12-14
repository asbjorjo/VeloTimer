using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Service;
using VeloTime.Module.Export.Strava;
using VeloTime.TestSupport;

namespace VeloTime.Module.Export.Api.Test;

public sealed class ExportApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly Guid RiderId = Guid.Parse("0b6f5d1e-6a52-4d2c-9a39-2a9b5d1e0c11");
    private static readonly Guid OtherRider = Guid.Parse("7c1d2e3f-4a5b-4c6d-8e9f-0a1b2c3d4e5f");
    private static readonly Guid SessionId = Guid.Parse("5e0c1b2a-3d4e-4f50-8a61-7b8c9d0e1f20");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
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

    private static string State(string authorizeUrl) =>
        Uri.UnescapeDataString(new Uri(authorizeUrl).Query.TrimStart('?').Split('&').Single(p => p.StartsWith("state=")).Split('=', 2)[1]);

    private async Task<string> AuthorizeAsync(HttpClient client, string? returnPath = "/sessions/abc")
    {
        using var response = await client.PostAsJsonAsync("/api/export/me/connections/strava/authorize", new StartExportConnectionRequest(returnPath));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ExportAuthorizeDTO>(Json))!.AuthorizeUrl;
    }

    private async Task ConnectAsync(HttpClient client, DateTimeOffset? expires = null)
    {
        var state = State(await AuthorizeAsync(client));
        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-1", "refresh-1", expires ?? factory.Time.Now.AddHours(6), 98765));
        using var response = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
            new CompleteExportConnectionRequest("the-code", state, "read,activity:write", null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static QueueSessionExportRequest Export() => new(ExportProviders.Strava, "fit", [0x0E, 0x10, 0x01, 0x02], "Track session at Sola", "Best 200 m 11.2 s", "abc123");

    [PostgresFact]
    public async Task Connecting_stores_protected_tokens_and_returns_the_local_path()
    {
        using var client = factory.Rider(RiderId);
        var url = await AuthorizeAsync(client);
        Assert.StartsWith("https://www.strava.com/oauth/authorize?client_id=12345&redirect_uri=https%3A%2F%2Fvelotime.example%2Fexport%2Fstrava%2Fcallback", url);
        Assert.Contains("scope=read%2Cactivity%3Awrite", url);

        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-1", "refresh-1", factory.Time.Now.AddHours(6), 98765));
        using var response = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
            new CompleteExportConnectionRequest("the-code", State(url), "read,activity:write", null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var completed = (await response.Content.ReadFromJsonAsync<ExportConnectionCompletedDTO>(Json))!;
        Assert.Equal("/sessions/abc", completed.ReturnPath);
        Assert.Equal(ExportConnectionStatus.Connected, completed.Connection.Status);
        Assert.Equal("98765", completed.Connection.RemoteAccountId);

        var exchange = Assert.Single(factory.Strava.Requests);
        Assert.Equal("/oauth/token", exchange.Path);
        Assert.Contains("grant_type=authorization_code", exchange.Body);
        Assert.Contains("client_secret=client-secret", exchange.Body);

        await using var db = factory.Db();
        var stored = await db.Connections.SingleAsync();
        Assert.DoesNotContain("access-1", stored.AccessTokenProtected);
        Assert.DoesNotContain("refresh-1", stored.RefreshTokenProtected);

        var list = await client.GetFromJsonAsync<List<ExportConnectionDTO>>("/api/export/me/connections", Json);
        Assert.Equal(ExportConnectionStatus.Connected, Assert.Single(list!).Status);
        using var other = factory.Rider(OtherRider);
        Assert.Equal(ExportConnectionStatus.NotConnected,
            Assert.Single((await other.GetFromJsonAsync<List<ExportConnectionDTO>>("/api/export/me/connections", Json))!).Status);
    }

    [PostgresFact]
    public async Task The_key_ring_is_stored_encrypted()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);

        await using var db = factory.Db();
        var keys = await db.Set<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey>().ToListAsync();
        Assert.NotEmpty(keys);
        Assert.All(keys, key =>
        {
            Assert.Contains("encryptedKey", key.Xml);
            Assert.DoesNotContain("<masterKey", key.Xml);
        });
        // Tokens stored under the encrypted ring still work: the worker can read them back.
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":9,"id_str":"9","activity_id":1,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());
        Assert.Equal("access-1", factory.Strava.Requests[^1].Bearer);
    }

    [PostgresFact]
    public async Task A_failed_connect_returns_to_the_page_it_started_from_only_for_the_states_owner()
    {
        using var client = factory.Rider(RiderId);
        var state = State(await AuthorizeAsync(client, "/me/sessions/abc"));

        using (var stolen = await factory.Rider(OtherRider).PostAsJsonAsync("/api/export/me/connections/strava/complete",
                   new CompleteExportConnectionRequest(null, state, null, "access_denied")))
            Assert.DoesNotContain("returnPath", await stolen.Content.ReadAsStringAsync());
        using var declined = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
            new CompleteExportConnectionRequest(null, state, null, "access_denied"));
        var problem = await declined.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Json);
        Assert.Equal("declined", problem!["code"].GetString());
        Assert.Equal("/me/sessions/abc", problem["returnPath"].GetString());
    }

    [PostgresFact]
    public async Task Connecting_refuses_another_riders_state_a_missing_upload_scope_and_off_site_return_paths()
    {
        using var client = factory.Rider(RiderId);
        var state = State(await AuthorizeAsync(client, "https://evil.example/"));

        using var other = factory.Rider(OtherRider);
        using (var stolen = await other.PostAsJsonAsync("/api/export/me/connections/strava/complete",
                   new CompleteExportConnectionRequest("code", state, "read,activity:write", null)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);
            Assert.Contains("invalid_state", await stolen.Content.ReadAsStringAsync());
        }
        using (var readOnly = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
                   new CompleteExportConnectionRequest("code", state, "read", null)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, readOnly.StatusCode);
            Assert.Contains("scope_missing", await readOnly.Content.ReadAsStringAsync());
        }
        using (var declined = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
                   new CompleteExportConnectionRequest(null, state, null, "access_denied")))
            Assert.Contains("declined", await declined.Content.ReadAsStringAsync());
        Assert.Empty(factory.Strava.Requests);

        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("a", "r", factory.Time.Now.AddHours(6), 1));
        using var ok = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
            new CompleteExportConnectionRequest("code", state, "read,activity:write", null));
        Assert.Equal("/account", (await ok.Content.ReadFromJsonAsync<ExportConnectionCompletedDTO>(Json))!.ReturnPath);
    }

    [PostgresFact]
    public async Task An_export_with_positions_is_uploaded_without_the_trainer_flag()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);

        using (var queued = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export() with { HasPositions = true }))
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);

        factory.Strava.Reply(HttpStatusCode.Created, """{"id":556,"id_str":"556","activity_id":null,"error":null,"status":"Your activity is still being processed."}""",
            ("X-RateLimit-Limit", "200,2000"), ("X-RateLimit-Usage", "10,100"));
        Assert.True(await factory.RunWorkerAsync());
        var upload = factory.Strava.Requests[^1];
        Assert.Equal("/api/v3/uploads", upload.Path);
        // The trainer flag would hide the map of a session placed on the layout's outline.
        Assert.DoesNotContain("name=trainer", upload.Body);
    }

    [PostgresFact]
    public async Task An_export_is_uploaded_polled_and_linked_to_the_strava_activity()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);

        using (var queued = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export()))
        {
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            Assert.Equal(ExportJobStatus.Queued, (await queued.Content.ReadFromJsonAsync<ExportJobDTO>(Json))!.Status);
        }
        using (var again = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export()))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Contains("already_exported", await again.Content.ReadAsStringAsync());
        }

        factory.Strava.Reply(HttpStatusCode.Created, """{"id":555,"id_str":"555","activity_id":null,"error":null,"status":"Your activity is still being processed."}""",
            ("X-RateLimit-Limit", "200,2000"), ("X-RateLimit-Usage", "10,100"));
        Assert.True(await factory.RunWorkerAsync());
        var upload = factory.Strava.Requests[^1];
        Assert.Equal("/api/v3/uploads", upload.Path);
        Assert.Equal("access-1", upload.Bearer);
        Assert.Contains("Track session at Sola", upload.Body);
        Assert.Contains("name=trainer", upload.Body);
        Assert.Contains($"velotime-{SessionId:N}-", upload.Body);

        Assert.False(await factory.RunWorkerAsync()); // the poll waits 2 seconds
        factory.Time.Advance(TimeSpan.FromSeconds(3));
        factory.Strava.Reply(HttpStatusCode.OK, """{"id":555,"id_str":"555","activity_id":424242,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());
        Assert.Equal("/api/v3/uploads/555", factory.Strava.Requests[^1].Path);

        var jobs = await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json);
        var job = Assert.Single(jobs!);
        Assert.Equal(ExportJobStatus.Done, job.Status);
        Assert.Equal("https://www.strava.com/activities/424242", job.RemoteUrl);
        await using var db = factory.Db();
        Assert.Null((await db.Jobs.SingleAsync()).File);

        using var other = factory.Rider(OtherRider);
        Assert.Empty((await other.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!);
    }

    [PostgresFact]
    public async Task An_expired_token_is_refreshed_before_the_upload_and_a_duplicate_is_recorded()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client, factory.Time.Now.AddMinutes(2));
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());

        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-2", "refresh-2", factory.Time.Now.AddHours(6)));
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":556,"id_str":"556","activity_id":null,"error":"session.fit duplicate of activity 111","status":"There was an error processing your activity."}""");
        Assert.True(await factory.RunWorkerAsync());

        Assert.Equal("/oauth/token", factory.Strava.Requests[^2].Path);
        Assert.Contains("grant_type=refresh_token", factory.Strava.Requests[^2].Body);
        Assert.Contains("refresh_token=refresh-1", factory.Strava.Requests[^2].Body);
        Assert.Equal("access-2", factory.Strava.Requests[^1].Bearer);
        var job = Assert.Single((await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!);
        Assert.Equal(ExportJobStatus.Duplicate, job.Status);
        Assert.Equal("https://www.strava.com/activities/111", job.RemoteUrl);
    }

    [PostgresFact]
    public async Task A_sent_session_can_be_sent_again_on_purpose_and_the_earlier_export_counts_as_deleted()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        Assert.True(await factory.RunWorkerAsync());

        // No delete event arrived: a plain send is still refused, sending again on purpose is not.
        using (var plain = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export()))
            Assert.Equal(HttpStatusCode.Conflict, plain.StatusCode);
        using (var again = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export() with { Again = true }))
        {
            Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
            Assert.Equal(ExportJobStatus.Queued, (await again.Content.ReadFromJsonAsync<ExportJobDTO>(Json))!.Status);
        }
        // A waiting export is never replaced.
        using (var twice = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export() with { Again = true }))
        {
            Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
            Assert.Contains("already_exported", await twice.Content.ReadAsStringAsync());
        }

        // The activity was still there: Strava reports the duplicate and the session links to it again.
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":8,"id_str":"8","activity_id":null,"error":"session.fit duplicate of activity 3030","status":"There was an error processing your activity."}""");
        Assert.True(await factory.RunWorkerAsync());
        var jobs = (await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!;
        Assert.Equal([ExportJobStatus.Duplicate, ExportJobStatus.Deleted], jobs.Select(j => j.Status));
        Assert.Equal("https://www.strava.com/activities/3030", jobs[0].RemoteUrl);
        Assert.Null(jobs[1].RemoteUrl);
    }

    [PostgresFact]
    public async Task A_refused_grant_marks_the_connection_for_reconnecting_and_blocks_new_exports()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.Unauthorized, """{"message":"Authorization Error"}""");

        Assert.True(await factory.RunWorkerAsync());

        var job = Assert.Single((await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!);
        Assert.Equal(ExportJobStatus.Failed, job.Status);
        Assert.Equal(ExportConnectionStatus.ReconnectNeeded,
            Assert.Single((await client.GetFromJsonAsync<List<ExportConnectionDTO>>("/api/export/me/connections", Json))!).Status);
        using var blocked = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        Assert.Contains("not_connected", await blocked.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task A_rate_limit_pauses_the_queue_until_the_next_window()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.TooManyRequests, "{}");

        Assert.True(await factory.RunWorkerAsync());

        var limit = factory.Services.GetService(typeof(StravaRateLimit)) as StravaRateLimit;
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 17, 15, 0, TimeSpan.Zero), limit!.PausedUntil);
        await using var db = factory.Db();
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(ExportJobStatus.Queued, job.Status);
        Assert.Equal(new DateTime(2026, 11, 30, 17, 15, 0, DateTimeKind.Utc), job.NextAttemptAt);
    }

    [PostgresFact]
    public async Task A_rate_limit_pause_is_shared_with_every_replica()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.TooManyRequests, "{}");
        Assert.True(await factory.RunWorkerAsync());
        await factory.ShareRateLimitAsync();

        // Another replica starts with its own, empty view and takes the pause from the database.
        var other = new StravaRateLimit(factory.Time);
        Assert.False(other.Paused);
        await factory.ShareRateLimitAsync(other);
        Assert.True(other.Paused);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 17, 15, 0, TimeSpan.Zero), other.PausedUntil);

        // An earlier local pause never shortens the shared one.
        await using var db = factory.Db();
        Assert.Equal(new DateTime(2026, 11, 30, 17, 15, 0, DateTimeKind.Utc), (await db.RateLimits.SingleAsync()).PausedUntil);
    }

    [PostgresFact]
    public async Task A_rate_limit_on_the_daily_quota_pauses_until_midnight()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.TooManyRequests, "{}", ("X-RateLimit-Limit", "200,2000"), ("X-RateLimit-Usage", "40,2000"));

        Assert.True(await factory.RunWorkerAsync());

        var limit = (StravaRateLimit)factory.Services.GetService(typeof(StravaRateLimit))!;
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), limit.PausedUntil);
    }

    [PostgresFact]
    public async Task A_token_refresh_that_reaches_the_limit_defers_the_upload()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client, factory.Time.Now.AddMinutes(2));
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-2", "refresh-2", factory.Time.Now.AddHours(6)),
            ("X-RateLimit-Limit", "200,2000"), ("X-RateLimit-Usage", "170,300"));

        Assert.True(await factory.RunWorkerAsync());

        Assert.Equal("/oauth/token", factory.Strava.Requests[^1].Path);
        await using var db = factory.Db();
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(ExportJobStatus.Queued, job.Status);
        Assert.Equal(new DateTime(2026, 11, 30, 17, 15, 0, DateTimeKind.Utc), job.NextAttemptAt);
    }

    [PostgresFact]
    public async Task Polling_does_not_use_up_the_retries()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        const string pending = """{"id":555,"id_str":"555","activity_id":null,"error":null,"status":"Your activity is still being processed."}""";
        factory.Strava.Reply(HttpStatusCode.Created, pending);
        Assert.True(await factory.RunWorkerAsync());
        for (var poll = 0; poll < ExportUploadWorker.MaximumAttempts; poll++)
        {
            factory.Time.Advance(TimeSpan.FromSeconds(3));
            factory.Strava.Reply(HttpStatusCode.OK, pending);
            Assert.True(await factory.RunWorkerAsync());
        }

        factory.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.True(await factory.RunWorkerAsync()); // no scripted reply: Strava answers 500

        await using var db = factory.Db();
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(ExportJobStatus.Processing, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Equal(ExportUploadWorker.MaximumAttempts, job.Polls);
    }

    [PostgresFact]
    public async Task Reconnecting_another_strava_account_ends_uploads_still_processing()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":555,"id_str":"555","activity_id":null,"error":null,"status":"Your activity is still being processed."}""");
        Assert.True(await factory.RunWorkerAsync());

        var state = State(await AuthorizeAsync(client));
        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-9", "refresh-9", factory.Time.Now.AddHours(6), 11111));
        using (var response = await client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
            new CompleteExportConnectionRequest("the-code", state, "read,activity:write", null)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var job = Assert.Single((await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!);
        Assert.Equal(ExportJobStatus.Failed, job.Status);
        Assert.Contains("account changed", job.Error);
    }

    [PostgresFact]
    public async Task The_worker_waits_while_the_connection_is_being_changed()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        var requests = factory.Strava.Requests.Count;

        await using (var reconnect = factory.Db())
        await using (var transaction = await reconnect.Database.BeginTransactionAsync())
        {
            await reconnect.Connections.FromSql($"SELECT * FROM export.connection WHERE user_id = {RiderId} FOR UPDATE").ToListAsync();
            Assert.True(await factory.RunWorkerAsync());
        }

        Assert.Equal(requests, factory.Strava.Requests.Count);
        await using var db = factory.Db();
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(ExportJobStatus.Queued, job.Status);
        Assert.Equal(factory.Time.Now.UtcDateTime + ExportUploadWorker.PollInterval, job.NextAttemptAt);
    }

    [PostgresFact]
    public async Task A_malformed_strava_answer_counts_as_a_failed_attempt()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.Created, "not json");
        Assert.True(await factory.RunWorkerAsync());
        factory.Time.Advance(TimeSpan.FromMinutes(3));
        factory.Strava.Reply(HttpStatusCode.Created, "{}"); // no upload id to follow
        Assert.True(await factory.RunWorkerAsync());

        await using var db = factory.Db();
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(ExportJobStatus.Queued, job.Status);
        Assert.Equal(2, job.Attempts);
        Assert.True(job.NextAttemptAt > factory.Time.Now.UtcDateTime);
    }

    [PostgresFact]
    public async Task Concurrent_first_connects_both_succeed_with_one_connection()
    {
        using var client = factory.Rider(RiderId);
        var states = new[] { State(await AuthorizeAsync(client)), State(await AuthorizeAsync(client)) };
        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-1", "refresh-1", factory.Time.Now.AddHours(6), 98765));
        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-2", "refresh-2", factory.Time.Now.AddHours(6), 98765));

        var responses = await Task.WhenAll(states.Select(state => client.PostAsJsonAsync("/api/export/me/connections/strava/complete",
            new CompleteExportConnectionRequest("the-code", state, "read,activity:write", null))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        await using var db = factory.Db();
        Assert.Equal(ExportConnectionStatus.Connected, Assert.Single(await db.Connections.ToListAsync()).Status);
    }

    [PostgresFact]
    public async Task An_unreadable_stored_grant_ends_the_export_and_asks_for_a_reconnect()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        await using (var corrupt = factory.Db())
            await corrupt.Database.ExecuteSqlRawAsync("UPDATE export.connection SET access_token_protected = 'not-a-protected-value'");

        Assert.True(await factory.RunWorkerAsync());

        await using var db = factory.Db();
        Assert.Equal(ExportJobStatus.Failed, (await db.Jobs.SingleAsync()).Status);
        Assert.Equal(ExportConnectionStatus.ReconnectNeeded, (await db.Connections.SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task The_owning_environment_creates_or_takes_over_the_push_subscription()
    {
        const string callback = "https://velotime.example/webhooks/strava/verify-me";
        Assert.Equal(StravaSubscriptionOutcome.NotManaged, await factory.EnsureSubscriptionAsync(_ => { }));
        // A base URL that isn't an absolute http(s) URL never touches the existing subscription.
        Assert.Equal(StravaSubscriptionOutcome.NotManaged, await factory.EnsureSubscriptionAsync(o =>
        {
            o.ManageWebhookSubscription = true;
            o.WebhookBaseUrl = "prod.example";
        }));
        Assert.Empty(factory.Strava.Requests);

        // None yet: create it with this environment's callback and token.
        factory.Strava.Reply(HttpStatusCode.OK, "[]");
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":11}""");
        Assert.Equal(StravaSubscriptionOutcome.Created, await factory.EnsureSubscriptionAsync(o => o.ManageWebhookSubscription = true));
        var create = factory.Strava.Requests[^1];
        Assert.Equal((HttpMethod.Post, "/api/v3/push_subscriptions"), (create.Method, create.Path));
        Assert.Contains("callback_url=" + Uri.EscapeDataString(callback), create.Body);
        Assert.Contains("verify_token=verify-me", create.Body);

        // Already here: nothing changes.
        factory.Strava.Reply(HttpStatusCode.OK, $$"""[{"id":11,"callback_url":"{{callback}}"}]""");
        Assert.Equal(StravaSubscriptionOutcome.Present, await factory.EnsureSubscriptionAsync(o => o.ManageWebhookSubscription = true));
        Assert.Equal(HttpMethod.Get, factory.Strava.Requests[^1].Method);

        // Another environment's: deleted, then created here (base URL override).
        factory.Strava.Reply(HttpStatusCode.OK, """[{"id":11,"callback_url":"https://velotime.example/webhooks/strava/verify-me"}]""");
        factory.Strava.Reply(HttpStatusCode.NoContent, "");
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":12}""");
        Assert.Equal(StravaSubscriptionOutcome.Replaced, await factory.EnsureSubscriptionAsync(o =>
        {
            o.ManageWebhookSubscription = true;
            o.WebhookBaseUrl = "https://prod.example/";
        }));
        Assert.Equal((HttpMethod.Delete, "/api/v3/push_subscriptions/11"), (factory.Strava.Requests[^2].Method, factory.Strava.Requests[^2].Path));
        Assert.Contains("callback_url=" + Uri.EscapeDataString("https://prod.example/webhooks/strava/verify-me"), factory.Strava.Requests[^1].Body);
    }

    [PostgresFact]
    public async Task Concurrent_requests_queue_one_export()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export())));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Accepted);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Accepted), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await using var db = factory.Db();
        Assert.Equal(1, await db.Jobs.CountAsync());
    }

    [PostgresFact]
    public async Task Disconnecting_revokes_the_grant_deletes_tokens_and_ends_waiting_exports()
    {
        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.OK, "{}");

        using var response = await client.DeleteAsync("/api/export/me/connections/strava");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("/oauth/deauthorize", factory.Strava.Requests[^1].Path);
        await using var db = factory.Db();
        Assert.Empty(await db.Connections.ToListAsync());
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(ExportJobStatus.Failed, job.Status);
        Assert.Null(job.File);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/export/me/connections/strava")).StatusCode);
    }

    [PostgresFact]
    public async Task Strava_webhooks_verify_the_subscription_revoke_grants_and_free_deleted_activities()
    {
        using var anonymous = factory.Anonymous();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await anonymous.GetAsync("/api/export/webhooks/strava/verify-me?hub.mode=subscribe&hub.verify_token=wrong&hub.challenge=x")).StatusCode);
        var echo = await anonymous.GetFromJsonAsync<Dictionary<string, string>>(
            "/api/export/webhooks/strava/verify-me?hub.mode=subscribe&hub.verify_token=verify-me&hub.challenge=15f7d1a91c1f40f8a748fd134752feb3");
        Assert.Equal("15f7d1a91c1f40f8a748fd134752feb3", echo!["hub.challenge"]);

        using var client = factory.Rider(RiderId);
        await ConnectAsync(client);
        await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export());
        factory.Strava.Reply(HttpStatusCode.Created, """{"id":7,"id_str":"7","activity_id":3030,"error":null,"status":"Your activity is ready."}""");
        await factory.RunWorkerAsync();

        // Without the callback key an event is refused and changes nothing.
        using (var forged = await anonymous.PostAsJsonAsync("/api/export/webhooks/strava/guess",
            new { object_type = "activity", aspect_type = "delete", object_id = 3030, owner_id = 98765 }))
            Assert.Equal(HttpStatusCode.NotFound, forged.StatusCode);
        Assert.Equal(ExportJobStatus.Done, Assert.Single((await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await anonymous.GetAsync("/api/export/webhooks/strava/guess?hub.mode=subscribe&hub.verify_token=verify-me&hub.challenge=x")).StatusCode);

        // Another athlete's deletion of the same id changes nothing; the owner's frees the session.
        await anonymous.PostAsJsonAsync("/api/export/webhooks/strava/verify-me", new { object_type = "activity", aspect_type = "delete", object_id = 3030, owner_id = 1 });
        Assert.Equal(ExportJobStatus.Done, Assert.Single((await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!).Status);
        await anonymous.PostAsJsonAsync("/api/export/webhooks/strava/verify-me", new { object_type = "activity", aspect_type = "delete", object_id = 3030, owner_id = 98765 });
        Assert.Equal(ExportJobStatus.Deleted, Assert.Single((await client.GetFromJsonAsync<List<ExportJobDTO>>($"/api/export/me/sessions/{SessionId}/exports", Json))!).Status);
        using (var again = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export()))
            Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);

        // The event is unsigned: a forged revoke, where Strava still refreshes the token, keeps the grant.
        var revoke = new { object_type = "athlete", aspect_type = "update", object_id = 98765, owner_id = 98765, updates = new { authorized = "false" } };
        factory.Strava.Reply(HttpStatusCode.OK, FakeStrava.Token("access-3", "refresh-3", factory.Time.Now.AddHours(6)));
        using (var forged = await anonymous.PostAsJsonAsync("/api/export/webhooks/strava/verify-me", revoke))
            Assert.Equal(HttpStatusCode.OK, forged.StatusCode);
        await using (var kept = factory.Db())
            Assert.Single(await kept.Connections.ToListAsync());

        // Checks are throttled per connection: a second event within ten minutes asks Strava nothing.
        var calls = factory.Strava.Requests.Count;
        using (var repeated = await anonymous.PostAsJsonAsync("/api/export/webhooks/strava/verify-me", revoke))
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(calls, factory.Strava.Requests.Count);

        factory.Time.Advance(ExportConnectionService.RevokeCheckInterval);
        factory.Strava.Reply(HttpStatusCode.BadRequest, """{"message":"Bad Request","errors":[{"resource":"RefreshToken","field":"refresh_token","code":"invalid"}]}""");
        using var revoked = await anonymous.PostAsJsonAsync("/api/export/webhooks/strava/verify-me", revoke);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal("/oauth/token", factory.Strava.Requests[^1].Path);
        await using var db = factory.Db();
        Assert.Empty(await db.Connections.ToListAsync());
    }

    [PostgresFact]
    public async Task Queueing_validates_the_request_and_needs_a_connection()
    {
        using var client = factory.Rider(RiderId);
        using (var unconnected = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export()))
        {
            Assert.Equal(HttpStatusCode.Conflict, unconnected.StatusCode);
            Assert.Contains("not_connected", await unconnected.Content.ReadAsStringAsync());
        }
        using var invalid = await client.PostAsJsonAsync($"/api/export/me/sessions/{SessionId}/exports", Export() with { Format = "gpx" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Anonymous().GetAsync("/api/export/me/connections")).StatusCode);
    }

    [PostgresFact]
    public void Every_route_requires_authorization_unless_listed_as_public()
    {
        string[] publicRoutes =
        [
            "* /alive",
            "* /health",
            // Strava's push subscription calls these without a token; events can only remove data.
            "GET /api/export/webhooks/strava/{key}",
            "POST /api/export/webhooks/strava/{key}",
        ];
        var violations = EndpointAuthorizationInventory.Violations(factory.Services, publicRoutes);
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }
}
