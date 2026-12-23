using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Service.Pacing;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.Platform.Test;

/// <summary>Race pace for page tests and the browser host: made-up efforts through the real prediction and schedule.</summary>
public sealed class FakeRacePaceService(Guid facility) : IRacePaceService
{
    public sealed record Effort(Guid Id, int DaysAgo, double Seconds, double? Density, bool Standing, string? Reason = null);

    public static readonly Guid Fast = Guid.Parse("9ace0000-0000-4000-8000-000000000001");
    public static readonly Guid Drafted = Guid.Parse("9ace0000-0000-4000-8000-000000000004");

    public List<Effort> Efforts { get; } =
    [
        new(Fast, 18, 293.9, 1.181, true), new(Guid.Parse("9ace0000-0000-4000-8000-000000000002"), 39, 295.6, 1.203, true),
        new(Guid.Parse("9ace0000-0000-4000-8000-000000000003"), 25, 296.5, 1.190, true),
        new(Drafted, 11, 281.0, 1.188, true, RaceEffortReasons.Drafting),
        new(Guid.Parse("9ace0000-0000-4000-8000-000000000005"), 5, 288.4, 1.176, false),
    ];
    public HashSet<Guid> Raced { get; } = [Fast];
    public List<(Guid? Rider, RacePaceRequest Request)> Calls { get; } = [];
    public string? NoneReason { get; set; }
    public Exception? Failure { get; set; }

    public Task<RacePaceDTO> GetAsync(Guid? riderId, RacePaceRequest request, CancellationToken cancellationToken = default)
    {
        lock (Calls) Calls.Add((riderId, request));
        if (Failure is { } failure) throw failure;
        const double metres = 4000;
        var standing = request.Start != RaceStarts.Flying;
        var lap = request.LapMetres ?? 250;
        var density = request.Air is { IsCustom: true } custom ? ConditionsReferenceDensity.Of(custom)!.Value : request.Air?.Current == true ? 1.172 : 1.195;
        var reference = new RiderConditionsReferenceDTO(request.Air?.IsCustom == true ? "Custom" : "Facility", null, null, density, null, false);
        double Moved(Effort e) => RacePace.Move(e.Seconds, e.Density!.Value, density, metres, standing);
        var efforts = Efforts.Select(e => (Effort: e, Reason: request.Exclude?.Contains(e.Id) == true ? RaceEffortReasons.Excluded
                : request.Include?.Contains(e.Id) == true ? null : e.Standing != standing ? RaceEffortReasons.OtherStart : e.Reason))
            .OrderBy(e => e.Reason is null ? 0 : 1).ThenBy(e => e.Effort.Seconds).ToList();
        var used = efforts.Where(e => e.Reason is null).Select(e => e.Effort).ToList();
        var rows = efforts.Select(e => new RacePaceEffortDTO(e.Effort.Id, Guid.NewGuid(), facility, DateTimeOffset.UtcNow.AddDays(-e.Effort.DaysAgo),
            TimeSpan.FromSeconds(e.Effort.Seconds), e.Effort.Density, e.Effort.Density is null ? null : TimeSpan.FromSeconds(Moved(e.Effort)),
            e.Effort.Standing ? RaceStarts.Standing : RaceStarts.Flying, Raced.Contains(e.Effort.Id), e.Reason is null, e.Reason)).ToList();
        var answer = new RacePaceDTO(request.StatisticsItemId, metres, standing && (request.Start is not null || NoneReason is not NoRacePaceReasons.AirDensity) ? RaceStarts.Standing : RaceStarts.Flying, lap, request.TrackId,
            NoneReason ?? (used.Count == 0 ? NoRacePaceReasons.NoEfforts : null), NoneReason is NoRacePaceReasons.AirDensity or NoRacePaceReasons.Outdoor ? 0 : Efforts.Count(e => e.Standing != standing), reference, null, null, null,
            null, null, false, [], NoneReason is NoRacePaceReasons.AirDensity or NoRacePaceReasons.Outdoor ? [] : rows);
        if (answer.NoneReason is not null) return Task.FromResult(answer);
        var pace = RacePace.Predict(used.Select(Moved).ToList());
        var before = 0d;
        return Task.FromResult(answer with
        {
            Expected = TimeSpan.FromSeconds(pace.Expected), RangeFrom = TimeSpan.FromSeconds(pace.From), RangeTo = TimeSpan.FromSeconds(pace.To),
            AirEffectSeconds = pace.Expected - used.Average(e => e.Seconds),
            Target = request.Target is { } target ? TimeSpan.FromSeconds(target) : null,
            TargetOutsideRange = request.Target is { } t && (t < pace.From || t > pace.To),
            Splits = RacePace.Schedule(metres, lap, request.Target ?? pace.Expected, standing ? RacePace.Opening([]) : null).Select(mark =>
            {
                var split = new RacePaceSplitDTO(mark.Metres, TimeSpan.FromSeconds(mark.Seconds), TimeSpan.FromSeconds(mark.Seconds - before));
                before = mark.Seconds;
                return split;
            }).ToList(),
        });
    }

    public Task<RaceEffortsDTO> GetRaceEffortsAsync(Guid? riderId, Guid statisticsItemId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RaceEffortsDTO(Efforts.Select(e => (e.Id, e.DaysAgo, e.Seconds))
            .Concat(Enumerable.Range(1, 12).Select(i => (Id: new Guid(i, 0, 0, new byte[8]), DaysAgo: 90 + i * 20, Seconds: 297.1 + i * 3 % 11)))
            .OrderBy(e => e.DaysAgo).Select(e => new RaceEffortDTO(e.Id, Guid.NewGuid(), facility, DateTimeOffset.UtcNow.AddDays(-e.DaysAgo),
                TimeSpan.FromSeconds(e.Seconds), Raced.Contains(e.Id))).ToList()));

    public Task SetRaceEffortAsync(Guid? riderId, Guid statisticsItemId, Guid entryId, bool raced, CancellationToken cancellationToken = default)
    {
        if (raced) Raced.Add(entryId); else Raced.Remove(entryId);
        return Task.CompletedTask;
    }
}
