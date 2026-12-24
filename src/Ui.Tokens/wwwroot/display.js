// Info screen driver for /d/{slug} (docs/info-screens-plan.md, "Screens, refresh and preview").
// No framework and no cookies: polls the current page's HTML fragment with an ETag and swaps it in only when it
// changed, rotates pages on their durations, keeps the last content and shows "offline since" when the network
// drops (retrying with backoff up to 60 s), reloads after an admin saves (new display version), when the display
// is gone and once a night, and ticks the header clock every second. A reload only happens after a probe of the
// screen document shows VeloTime answering, so a proxy or ingress error never replaces the screen with a page that
// has no script. The pure helpers and start() (with injectable fetch, clock, reload and timers) are exported for
// node --test.

export const MaximumBackoffMs = 60_000;
export const NightlyReloadHour = 3;
export const RequestTimeoutMs = 10_000;
export const DefaultPageSeconds = 15;
/** Header on every VeloTime /d/{slug} answer, including its 402, 403, 404 and 503 pages. */
export const MarkerHeader = "X-VeloTime-Display";
/** Problem code of a frame 404 for an unknown or disabled display (DisplayErrorCodes.NotFound). */
export const NotFoundCode = "displays.not_found";
/** Problem code of a frame 402 while Info screens is off at the display's facility (DisplayErrorCodes.FacilityInactive). */
export const InactiveCode = "facility.subscription_inactive";
/** Problem code of a frame 403 for a viewer without an allowed address or the secret link (DisplayErrorCodes.Restricted). */
export const RestrictedCode = "displays.restricted";
const MessageCodes = { 402: InactiveCode, 403: RestrictedCode, 404: NotFoundCode };

/** Seconds each facility notice shows before the next takes its turn (velotime-display.css vt-display-notice-turn-N). */
export const NoticeTurnSeconds = 8;

/**
 * Facility notices take turns through a CSS animation that restarts whenever a frame is swapped in (page rotation,
 * new content). Pin each turn animation to the wall clock so the turns run on across swaps instead of always
 * showing the first notice again.
 */
export function alignNoticeTurns(root, nowMs) {
    if (typeof root?.getAnimations !== "function") return;
    for (const animation of root.getAnimations({ subtree: true })) {
        const turns = /^vt-display-notice-turn-(\d+)$/.exec(animation.animationName ?? "");
        if (turns) animation.currentTime = nowMs % (Number(turns[1]) * NoticeTurnSeconds * 1000);
    }
}

/** Delay before the next poll: the refresh interval, doubled per consecutive failure, at most 60 s. */
export function backoffDelay(failures, refreshSeconds) {
    const base = Math.max(1, Number(refreshSeconds) || 10) * 1000;
    if (!failures || failures < 1) return Math.min(base, MaximumBackoffMs);
    return Math.min(base * 2 ** Math.min(failures - 1, 16), MaximumBackoffMs);
}

/** The page after `current` in rotation; 0 when there is at most one page. */
export function nextPage(current, count) {
    return count > 1 ? (current + 1) % count : 0;
}

/** How long page `index` stays up, in milliseconds. */
export function pageDuration(durations, index) {
    const seconds = Number(Array.isArray(durations) ? durations[index] : undefined);
    return (Number.isFinite(seconds) && seconds > 0 ? seconds : DefaultPageSeconds) * 1000;
}

/** Wall-clock parts of `date` in an IANA zone (falls back to UTC for an unknown zone). */
export function zonedParts(date, timeZone) {
    let format;
    try {
        format = new Intl.DateTimeFormat("en-GB", { timeZone, hourCycle: "h23", year: "numeric", month: "2-digit",
            day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit" });
    } catch {
        format = new Intl.DateTimeFormat("en-GB", { timeZone: "UTC", hourCycle: "h23", year: "numeric", month: "2-digit",
            day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit" });
    }
    const parts = Object.fromEntries(format.formatToParts(date).map(part => [part.type, part.value]));
    return { date: `${parts.year}-${parts.month}-${parts.day}`, hour: Number(parts.hour) % 24, minute: parts.minute, second: parts.second };
}

/** "HH:mm" or "HH:mm:ss" in the display zone, as the server renders it. */
export function formatClock(date, timeZone, seconds = false) {
    const parts = zonedParts(date, timeZone);
    const hour = String(parts.hour).padStart(2, "0");
    return seconds ? `${hour}:${parts.minute}:${parts.second}` : `${hour}:${parts.minute}`;
}

/**
 * Reload once a night: true during the 03:00 hour (display zone) unless the page was loaded on that same local
 * date during that hour already.
 */
export function shouldNightlyReload(now, loadedAt, timeZone) {
    const current = zonedParts(now, timeZone);
    if (current.hour !== NightlyReloadHour) return false;
    const loaded = zonedParts(loadedAt, timeZone);
    return !(loaded.date === current.date && loaded.hour === NightlyReloadHour);
}

/** True when a frame response reports a display version other than the one this page was rendered from. */
export function versionChanged(pageVersion, responseVersion) {
    return responseVersion !== null && responseVersion !== undefined && responseVersion !== "" &&
        String(responseVersion) !== String(pageVersion);
}

/**
 * True for VeloTime's own frame answer that the screen should reload onto its message page: a 404 with the
 * displays.not_found code, a 402 with the facility.subscription_inactive code or a 403 with the displays.restricted
 * code. Not a proxy's own.
 */
export async function isDisplayNotFound(response) {
    const expected = MessageCodes[response.status];
    if (!expected) return false;
    const type = response.headers.get("Content-Type") || "";
    if (!type.toLowerCase().startsWith("application/problem+json")) return false;
    try { return (await response.json())?.code === expected; } catch { return false; }
}

/** True when a probe of the screen document shows that reloading lands on a VeloTime page with its script or refresh. */
export function screenAnswers(response) {
    return response.status === 200 ||
        (response.status in MessageCodes && response.headers.get(MarkerHeader) === "1");
}

function defaultCreateFrame(html) {
    const template = document.createElement("template");
    template.innerHTML = html;
    return template.content.querySelector("[data-display-frame]");
}

export function start(root, { fetch: fetchImpl = globalThis.fetch.bind(globalThis), now = () => new Date(),
    reload = () => location.reload(), setTimer = setTimeout, clearTimer = clearTimeout, setTicker = setInterval,
    createFrame = defaultCreateFrame } = {}) {
    const slug = root.dataset.slug;
    const version = root.dataset.version;
    // The secret key the screen was opened with, sent on with every request.
    const key = root.dataset.key ? `k=${encodeURIComponent(root.dataset.key)}` : "";
    const timeZone = root.dataset.timeZone || "UTC";
    const refreshSeconds = Number(root.dataset.refreshSeconds) || 10;
    let durations = [];
    try { durations = JSON.parse(root.dataset.pages || "[]"); } catch { durations = []; }
    const count = Math.max(durations.length, 1);
    const loadedAt = now();
    const frames = new Map();
    let page = 0;
    let failures = 0;
    let offlineSince = null;
    let pollTimer = null;
    let reloading = false; // a reload probe is underway
    let reloaded = false; // reload() was called: stop polling and rotating
    let inFlight = null;
    const current = () => root.querySelector("[data-display-frame]");
    if (root.dataset.frameEtag && current()) frames.set(0, { etag: root.dataset.frameEtag, html: current().outerHTML });

    /** fetch with the 10 s timeout; credentials are never sent. */
    const request = async (url, headers = {}) => {
        const controller = typeof AbortController === "function" ? new AbortController() : null;
        const timeout = controller ? setTimer(() => controller.abort(), RequestTimeoutMs) : null;
        try {
            return await fetchImpl(url, { cache: "no-store", credentials: "omit", signal: controller?.signal, headers });
        } finally {
            if (timeout !== null) clearTimer(timeout);
        }
    };

    /**
     * Reload only when the screen document answers as VeloTime's; otherwise keep the content, show offline and let
     * the next poll (or the nightly check after it) try again.
     */
    const requestReload = async () => {
        if (reloading) return;
        reloading = true;
        let answers = false;
        try { answers = screenAnswers(await request(`/d/${encodeURIComponent(slug)}${key && `?${key}`}`)); } catch { answers = false; }
        if (answers) { reloaded = true; reload(); return; }
        reloading = false;
        markOffline();
    };

    const swap = html => {
        const next = createFrame(html);
        const existing = current();
        if (next && existing) existing.replaceWith(next);
        alignNoticeTurns(root, now().getTime());
        tickClock();
    };

    const markOnline = () => {
        failures = 0;
        offlineSince = null;
        root.querySelectorAll("[data-display-offline]").forEach(marker => { marker.hidden = true; marker.textContent = ""; });
        root.querySelectorAll("[data-display-updated]").forEach(time => { time.textContent = formatClock(now(), timeZone, true); });
    };

    const markOffline = () => {
        failures++;
        offlineSince ??= now();
        root.querySelectorAll("[data-display-offline]").forEach(marker => {
            marker.textContent = (marker.dataset.format || "Offline since {0}").replace("{0}", formatClock(offlineSince, timeZone));
            marker.hidden = false;
        });
    };

    const pageOfFrame = () => Number(current()?.dataset.page ?? 0);

    /** Show the cached frame of the current page, when this screen has seen it and is showing another page. */
    const showCached = () => {
        const cached = frames.get(page);
        if (cached && page !== pageOfFrame()) swap(cached.html);
    };

    const fetchFrame = async index => {
        const cached = frames.get(index);
        try {
            const response = await request(`/bff/displays/${encodeURIComponent(slug)}/frame?page=${index}${key && `&${key}`}`,
                cached ? { "If-None-Match": cached.etag } : {});
            if (response.status in MessageCodes && await isDisplayNotFound(response)) { await requestReload(); return; }
            if (response.status === 304 && cached) {
                if (index === page) showCached();
                markOnline();
                return;
            }
            if (response.status !== 200) throw new Error(`frame ${response.status}`);
            if (versionChanged(version, response.headers.get("X-Display-Version"))) { await requestReload(); return; }
            const html = await response.text();
            const etag = response.headers.get("ETag");
            if (etag) frames.set(index, { etag, html });
            if (index === page) swap(html);
            markOnline();
        } catch {
            // Keep the last content; on a page change show the cached page if this screen has seen it before.
            if (index === page) showCached();
            markOffline();
        }
    };

    /** Fetch the current page; at most one request is in flight, and a caller during one waits for it. */
    const load = () => inFlight ??= fetchFrame(page).finally(() => { inFlight = null; });

    const schedulePoll = () => {
        if (pollTimer !== null) clearTimer(pollTimer);
        if (reloaded) return;
        pollTimer = setTimer(async () => {
            pollTimer = null;
            await load();
            schedulePoll();
        }, backoffDelay(failures, refreshSeconds));
    };

    const rotate = () => {
        if (count < 2 || reloaded) return;
        setTimer(async () => {
            if (reloaded) return;
            page = nextPage(page, count);
            if (failures > 0 || reloading) {
                // Offline: rotate through what this screen has seen and leave fetching to the backed-off poll.
                showCached();
            } else {
                if (inFlight) await inFlight;
                if (failures === 0 && !reloading) {
                    await load();
                    schedulePoll();
                } else {
                    showCached();
                }
            }
            rotate();
        }, pageDuration(durations, page));
    };

    function tickClock() {
        const date = now();
        root.querySelectorAll("[data-display-clock]").forEach(clock => { clock.textContent = formatClock(date, timeZone); });
        if (failures === 0 && !reloading && shouldNightlyReload(date, loadedAt, timeZone)) requestReload();
    }

    alignNoticeTurns(root, now().getTime());
    tickClock();
    setTicker(tickClock, 1000);
    schedulePoll();
    rotate();
    return { state: () => ({ page, failures, offlineSince, frames: frames.size, reloading, inFlight: inFlight !== null }) };
}

if (typeof document !== "undefined") {
    const root = document.getElementById("vt-display-screen");
    if (root) start(root);
}
