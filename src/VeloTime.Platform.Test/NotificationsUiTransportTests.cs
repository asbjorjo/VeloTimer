using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class NotificationsUiTransportTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-06T10:00:00Z");
    private static NotificationDTO Notice() => new(Guid.NewGuid(), 1,
        new(new("English", "<b>plain</b>"), new("Norsk", "Ren tekst")), NotificationSeverity.Info, Now, null, null);

    [Fact]
    public async Task ActiveIsOneGetThatSendsTheETagAndUnderstandsNotModified()
    {
        var notice = Notice();
        var http = new Recorder();
        http.Replies.Enqueue(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new ActiveNotificationsDTO(Now, null, [notice]), options: Json) };
            response.Headers.ETag = new("\"abc\"");
            return response;
        });
        http.Replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NotModified));
        var service = new NotificationsHttpService(http.Client);

        var first = await service.ActiveAsync(null, default);
        var second = await service.ActiveAsync(first.ETag, default);

        Assert.Equal(notice.Id, Assert.Single(first.List!.Items).Id);
        Assert.Equal("\"abc\"", first.ETag);
        Assert.True(first.IncludesBrowserHides);
        Assert.True(second.NotModified);
        Assert.Equal(("GET", "/api/notifications/active", null, (string?)null), http.Requests[0]);
        Assert.Equal(("GET", "/api/notifications/active", "\"abc\"", (string?)null), http.Requests[1]);
    }

    [Fact]
    public async Task HideSendsTheOptionAndShowAgainHasNoBody()
    {
        var id = Guid.NewGuid();
        var http = new Recorder();
        http.Replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NoContent));
        http.Replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NoContent));
        var service = new NotificationsHttpService(http.Client);

        await service.HideAsync(id, NotificationHideOption.Day, default);
        await service.UnhideAsync(id, default);

        Assert.Equal(("PUT", $"/api/notifications/{id}/hide", null, "{\"for\":\"day\"}"), http.Requests[0]);
        Assert.Equal(("DELETE", $"/api/notifications/{id}/hide", null, (string?)null), http.Requests[1]);
    }

    [Theory]
    [InlineData(409, NotificationErrorCodes.VersionConflict)]
    [InlineData(503, NotificationErrorCodes.DependencyUnavailable)]
    public async Task ProblemCodesBecomeUiExceptions(int status, string code)
    {
        var http = new Recorder();
        http.Replies.Enqueue(() => new HttpResponseMessage((HttpStatusCode)status) { Content = JsonContent.Create(new { code }) });
        var service = new NotificationsHttpService(http.Client);

        var exception = await Assert.ThrowsAsync<NotificationUiException>(() => service.AdministrationAsync(default));

        Assert.Equal(code, exception.Code);
        Assert.Equal(status, exception.Status);
    }

    [Fact]
    public async Task ValidationProblemsKeepTheirFieldErrors()
    {
        var http = new Recorder();
        http.Replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { code = NotificationErrorCodes.Invalid, errors = new Dictionary<string, string[]> { ["content.english.title"] = ["required"] } })
        });
        var service = new NotificationsHttpService(http.Client);
        var n = Notice();

        var exception = await Assert.ThrowsAsync<NotificationUiException>(() =>
            service.CreateAsync(new(n.Content, n.Severity, new(NotificationAudienceKind.Everyone), Now, null), default));

        Assert.Equal(["required"], exception.Errors["content.english.title"]);
    }

    [Fact]
    public async Task AdministrationIsOneUnpagedRequest()
    {
        var n = Notice();
        var admin = new NotificationAdministrationDTO(n.Id, n.Version, n.Content, n.Severity,
            new(NotificationAudienceKind.Everyone), n.StartsAtUtc, n.EndsAtUtc, Now, Now);
        var http = new Recorder();
        http.Replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { admin }, options: Json) });
        var service = new NotificationsHttpService(http.Client);

        Assert.Single(await service.AdministrationAsync(default));
        Assert.Equal("/api/admin/notifications", Assert.Single(http.Requests).Path);
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public Queue<Func<HttpResponseMessage>> Replies { get; } = [];
        public List<(string Method, string Path, string? IfNoneMatch, string? Body)> Requests { get; } = [];
        public HttpClient Client => new(this) { BaseAddress = new("https://ui.invalid/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method.Method, request.RequestUri!.AbsolutePath,
                request.Headers.IfNoneMatch.Count > 0 ? request.Headers.IfNoneMatch.ToString() : null,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return Replies.Dequeue()();
        }
    }
}
