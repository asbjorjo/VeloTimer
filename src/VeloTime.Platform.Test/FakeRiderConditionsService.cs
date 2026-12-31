using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.Platform.Test;

/// <summary>Rider conditions for page tests: none unless a test adds some.</summary>
public sealed class FakeRiderConditionsService : IRiderConditionsService
{
    public Dictionary<Guid, RiderSessionConditionsDTO> Sessions { get; } = [];
    public Dictionary<Guid, RiderConditionsAnalysisDTO> Analyses { get; } = [];
    public List<(Guid? Rider, Guid Id)> Calls { get; } = [];
    /// <summary>The reference of each analysis call.</summary>
    public List<RiderConditionsReference?> References { get; } = [];
    /// <summary>When set, an analysis call with a reference fails with this 400 detail.</summary>
    public string? ReferenceError { get; set; }
    /// <summary>When set, session reads fail with it.</summary>
    public Exception? ReadFailure { get; set; }

    public Task<RiderSessionConditionsDTO?> GetSessionAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        lock (Calls) Calls.Add((riderId, sessionId));
        if (ReadFailure is { } failure) return Task.FromException<RiderSessionConditionsDTO?>(failure);
        return Task.FromResult(Sessions.GetValueOrDefault(sessionId));
    }

    public Task<RiderConditionsAnalysisDTO> GetAnalysisAsync(Guid? riderId, Guid statisticsItemId, DateTimeOffset? from, DateTimeOffset? to,
        RiderConditionsReference? reference = null, CancellationToken cancellationToken = default)
    {
        lock (Calls)
        {
            Calls.Add((riderId, statisticsItemId));
            References.Add(reference);
        }
        if (reference is not null && ReferenceError is { } error)
            throw new HttpRequestException(error, null, System.Net.HttpStatusCode.BadRequest);
        return Task.FromResult(Analyses.GetValueOrDefault(statisticsItemId) ?? new RiderConditionsAnalysisDTO(statisticsItemId, 0, 0, [], [], 0.01));
    }
}
