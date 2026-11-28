using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Replay;

namespace VeloTime.Agent.Legacy;

/// <summary>
/// A <c>Source</c> replay over the v1 database: every v1 <c>passing</c> row of the track is a raw ProChip passing. See
/// <c>docs/legacy-statistics-migration-plan.md</c>. Not advertised until <see cref="LegacyStartupWorker"/> has read
/// the track, so an admin cannot start a replay against a database the agent has never reached.
/// </summary>
internal sealed class LegacyPassingSource(ILegacyPassingStore store, IOptions<LegacyOptions> options) : IPassingReplaySource
{
    private volatile LegacyTrack? track;

    /// <summary>The track read at startup, or null until then.</summary>
    public LegacyTrack? Track => track;

    /// <summary>Called once the track is known; advertises the replay.</summary>
    public void SetTrack(LegacyTrack value)
    {
        track = value;
        CapabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool ReadsInTimeOrder => true;

    // No MaxRange: one request may cover years. The cutover cap is applied when reading.
    public PassingReplayCapability? Describe() => track is { } t
        ? new PassingReplayCapability(PassingReplayModes.Source, t.OldestPassingUtc ?? options.Value.CutoverUtc, MaxRange: null, SupportsLoopFilter: true)
        : null;

    public async IAsyncEnumerable<PassingReplayItem> ReadAsync(PassingReplayRange range, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (track is null)
            throw new PassingReplaySourceUnavailableException("The VeloTimer v1 track has not been read yet.");
        var settings = options.Value;
        var from = AsUtc(range.FromUtc);
        var to = AsUtc(range.ToUtc);
        if (settings.CutoverUtc is { } cutover && AsUtc(cutover) < to) to = AsUtc(cutover);
        if (from >= to) yield break;

        IReadOnlyCollection<int>? loops = null;
        if (range.LoopIds is { Count: > 0 } requested)
        {
            loops = requested
                .Select(l => int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : (int?)null)
                .OfType<int>().Distinct().ToArray();
            // Only loop IDs this agent never sends were asked for, so nothing matches.
            if (loops.Count == 0) yield break;
        }

        var pageSize = Math.Max(1, settings.PageSize);
        LegacyKeyset? after = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await store.ReadPageAsync(settings.TrackSlug, from, to, loops, after, pageSize, cancellationToken);
            foreach (var row in page)
                yield return LegacyPassingMapper.Map(row, settings.TrackSlug);
            if (page.Count < pageSize) yield break;
            after = new LegacyKeyset(page[^1].TimeUtc, page[^1].Id);
        }
    }

    public event EventHandler? CapabilityChanged;

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
}
