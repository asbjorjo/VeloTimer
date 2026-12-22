using System.Globalization;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Notifications;

/// <summary>
/// Hides the API does not store: anonymous visitors' hides and "this browser session" hides.
/// <see cref="Name"/> ends with the browser session, so it needs no consent. It holds only notice ids, the chosen option and when it was hidden, pruned to active notices.
/// </summary>
public static class HiddenNoticeCookies
{
    public const string Name = "vt_hidden_session";
    public const int MaximumEntries = NotificationLimits.MaximumActive;

    public sealed record Entry(Guid Id, NotificationHideOption Option, DateTimeOffset HiddenAtUtc)
    {
        public DateTimeOffset? HiddenUntilUtc => Option == NotificationHideOption.Day
            ? HiddenAtUtc.AddSeconds(NotificationLimits.HideForDaySeconds)
            : null;

        public bool AppliesAt(DateTimeOffset now) => HiddenUntilUtc is not { } until || until > now;

        public NotificationHideDTO ToDto() => new(Option, HiddenAtUtc, HiddenUntilUtc);
    }

    /// <summary>The cookie's entries, by notice.</summary>
    public static Dictionary<Guid, Entry> Read(IRequestCookieCollection cookies)
    {
        var entries = new Dictionary<Guid, Entry>();
        foreach (var entry in Parse(cookies[Name])) entries[entry.Id] = entry;
        return entries;
    }

    /// <summary>Adds browser-held hides to notices that have no stored hide.</summary>
    public static ActiveNotificationsDTO Merge(ActiveNotificationsDTO list, IReadOnlyDictionary<Guid, Entry> entries)
    {
        if (entries.Count == 0) return list;
        var items = list.Items.Select(item =>
            item.Hide is null && entries.TryGetValue(item.Id, out var entry) && entry.AppliesAt(list.ServerNowUtc)
                ? item with { Hide = entry.ToDto() }
                : item).ToList();
        return list with { Items = items };
    }

    /// <summary>Keeps only entries for listed notices that still apply.</summary>
    public static Dictionary<Guid, Entry> Prune(IReadOnlyDictionary<Guid, Entry> entries, ActiveNotificationsDTO list)
    {
        var listed = list.Items.Select(item => item.Id).ToHashSet();
        return entries.Values.Where(entry => listed.Contains(entry.Id) && entry.AppliesAt(list.ServerNowUtc))
            .ToDictionary(entry => entry.Id);
    }

    public static bool SameEntries(IReadOnlyDictionary<Guid, Entry> left, IReadOnlyDictionary<Guid, Entry> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var other) && other == pair.Value);

    /// <summary>Writes the cookie from <paramref name="entries"/>; with none it is deleted.</summary>
    public static void Write(HttpContext http, IReadOnlyDictionary<Guid, Entry> entries)
    {
        var value = Format(entries.Values.OrderByDescending(entry => entry.HiddenAtUtc).Take(MaximumEntries));
        var options = new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true
        };
        if (value.Length == 0)
        {
            if (http.Request.Cookies.ContainsKey(Name)) http.Response.Cookies.Delete(Name, options);
            return;
        }
        http.Response.Cookies.Append(Name, value, options);
    }

    // Entry: 32 hex digits, option letter, Unix seconds hidden at; entries joined by '.'.
    internal static string Format(IEnumerable<Entry> entries) => string.Join('.', entries.Select(entry =>
        entry.Id.ToString("N") + Letter(entry.Option) + entry.HiddenAtUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

    internal static IEnumerable<Entry> Parse(string? value)
    {
        if (string.IsNullOrEmpty(value)) yield break;
        var count = 0;
        foreach (var part in value.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (++count > MaximumEntries) yield break;
            if (part.Length < 34 || !Guid.TryParseExact(part.AsSpan(0, 32), "N", out var id)) continue;
            if (Option(part[32]) is not { } option) continue;
            if (!long.TryParse(part.AsSpan(33), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
                seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) continue;
            yield return new(id, option, DateTimeOffset.FromUnixTimeSeconds(seconds));
        }
    }

    private static char Letter(NotificationHideOption option) => option switch
    {
        NotificationHideOption.Good => 'g',
        NotificationHideOption.Day => 'd',
        _ => 's'
    };

    private static NotificationHideOption? Option(char letter) => letter switch
    {
        'g' => NotificationHideOption.Good,
        'd' => NotificationHideOption.Day,
        's' => NotificationHideOption.Session,
        _ => null
    };
}
