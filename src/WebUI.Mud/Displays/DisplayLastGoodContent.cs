using System.Collections.Concurrent;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.WebUI.Mud.Displays;

/// <summary>
/// The last content each info screen slug rendered from, kept in this process for <see cref="Lifetime"/>. A screen
/// document (above all the no-JavaScript basic screen, which reloads the whole page on every turn and has no
/// previous frame to keep) renders it when the Displays read fails or times out: public screens show stale data
/// rather than an unavailable page. Displays' own per-panel last good data covers a slow Statistics; this covers a
/// slow or unreachable Displays API.
/// </summary>
public sealed class DisplayLastGoodContent(TimeProvider clock)
{
    /// <summary>As Displays' per-panel last good data.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
    /// <summary>Bound on remembered slugs; only slugs Displays answered for are stored, so this is a safety net.</summary>
    internal const int MaximumEntries = 512;

    private readonly ConcurrentDictionary<string, (DisplayContentDTO Content, DateTimeOffset StoredAt)> entries =
        new(StringComparer.Ordinal);

    public void Store(DisplayContentDTO content)
    {
        if (entries.Count >= MaximumEntries && !entries.ContainsKey(content.Slug)) Prune();
        if (entries.Count >= MaximumEntries && !entries.ContainsKey(content.Slug)) return;
        entries[content.Slug] = (content, clock.GetUtcNow());
    }

    /// <summary>The slug is gone (unknown or disabled): never stand in for it again.</summary>
    public void Forget(string slug) => entries.TryRemove(slug, out _);

    public DisplayContentDTO? Get(string slug)
    {
        if (!entries.TryGetValue(slug, out var entry)) return null;
        if (clock.GetUtcNow() - entry.StoredAt <= Lifetime) return entry.Content;
        entries.TryRemove(new KeyValuePair<string, (DisplayContentDTO, DateTimeOffset)>(slug, entry));
        return null;
    }

    private void Prune()
    {
        var now = clock.GetUtcNow();
        foreach (var (slug, entry) in entries)
            if (now - entry.StoredAt > Lifetime) entries.TryRemove(slug, out _);
    }
}
