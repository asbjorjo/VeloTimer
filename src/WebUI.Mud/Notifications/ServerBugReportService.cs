using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Notifications;

/// <summary>Bug reports from an interactive circuit, straight to the Notifications API.</summary>
public sealed class ServerBugReportService(INotificationsClient client) : IBugReportService
{
    public Task SendAsync(CreateBugReportRequest request, CancellationToken ct = default) => Call(() => client.CreateBugReportAsync(request, ct));

    public async Task<IReadOnlyList<BugReportDTO>> ListAsync(bool handled, CancellationToken ct = default) =>
        (await ServerNotificationsService.Call(() => client.ListBugReportsAsync(handled, ct))).ToList();

    public Task SetHandledAsync(Guid id, bool handled, CancellationToken ct = default) =>
        Call(() => client.SetBugReportHandledAsync(id, new(handled), ct));

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => Call(() => client.DeleteBugReportAsync(id, ct));

    private static Task Call(Func<Task> call) => ServerNotificationsService.Call(async () =>
    {
        await call();
        return true;
    });
}
