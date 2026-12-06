using Microsoft.Extensions.Logging;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The reader's notices for one browser tab (WASM) or circuit. Seeded from prerender, kept fresh by a timer at the
/// next start, end or hide expiry, a poll every two minutes and a refresh when the tab becomes visible.
/// Failures never reach the reader: the last good list stays and loads retry with backoff.
/// </summary>
public sealed class NotificationsState(INotificationsService service, ILogger<NotificationsState> logger, TimeProvider time)
    : IAsyncDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LastRetry = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _polling = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<Guid, NotificationHideDTO> _localHides = [];
    // Seen and already hidden, but kept on screen until the reader moves on (closes the bell or navigates).
    private readonly HashSet<Guid> _lingering = [];
    // Shown again by the reader in this tab: never hidden automatically again here.
    private readonly HashSet<Guid> _shownAgain = [];
    private IReadOnlyList<NotificationDTO> _items = [];
    private DateTimeOffset? _nextChangeAtUtc;
    private TimeSpan _clockOffset;
    private string? _etag;
    private Guid? _pageFacilityId;
    private int _failures;
    private DateTimeOffset _nextPollAt = DateTimeOffset.MinValue;
    private CancellationTokenSource? _wake;
    private Task? _loop;

    /// <summary>Delays between attempts to save a hide or "show again" after the first attempt fails.</summary>
    public IReadOnlyList<TimeSpan> SaveRetryDelays { get; set; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    /// <summary>Raised after any change in the list or in what is visible now.</summary>
    public event Action? Changed;
    /// <summary>Raised when the banner asks the bell to open.</summary>
    public event Action? OpenRequested;

    public bool Loaded { get; private set; }

    /// <summary>The facility the current page is about, whose notices the list includes (issue #213).</summary>
    public Guid? PageFacilityId { get { lock (_gate) return _pageFacilityId; } }

    /// <summary>
    /// Sets the page's facility. When it changes after the list loaded, the list is fetched again soon (without the
    /// ETag, since it is a different list). Returns true when it changed.
    /// </summary>
    public bool SetPageFacility(Guid? facilityId)
    {
        bool loaded;
        lock (_gate)
        {
            if (_pageFacilityId == facilityId) return false;
            _pageFacilityId = facilityId;
            _etag = null;
            loaded = Loaded;
        }
        if (loaded) RefreshSoon();
        return true;
    }

    /// <summary>False while the browser tab is in the background; a banner there does not count as seen.</summary>
    public bool PageVisible { get; private set; } = true;

    /// <summary>Every listed notice, including ones that start later, in display order.</summary>
    public IReadOnlyList<NotificationDTO> Items { get { lock (_gate) return _items; } }

    /// <summary>Server time, corrected for the browser clock's offset.</summary>
    public DateTimeOffset Now => time.GetUtcNow() + _clockOffset;

    /// <summary>The list as the reader sees it, for prerender persistence.</summary>
    public ActiveNotificationsDTO? Snapshot
    {
        get { lock (_gate) return Loaded ? new(Now, _nextChangeAtUtc, _items) : null; }
    }

    public static bool IsActive(NotificationDTO notice, DateTimeOffset now) =>
        notice.StartsAtUtc <= now && (notice.EndsAtUtc is not { } end || end > now);

    public static bool IsHidden(NotificationDTO notice, DateTimeOffset now) =>
        notice.Hide is { } hide && (hide.HiddenUntilUtc is not { } until || until > now);

    /// <summary>Notices active now, hidden ones included, most severe first.</summary>
    public IReadOnlyList<NotificationDTO> Current()
    {
        var now = Now;
        return Items.Where(notice => IsActive(notice, now)).ToList();
    }

    /// <summary>
    /// Hidden as the reader sees it now. A notice hidden because it was seen still shows as unhidden until the reader
    /// moves on, so it does not vanish while being read.
    /// </summary>
    public bool ShowsAsHidden(NotificationDTO notice, DateTimeOffset now)
    {
        if (!IsHidden(notice, now)) return false;
        lock (_gate) return !_lingering.Contains(notice.Id);
    }

    /// <summary>Active notices the reader has not hidden: the badge count.</summary>
    public int UnhiddenCount()
    {
        var now = Now;
        return Items.Count(notice => IsActive(notice, now) && !ShowsAsHidden(notice, now));
    }

    /// <summary>Warnings and errors for the banner, most severe first.</summary>
    public IReadOnlyList<NotificationDTO> BannerNotices()
    {
        var now = Now;
        return Items.Where(notice => notice.Severity >= NotificationSeverity.Warning && IsActive(notice, now) && !ShowsAsHidden(notice, now)).ToList();
    }

    /// <summary>
    /// The reader has seen these notices (bell opened, or banner on screen for <see cref="SeenAfter"/>). Each one
    /// not yet hidden is hidden with <see cref="SeenHideOption"/> and saved at once, so it is gone on the next page
    /// load, but stays on screen until <see cref="SettleSeen"/>. Notices the reader chose to show again are skipped.
    /// </summary>
    public Task MarkSeenAsync(IEnumerable<NotificationDTO> notices)
    {
        var now = Now;
        var saves = new List<Task>();
        foreach (var notice in notices)
        {
            if (!IsActive(notice, now) || SeenHideOption(notice.Severity) is not { } option) continue;
            NotificationHideDTO hide;
            lock (_gate)
            {
                if (_shownAgain.Contains(notice.Id) || _lingering.Contains(notice.Id)) continue;
                var current = _items.FirstOrDefault(item => item.Id == notice.Id);
                if (current is null || IsHidden(current, now)) continue;
                hide = NewHide(option, now);
                _lingering.Add(notice.Id);
                _localHides[notice.Id] = hide;
                _items = _items.Select(item => item.Id == notice.Id ? item with { Hide = hide } : item).ToList();
            }
            saves.Add(SaveAsync("hide", notice.Id, ct => service.HideAsync(notice.Id, option, ct)));
        }
        return Task.WhenAll(saves);
    }

    /// <summary>
    /// How a seen notice is hidden: warnings for a day, so a notice that is still current comes back tomorrow;
    /// info for good; errors for the browser session. Null for a severity readers cannot hide.
    /// </summary>
    public static NotificationHideOption? SeenHideOption(NotificationSeverity severity) =>
        severity == NotificationSeverity.Warning ? NotificationHideOption.Day
        : NotificationHideOptions.For(severity) is [var option, ..] ? option : null;

    /// <summary>The reader moved on: notices hidden because they were seen leave the banner and the badge.</summary>
    public void SettleSeen()
    {
        lock (_gate)
        {
            if (_lingering.Count == 0) return;
            _lingering.Clear();
        }
        Changed?.Invoke();
    }

    /// <summary>How long a banner must be on screen, in a visible tab, before it counts as seen.</summary>
    public static readonly TimeSpan SeenAfter = TimeSpan.FromSeconds(5);

    public void SetPageVisible(bool visible)
    {
        if (PageVisible == visible) return;
        PageVisible = visible;
        Changed?.Invoke();
    }

    public void RequestOpen() => OpenRequested?.Invoke();

    /// <summary>Uses a list rendered during prerender without fetching again.</summary>
    public void Seed(ActiveNotificationsDTO list) => Apply(new NotificationsRead(list, null));

    /// <summary>Loads the list now. Returns false on failure, which is logged; the last good list stays.</summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try { await _polling.WaitAsync(linked.Token); }
        catch (OperationCanceledException) { return false; }
        try
        {
            var facility = PageFacilityId;
            var read = await service.ActiveAsync(_etag, linked.Token, facility);
            _failures = 0;
            // The page moved to another facility meanwhile: this list is stale, so read again at once.
            _nextPollAt = facility == PageFacilityId ? time.GetUtcNow() + PollInterval : DateTimeOffset.MinValue;
            if (!read.NotModified) Apply(read);
            return true;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { return false; }
        catch (Exception exception)
        {
            _failures++;
            var retry = TimeSpan.FromTicks(Math.Min(LastRetry.Ticks, FirstRetry.Ticks << Math.Min(_failures - 1, 16)));
            _nextPollAt = time.GetUtcNow() + retry;
            logger.LogWarning(exception, "Loading notifications failed ({Failures} in a row); retrying in {Retry}.", _failures, retry);
            return false;
        }
        finally { _polling.Release(); }
    }

    /// <summary>Hides at once and saves in the background. A failed save is logged, never shown.</summary>
    public Task HideAsync(NotificationDTO notice, NotificationHideOption option)
    {
        var now = Now;
        var hide = NewHide(option, now);
        lock (_gate)
        {
            _lingering.Remove(notice.Id);
            _localHides[notice.Id] = hide;
            _items = _items.Select(item => item.Id == notice.Id ? item with { Hide = hide } : item).ToList();
        }
        Changed?.Invoke();
        return SaveAsync("hide", notice.Id, ct => service.HideAsync(notice.Id, option, ct));
    }

    /// <summary>"Show again": shows at once and saves in the background.</summary>
    public Task UnhideAsync(NotificationDTO notice)
    {
        lock (_gate)
        {
            _lingering.Remove(notice.Id);
            _shownAgain.Add(notice.Id);
            _localHides.Remove(notice.Id);
            _items = _items.Select(item => item.Id == notice.Id ? item with { Hide = null } : item).ToList();
        }
        Changed?.Invoke();
        return SaveAsync("show again", notice.Id, ct => service.UnhideAsync(notice.Id, ct));
    }

    private static NotificationHideDTO NewHide(NotificationHideOption option, DateTimeOffset now) =>
        new(option, now, option == NotificationHideOption.Day ? now.AddSeconds(NotificationLimits.HideForDaySeconds) : null);

    /// <summary>Starts timers and polling. Call once interactivity starts; never during prerender.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_loop is not null || _lifetime.IsCancellationRequested) return;
            if (Loaded && _nextPollAt == DateTimeOffset.MinValue) _nextPollAt = time.GetUtcNow() + PollInterval;
            _loop = RunAsync(_lifetime.Token);
        }
    }

    /// <summary>Refreshes soon, for example when the tab becomes visible again.</summary>
    public void RefreshSoon()
    {
        lock (_gate) _nextPollAt = DateTimeOffset.MinValue;
        Wake();
    }

    private void Wake()
    {
        CancellationTokenSource? wake;
        lock (_gate) wake = _wake;
        try { wake?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        await Task.Yield();
        while (!cancellationToken.IsCancellationRequested)
        {
            using (var wake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                TimeSpan delay;
                lock (_gate)
                {
                    // Publish the wake source before reading the schedule: a RefreshSoon or list change
                    // after this point cancels the delay, and one before it is already in what we read.
                    // The other way round, a RefreshSoon right after Start could miss both and wait a
                    // whole poll interval.
                    _wake = wake;
                    var now = time.GetUtcNow();
                    var wakeAt = NextLocalChange() is { } change && change < _nextPollAt ? change : _nextPollAt;
                    delay = wakeAt - now;
                    if (delay > PollInterval) delay = PollInterval;
                }
                try { if (delay > TimeSpan.Zero) await Task.Delay(delay, time, wake.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                catch (OperationCanceledException) { return; }
                finally { lock (_gate) _wake = null; }
            }
            if (time.GetUtcNow() >= _nextPollAt) await RefreshAsync(cancellationToken);
            // A start, end or hide expiry passed, or the list changed: redraw either way.
            Changed?.Invoke();
        }
    }

    /// <summary>The next start, end or hide expiry after now, in this clock's time.</summary>
    private DateTimeOffset? NextLocalChange()
    {
        var now = Now;
        DateTimeOffset? next = _nextChangeAtUtc > now ? _nextChangeAtUtc : null;
        foreach (var item in Items)
        {
            foreach (var instant in new[] { item.StartsAtUtc, item.EndsAtUtc, item.Hide?.HiddenUntilUtc })
                if (instant > now && (next is null || instant < next)) next = instant;
        }
        // A small margin so the boundary has passed when the timer fires.
        return next - _clockOffset + TimeSpan.FromMilliseconds(250);
    }

    private void Apply(NotificationsRead read)
    {
        var list = read.List!;
        lock (_gate)
        {
            var previous = _items.ToDictionary(item => item.Id);
            var listed = list.Items.Select(item => item.Id).ToHashSet();
            foreach (var id in _localHides.Keys.Where(id => !listed.Contains(id)).ToList()) _localHides.Remove(id);
            _lingering.RemoveWhere(id => !listed.Contains(id));
            _items = list.Items
                .Select(item =>
                {
                    var hide = item.Hide;
                    if (hide is null && _localHides.TryGetValue(item.Id, out var local)) hide = local;
                    if (hide is null && !read.IncludesBrowserHides && previous.TryGetValue(item.Id, out var known)) hide = known.Hide;
                    return item with { Hide = hide };
                })
                .OrderByDescending(item => item.Severity)
                .ThenByDescending(item => item.StartsAtUtc)
                .ThenBy(item => item.Id)
                .ToList();
            _nextChangeAtUtc = list.NextChangeAtUtc;
            _clockOffset = list.ServerNowUtc - time.GetUtcNow();
            if (read.ETag is not null) _etag = read.ETag;
            Loaded = true;
        }
        Changed?.Invoke();
        Wake();
    }

    private async Task SaveAsync(string action, Guid id, Func<CancellationToken, Task> save)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await save(_lifetime.Token);
                return;
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
            catch (Exception exception) when (attempt < SaveRetryDelays.Count)
            {
                logger.LogInformation(exception, "Notification {Action} for {Id} failed; retrying.", action, id);
                try { await Task.Delay(SaveRetryDelays[attempt], time, _lifetime.Token); }
                catch (OperationCanceledException) { return; }
            }
            catch (Exception exception)
            {
                // The choice stays in this tab; it may reappear on a later page load.
                logger.LogWarning(exception, "Notification {Action} for {Id} failed after retries.", action, id);
                return;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_lifetime.IsCancellationRequested) return;
        _lifetime.Cancel();
        if (_loop is not null)
        {
            try { await _loop; }
            catch (OperationCanceledException) { }
        }
    }
}
