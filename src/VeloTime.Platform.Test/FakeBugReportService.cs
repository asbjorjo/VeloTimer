using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Bug reports kept in memory, one sample to start with. <see cref="Failure"/> makes every call fail.</summary>
public sealed class FakeBugReportService : IBugReportService
{
    public static readonly BugReportDTO Sample = new(Guid.Parse("b0600000-0000-4000-8000-000000000001"), DateTimeOffset.UtcNow.AddHours(-3), "Kari Rider",
        "Team pursuit", "https://veloti.me/me/teams/7ea00000-0000-4000-8000-000000000001/efforts?start=2026-12-30T18:02:00Z", "2.19.0", "nb-NO",
        "Mozilla/5.0 (Linux; Android 16) Chrome/143.0 Mobile Safari/537.36, 412 x 839 @2.6x",
        "The second lap says that I was in front, but it was my teammate.", "1. Opened the team\n2. Chose the 4000 m from yesterday", null);

    public List<BugReportDTO> Reports { get; } = [Sample];
    public NotificationUiException? Failure { get; set; }

    public Task SendAsync(CreateBugReportRequest request, CancellationToken ct = default) => Run(() => Reports.Add(new(Guid.NewGuid(), DateTimeOffset.UtcNow,
        "Harness Rider", request.Feature, request.Page, request.Version, request.Language, request.Browser, request.WhatHappened, request.Steps, null)));

    public Task<IReadOnlyList<BugReportDTO>> ListAsync(bool handled, CancellationToken ct = default) => Failure is { } failure
        ? Task.FromException<IReadOnlyList<BugReportDTO>>(failure)
        : Task.FromResult<IReadOnlyList<BugReportDTO>>([.. Reports.Where(report => report.HandledAtUtc is not null == handled).OrderByDescending(report => report.CreatedAtUtc)]);

    public Task SetHandledAsync(Guid id, bool handled, CancellationToken ct = default) => Run(() =>
    {
        var index = Reports.FindIndex(report => report.Id == id);
        Reports[index] = Reports[index] with { HandledAtUtc = handled ? DateTimeOffset.UtcNow : null };
    });

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => Run(() => Reports.RemoveAll(report => report.Id == id));

    private Task Run(Action action)
    {
        if (Failure is { } failure) return Task.FromException(failure);
        action();
        return Task.CompletedTask;
    }
}
