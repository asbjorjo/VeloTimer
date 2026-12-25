using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.WebUI.Mud.Displays;

/// <summary>
/// Who may open each info screen, read from the Displays API and kept in this process: a change applies within
/// <see cref="Freshness"/>. While Displays does not answer, the last known rule stays in force, so an outage neither
/// opens a restricted screen nor closes one that is running.
/// </summary>
public sealed class DisplayAccessRules(IHttpClientFactory httpClients, TimeProvider clock)
{
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(10);
    /// <summary>
    /// How long to wait for Displays when an earlier rule can stand in: short, because the screen's content is read
    /// after this and display.js gives up on a request after 10 s.
    /// </summary>
    public static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(1.5);
    /// <summary>Bound on remembered slugs; only slugs Displays answered for are stored.</summary>
    internal const int MaximumEntries = 512;

    private readonly ConcurrentDictionary<string, (DisplayAccessRuleDTO Rule, DateTimeOffset CheckedAt)> entries = new(StringComparer.Ordinal);

    /// <summary>
    /// The rule for a slug; null when Displays knows no such screen (the screen routes then answer 404 themselves).
    /// Throws when Displays fails and no earlier rule is known.
    /// </summary>
    public async Task<DisplayAccessRuleDTO?> GetAsync(string slug, CancellationToken cancellationToken)
    {
        if (!DisplayRules.IsValidSlug(slug)) return null;
        var known = entries.TryGetValue(slug, out var entry);
        if (known && clock.GetUtcNow() - entry.CheckedAt < Freshness) return entry.Rule;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (known) limit.CancelAfter(RefreshTimeout);
            var rule = await ReadAsync(slug, limit.Token);
            if (rule is null) entries.TryRemove(slug, out _);
            else Store(slug, rule);
            return rule;
        }
        catch (Exception) when (known && !cancellationToken.IsCancellationRequested)
        {
            // Asked again after the next interval, not on every request of an outage.
            Store(slug, entry.Rule);
            return entry.Rule;
        }
    }

    private void Store(string slug, DisplayAccessRuleDTO rule)
    {
        if (entries.Count >= MaximumEntries && !entries.ContainsKey(slug))
            foreach (var stale in entries.Where(e => clock.GetUtcNow() - e.Value.CheckedAt > Freshness).ToArray()) entries.TryRemove(stale);
        if (entries.Count < MaximumEntries || entries.ContainsKey(slug)) entries[slug] = (rule, clock.GetUtcNow());
    }

    private async Task<DisplayAccessRuleDTO?> ReadAsync(string slug, CancellationToken cancellationToken)
    {
        using var response = await httpClients.CreateClient(DisplayContentReader.ClientName)
            .GetAsync(DisplayRoutes.AccessBySlugPath(slug), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<DisplayAccessRuleDTO>(cancellationToken)
            ?? throw new HttpRequestException("Displays answered 200 without an access rule.", null, response.StatusCode);
    }

    /// <summary>Open without networks and key; otherwise the viewer needs an allowed address or the right key.</summary>
    public static bool Allows(DisplayAccessRuleDTO rule, IPAddress? address, string? key)
    {
        if (rule.Networks.Count == 0 && rule.KeySha256 is null) return true;
        if (rule.KeySha256 is { } hash && DisplayNetworks.IsKey(key) &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(DisplayNetworks.Hash(key!)), Encoding.ASCII.GetBytes(hash))) return true;
        return DisplayNetworks.Contains(rule.Networks, address);
    }
}
