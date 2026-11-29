// Info screen driver for /display/{slug} (docs/info-screens-plan.md, "Screens, refresh and preview").
// No framework and no cookies: polls the current page's HTML fragment with an ETag and swaps it in only when it
// changed, rotates pages on their durations, keeps the last content and shows "offline since" when the network
// drops (retrying with backoff up to 60 s), reloads after an admin saves (new display version) and once a night,
// and ticks the header clock every second. The pure helpers are exported for node --test.

export const MaximumBackoffMs = 60_000;
export const NightlyReloadHour = 3;
export const RequestTimeoutMs = 10_000;
export const DefaultPageSeconds = 15;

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

export function start(root, { fetch: fetchImpl = globalThis.fetch.bind(globalThis), now = () => new Date(),
    reload = () => location.reload(), setTimer = setTimeout, clearTimer = clearTimeout, setTicker = setInterval } = {}) {
    const slug = root.dataset.slug;
    const version = root.dataset.version;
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
    let reloading = false;
    const current = () => root.querySelector("[data-display-frame]");
    if (root.dataset.frameEtag && current()) frames.set(0, { etag: root.dataset.frameEtag, html: current().outerHTML });

    const doReload = () => { if (!reloading) { reloading = true; reload(); } };

    const swap = html => {
        const template = document.createElement("template");
        template.innerHTML = html;
        const next = template.content.querySelector("[data-display-frame]");
        const existing = current();
        if (next && existing) existing.replaceWith(next);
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

    const load = async index => {
        const cached = frames.get(index);
        const controller = typeof AbortController === "function" ? new AbortController() : null;
        const timeout = controller ? setTimer(() => controller.abort(), RequestTimeoutMs) : null;
        try {
            const response = await fetchImpl(`/bff/displays/${encodeURIComponent(slug)}/frame?page=${index}`, {
                cache: "no-store", credentials: "omit", signal: controller?.signal,
                headers: cached ? { "If-None-Match": cached.etag } : {}
            });
            if (response.status === 404) { doReload(); return; }
            if (response.status === 304 && cached) {
                if (index === page && index !== pageOfFrame()) swap(cached.html);
                markOnline();
                return;
            }
            if (response.status !== 200) throw new Error(`frame ${response.status}`);
            if (versionChanged(version, response.headers.get("X-Display-Version"))) { doReload(); return; }
            const html = await response.text();
            const etag = response.headers.get("ETag");
            if (etag) frames.set(index, { etag, html });
            if (index === page) swap(html);
            markOnline();
        } catch {
            // Keep the last content; on a page change show the cached page if this screen has seen it before.
            if (cached && index === page && index !== pageOfFrame()) swap(cached.html);
            markOffline();
        } finally {
            if (timeout !== null) clearTimer(timeout);
        }
    };

    const pageOfFrame = () => Number(current()?.dataset.page ?? 0);

    const schedulePoll = () => {
        if (pollTimer !== null) clearTimer(pollTimer);
        pollTimer = setTimer(async () => {
            pollTimer = null;
            await load(page);
            schedulePoll();
        }, backoffDelay(failures, refreshSeconds));
    };

    const rotate = () => {
        if (count < 2) return;
        setTimer(async () => {
            page = nextPage(page, count);
            await load(page);
            schedulePoll();
            rotate();
        }, pageDuration(durations, page));
    };

    function tickClock() {
        const date = now();
        root.querySelectorAll("[data-display-clock]").forEach(clock => { clock.textContent = formatClock(date, timeZone); });
        if (failures === 0 && shouldNightlyReload(date, loadedAt, timeZone)) doReload();
    }

    tickClock();
    setTicker(tickClock, 1000);
    schedulePoll();
    rotate();
    return { state: () => ({ page, failures, offlineSince, frames: frames.size }) };
}

if (typeof document !== "undefined") {
    const root = document.getElementById("vt-display-screen");
    if (root) start(root);
}
