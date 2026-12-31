using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Bug reports: anyone signed in sends them, platform admins read them. Failures are <see cref="NotificationUiException"/>s.</summary>
public interface IBugReportService
{
    Task SendAsync(CreateBugReportRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<BugReportDTO>> ListAsync(bool handled, CancellationToken ct = default);
    Task SetHandledAsync(Guid id, bool handled, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}
