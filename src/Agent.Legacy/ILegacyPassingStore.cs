namespace VeloTime.Agent.Legacy;

/// <summary>
/// Read access to the v1 database. Implementations throw
/// <see cref="Replay.PassingReplaySourceUnavailableException"/> when the database cannot be reached.
/// </summary>
internal interface ILegacyPassingStore
{
    /// <summary>The track with its loops and oldest passing, or null when v1 has no track with this slug.</summary>
    Task<LegacyTrack?> ReadTrackAsync(string trackSlug, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> passings of the track in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>),
    /// after <paramref name="after"/> in (<c>time</c>, <c>id</c>) order, optionally only on <paramref name="loopIds"/>.
    /// </summary>
    Task<IReadOnlyList<LegacyPassingRow>> ReadPageAsync(string trackSlug, DateTime fromUtc, DateTime toUtc,
        IReadOnlyCollection<int>? loopIds, LegacyKeyset? after, int limit, CancellationToken cancellationToken);
}
