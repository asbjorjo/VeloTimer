using System.Text.Json;
using Microsoft.JSInterop;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

public sealed class NotificationsUiTransportTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-06T10:00:00Z");
    private static NotificationDTO Notice() => new(Guid.NewGuid(), 1,
        new(new("English", "<b>plain</b>"), new("Norsk", "Ren tekst")), NotificationSeverity.Info, Now, null, null);

    [Fact]
    public async Task ActiveIsOneRequestWithCapabilities()
    {
        var notice = Notice();
        var js = new Browser();
        js.Replies.Enqueue((200, new ActiveNotificationsDTO(Now, null, [notice]), true, null));
        await using var service = new NotificationsBrowserService(js);
        var result = await service.ActiveAsync(default);
        Assert.Equal(notice.Id, Assert.Single(result.Snapshot.Items).Id);
        Assert.True(result.Authenticated);
        Assert.Equal(("/api/notifications/active", "GET"), (Assert.Single(js.Requests).Path, js.Requests[0].Method));
    }

    [Fact]
    public async Task MissingSessionHeaderDoesNotInventASession()
    {
        var js = new Browser { OmitSessionHeader = true };
        js.Replies.Enqueue((200, new ActiveNotificationsDTO(Now, null, [Notice()]), true, true));
        await using var service = new NotificationsBrowserService(js);
        var snapshot = await service.ActiveAsync(default);
        Assert.True(snapshot.Authenticated);
        Assert.False(snapshot.HasSession);
    }

    [Fact]
    public async Task HideSendsTheOptionAndShowAgainHasNoBody()
    {
        var id = Guid.NewGuid();
        var js = new Browser();
        js.Replies.Enqueue((204, "", true, null));
        js.Replies.Enqueue((204, "", true, null));
        await using var service = new NotificationsBrowserService(js);
        await service.HideAsync(id, NotificationHideOption.Day, default);
        Assert.Equal(($"/api/notifications/{id}/hide", "PUT", "{\"for\":\"day\"}"), js.Requests[0]);
        await service.UnhideAsync(id, default);
        Assert.Equal(($"/api/notifications/{id}/hide", "DELETE", (string?)null), js.Requests[1]);
    }

    [Theory]
    [InlineData(409, NotificationErrorCodes.VersionConflict)]
    [InlineData(503, NotificationErrorCodes.DependencyUnavailable)]
    public async Task ProblemCodesBecomeUiExceptions(int status, string code)
    {
        var js = new Browser();
        js.Replies.Enqueue((status, new { code }, true, null));
        js.Replies.Enqueue((status, new { code }, true, null));
        await using var service = new NotificationsBrowserService(js);
        Assert.Equal(code, (await Assert.ThrowsAsync<NotificationUiException>(() => service.ActiveAsync(default))).Code);
        Assert.Equal(code, (await Assert.ThrowsAsync<NotificationUiException>(() => service.HideAsync(Guid.NewGuid(), NotificationHideOption.Good, default))).Code);
    }

    [Fact]
    public async Task AdministrationIsOneUnpagedRequest()
    {
        var n = Notice();
        var admin = new NotificationAdministrationDTO(n.Id, n.Version, n.Content, n.Severity,
            new(NotificationAudienceKind.Everyone), n.StartsAtUtc, n.EndsAtUtc, Now, Now);
        var js = new Browser();
        js.Replies.Enqueue((200, new[] { admin }, true, null));
        await using var service = new NotificationsBrowserService(js);
        Assert.Single(await service.AdministrationAsync(default));
        Assert.Equal("/api/admin/notifications", Assert.Single(js.Requests).Path);
    }

    internal sealed class Browser : IJSRuntime, IJSObjectReference
    {
        public Queue<(int Status, object Body, bool Authenticated, bool? HasSession)> Replies { get; } = [];
        public List<(string Path, string Method, string? Body)> Requests { get; } = [];
        public int DelayRequestNumber { get; set; }
        public bool OmitSessionHeader { get; set; }
        private Action? _complete;
        public void CompleteDelayed() => _complete!();
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken ct, object?[]? args)
        {
            ct.ThrowIfCancellationRequested();
            if (identifier == "import")
            {
                // Used by both the browser service and interactive host fixture.
                // The publish/HTTP regression validates this specifier's route.
                Assert.Equal(NotificationsBrowserService.ModulePath, Assert.Single(args!));
                return ValueTask.FromResult((TValue)(object)this);
            }
            if (identifier == "abort") return ValueTask.FromResult(default(TValue)!);
            if (identifier == "anonymousDismissed") return ValueTask.FromResult((TValue)(object)Array.Empty<string>());
            Assert.Equal("request", identifier);
            Requests.Add(((string)args![1]!, (string)args[2]!, (string?)args[3]));
            var reply = Replies.Dequeue();
            var response = new Dictionary<string, object>
            {
                ["status"] = reply.Status,
                ["body"] = JsonSerializer.Serialize(reply.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            };
            // An error may come from an intermediary without either capability header.
            if (reply.Status is >= 200 and < 300)
            {
                response["authenticated"] = reply.Authenticated;
                if (!OmitSessionHeader) response["hasSession"] = reply.HasSession ?? reply.Authenticated;
            }
            var json = JsonSerializer.Serialize(response);
            var value = JsonSerializer.Deserialize<TValue>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            if (Requests.Count != DelayRequestNumber) return ValueTask.FromResult(value);
            var pending = new TaskCompletionSource<TValue>();
            _complete = () => pending.SetResult(value);
            return new ValueTask<TValue>(pending.Task);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
