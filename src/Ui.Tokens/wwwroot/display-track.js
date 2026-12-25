// Live track map for info screens (docs/track-map-plan.md, "Live track map on an info screen"). Loaded next to
// display.js when the screen has a track map panel. Follows the facility's live stream through the WebUI relay
// (GET /bff/facilities/{id}/live) and moves the riders along the outline the server drew.
// The stream says when a rider crossed a timing loop. Between loops a rider's place is an estimate: the loop of their
// last sample, plus the time since at that sample's speed. A rider who should have reached the next loop but has not
// waits just past it, fades and is then hidden, so nobody circles on after leaving the track.
// The Facilities map (trackmap-live.js in WebUI) shows riders with the same helpers and connect().
// The pure helpers, connect() and start() (with injectable fetch, clock and timers) are exported for node --test.

/** Seconds a rider may run past the next loop before we stop them: the stream is a second or two behind the track. */
export const GraceSeconds = 4;
/** Seconds a rider waits, faded, at an overdue loop before they are hidden. */
export const HideSeconds = 30;
/** The relay forwards a heartbeat every 15 s; without any event for this long the stream is taken as lost. */
export const SilenceMs = 45_000;
export const MaximumRetryMs = 60_000;
/** How often riders are redrawn: 30 a second is smooth, and light enough for a TV's browser. */
export const FrameMs = 33;
/** How long there must be room for a rider's values before they show, so they do not blink as riders pass each other. */
export const SettleMs = 750;
const Colours = 8;
const DotRadius = 17;
const NameSize = 24;
const ValuesSize = 19;
const SvgNamespace = "http://www.w3.org/2000/svg";

/** Splits a Server-Sent Events buffer into its complete events and the unfinished rest. */
export function parseEvents(buffer) {
    const text = buffer.replace(/\r\n/g, "\n");
    const events = [];
    let from = 0;
    for (let end = text.indexOf("\n\n", from); end >= 0; end = text.indexOf("\n\n", from)) {
        let type = "message";
        const data = [];
        for (const line of text.slice(from, end).split("\n")) {
            if (line.startsWith("event:")) type = line.slice(6).trim();
            else if (line.startsWith("data:")) data.push(line.slice(5).replace(/^ /, ""));
        }
        if (data.length > 0) events.push({ type, data: data.join("\n") });
        from = end + 2;
    }
    return { events, rest: text.slice(from) };
}

/** The riders on track: name, laps, recent samples and recent results by session id. `apply` takes the stream's events in order. */
export function createState() {
    const riders = new Map();
    let windowMs = 120_000;
    const rider = id => {
        if (!riders.has(id)) riders.set(id, { name: "", laps: null, samples: new Map(), entries: new Map() });
        return riders.get(id);
    };
    const add = sample => {
        const samples = rider(sample.sessionId).samples;
        const end = Date.parse(sample.timeEnd);
        samples.set(sample.id, { id: sample.id, pointStart: sample.coursePointStartId, pointEnd: sample.coursePointEndId, end,
            speed: Number(sample.speed) || 0, layout: sample.courseLayoutId });
        for (const rows of [samples, rider(sample.sessionId).entries])
            for (const [id, old] of rows) if (old.end < end - windowMs) rows.delete(id);
    };
    const addEntry = entry => rider(entry.sessionId).entries.set(entry.id, { id: entry.id, item: entry.statisticsItemId,
        end: Date.parse(entry.timeEnd), seconds: seconds(entry.duration) });
    const describe = data => Object.assign(rider(data.sessionId), { name: data.profileName, laps: data.lapCount ?? null });
    return {
        riders,
        apply(type, data) {
            switch (type) {
                case "snapshot":
                    riders.clear();
                    windowMs = seconds(data.window) * 1000 || windowMs;
                    data.riders.forEach(describe);
                    for (const item of data.samples) if (riders.has(item.sessionId)) add(item);
                    for (const item of data.entries ?? []) if (riders.has(item.sessionId)) addEntry(item);
                    break;
                case "rider": describe(data); break;
                case "left": riders.delete(data.sessionId); break;
                case "sample": if (riders.has(data.sessionId)) add(data); break;
                case "entry": if (riders.has(data.sessionId)) addEntry(data); break;
                case "revised":
                    for (const { samples, entries } of riders.values()) {
                        for (const id of data.removedSampleIds) samples.delete(id);
                        for (const id of data.removedEntryIds) entries.delete(id);
                    }
                    break;
            }
        }
    };
}

/** Seconds in a .NET TimeSpan string ("00:02:00", "1.00:00:00.5"). */
export function seconds(timeSpan) {
    const match = /^(?:(\d+)\.)?(\d+):(\d+):(\d+(?:\.\d+)?)$/.exec(timeSpan ?? "");
    return match ? Number(match[1] ?? 0) * 86_400 + Number(match[2]) * 3600 + Number(match[3]) * 60 + Number(match[4]) : 0;
}

/** The rider's newest sample, or null before their second passing. */
export function latestSample(rider) {
    let latest = null;
    for (const sample of rider.samples.values()) if (!latest || sample.end > latest.end) latest = sample;
    return latest;
}

/** An elapsed time as elsewhere in VeloTime: "17.123", "1:04.512"; cut off, not rounded, to thousandths. */
export function formatTime(total, point = ".") {
    // .NET sends ten-millionths; whole ones first, so that 11.234 does not become 11.233.
    const thousandths = Math.floor(Math.round(total * 1e7) / 1e4);
    const two = value => String(value).padStart(2, "0");
    const hours = Math.floor(thousandths / 3_600_000), minutes = Math.floor(thousandths / 60_000) % 60, whole = Math.floor(thousandths / 1000) % 60;
    const front = hours > 0 ? `${hours}:${two(minutes)}:${two(whole)}` : minutes > 0 ? `${minutes}:${two(whole)}` : `${whole}`;
    return `${front}${point}${String(thousandths % 1000).padStart(3, "0")}`;
}

/**
 * What stands under a rider's name: the values the panel shows ("speed", "time", "laps"), "" when none is known.
 * `format` is the panel's data-values: `show`, the time's `item`, the decimal `point`, the texts around the numbers and
 * what stands for a `missing` one.
 */
export function valuesOf(rider, format, nowMs, windowMs = 120_000) {
    if (!format) return "";
    const value = {
        speed: () => {
            const sample = latestSample(rider);
            return sample && sample.speed > 0 ? format.speed.replace("{0}", (sample.speed * 3.6).toFixed(1).replace(".", format.point)) : "";
        },
        time: () => {
            let latest = null;
            for (const entry of rider.entries.values())
                if (entry.item === format.item && entry.end >= nowMs - windowMs && (!latest || entry.end > latest.end)) latest = entry;
            return latest ? formatTime(latest.seconds, format.point) : "";
        },
        laps: () => rider.laps === null ? "" : (rider.laps === 1 ? format.lap : format.laps).replace("{0}", rider.laps)
    };
    const texts = format.show.map(name => value[name]?.() ?? "");
    return texts.some(Boolean) ? texts.map(text => text || format.missing).filter(Boolean).join(" · ") : "";
}

const modulo = (value, modulus) => ((value % modulus) + modulus) % modulus;

/** The drawn track a sample was ridden on: its layout when drawn, else one that has the sample's end point. */
export function trackOf(tracks, sample) {
    const has = track => track.points.some(point => point.id === sample.pointEnd);
    return tracks.find(track => track.id === sample.layout && has(track)) ?? tracks.find(has) ?? null;
}

/**
 * Where a rider is now, from their newest sample: `at` metres from the lap line, `overdue` seconds since they should
 * have shown at the next loop (0 when they are not late), and the `direction` they ride along the outline.
 */
export function estimate(track, sample, nowMs) {
    const place = id => track.points.find(point => point.id === id)?.at;
    const from = place(sample.pointEnd);
    if (from === undefined) return null;
    const before = place(sample.pointStart);
    // A loop is only ridden one way; an open course can be ridden back.
    const direction = !track.closed && before !== undefined && before > from ? -1 : 1;
    const elapsed = Math.max(0, (nowMs - sample.end) / 1000);
    let gap = Infinity;
    for (const point of track.points) {
        if (!point.timed) continue;
        const ahead = track.closed ? modulo(point.at - from, track.lap) || track.lap : (point.at - from) * direction;
        if (ahead > 0 && ahead < gap) gap = ahead;
    }
    // No loop ahead: a whole lap on a closed track, the end of an open one.
    let limit = gap + sample.speed * GraceSeconds;
    if (!track.closed) limit = Math.min(limit, direction > 0 ? track.lap - from : from);
    else if (gap === Infinity) limit = track.lap;
    const moved = sample.speed * elapsed;
    const metres = Math.min(moved, limit);
    const at = from + metres * direction;
    return { at: track.closed ? modulo(at, track.lap) : at, direction, speed: sample.speed,
        overdue: sample.speed > 0 ? Math.max(0, moved - limit) / sample.speed : elapsed };
}

/**
 * Moves a rider's drawn place smoothly when a new sample corrects the estimate: the difference fades out over a few
 * seconds, slowly enough that the rider never rolls backwards. A large jump (over a quarter lap) is taken at once.
 * `view` is the rider's drawing state, changed in place; returns the metres from the lap line to draw at.
 */
export function smooth(view, track, sample, target, nowMs) {
    const wrap = value => track.closed ? modulo(value, track.lap) : Math.min(Math.max(value, 0), track.lap);
    const key = `${sample.id}/${sample.end}`;
    if (view.key !== key) {
        let offset = 0;
        if (view.track === track.id && view.at !== undefined) {
            offset = view.at - target.at;
            if (track.closed) offset = modulo(offset + track.lap / 2, track.lap) - track.lap / 2;
            if (Math.abs(offset) > track.lap / 4) offset = 0;
        }
        view.key = key;
        view.track = track.id;
        view.offset = offset;
        view.since = nowMs;
        view.fade = Math.max(1000, 2000 * Math.abs(offset) / Math.max(target.speed, 1));
    }
    const left = Math.max(0, 1 - (nowMs - view.since) / view.fade);
    view.at = wrap(target.at + view.offset * left);
    return view.at;
}

/** Lengths along a drawn track, so `pointAt` can find a place on it. `xy` holds x and y in turn. */
export function measure(track) {
    const count = track.xy.length / 2;
    const edges = track.closed ? count : count - 1;
    const along = [0];
    for (let i = 0; i < edges; i++) {
        const j = (i + 1) % count;
        along.push(along[i] + Math.hypot(track.xy[2 * j] - track.xy[2 * i], track.xy[2 * j + 1] - track.xy[2 * i + 1]));
    }
    return { ...track, along };
}

/** The drawing coordinates `at` metres from the lap line, and the unit vector pointing out of the track there. */
export function pointAt(track, at) {
    const { xy, along } = track;
    const count = xy.length / 2;
    const target = Math.min(Math.max(at / track.lap, 0), 1) * along[along.length - 1];
    let low = 0, high = along.length - 2;
    while (low < high) {
        const middle = (low + high) >> 1;
        if (along[middle + 1] < target) low = middle + 1; else high = middle;
    }
    const next = (low + 1) % count;
    const edge = along[low + 1] - along[low] || 1;
    const t = (target - along[low]) / edge;
    const dx = xy[2 * next] - xy[2 * low], dy = xy[2 * next + 1] - xy[2 * low + 1];
    const x = xy[2 * low] + dx * t, y = xy[2 * low + 1] + dy * t;
    let nx = dy / edge, ny = -dx / edge;
    const [cx, cy] = track.centre;
    if ((x - cx) * nx + (y - cy) * ny < 0) { nx = -nx; ny = -ny; }
    return { x, y, nx, ny };
}

/** "Kari Nordmann" → "KN". */
export function initials(name) {
    const words = name.trim().split(/\s+/).filter(Boolean);
    const letters = words.length > 1 ? [words[0], words[words.length - 1]] : words;
    return letters.map(word => Array.from(word)[0].toUpperCase()).join("");
}

/** A colour number that stays the rider's own through the session. */
export function colourOf(sessionId) {
    let hash = 0;
    for (const letter of sessionId) hash = (hash * 31 + letter.charCodeAt(0)) >>> 0;
    return hash % Colours;
}

const overlaps = (a, b) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;

const widthOf = (text, size) => Array.from(text).length * size * 0.52 + 6;

/**
 * Where a name, with any `values` on a line below it, fits beside its dot: outside the track, else inside, else (null)
 * nowhere without covering another. x and y are the middle of both lines together. The values stay on the
 * `preferred` side, where the name is, so that they never make it change sides.
 */
export function placeName(place, name, taken, bounds, preferred = 1, values = "") {
    const w = Math.max(widthOf(name, NameSize), values ? widthOf(values, ValuesSize) : 0);
    const h = NameSize * 1.1 + (values ? ValuesSize * 1.2 : 0);
    let dx = place.nx * (w / 2 + DotRadius + 6), dy = place.ny * (h / 2 + DotRadius + 4);
    // Diagonally off the dot, a corner of the name would lie over it: move out until it is clear one way. A unit more
    // than touching, or rounding would decide from frame to frame whether they overlap.
    const clear = Math.max(1, Math.min((w / 2 + DotRadius + 1) / Math.abs(dx), (h / 2 + DotRadius + 1) / Math.abs(dy)));
    dx *= clear;
    dy *= clear;
    for (const side of values ? [preferred] : [preferred, -preferred]) {
        const x = place.x + side * dx, y = place.y + side * dy;
        const box = { x: x - w / 2, y: y - h / 2, w, h };
        if (box.x >= 0 && box.y >= 0 && box.x + w <= bounds.w && box.y + h <= bounds.h && !taken.some(other => overlaps(box, other)))
            return { x, y, box, side };
    }
    return null;
}

/** Whether to show values that fit now: they give way at once, and come back when they have fitted for a while. */
export function steady(view, fits, nowMs) {
    if (!fits) view.fitsSince = null;
    else view.fitsSince ??= nowMs;
    return view.steady = fits && nowMs - view.fitsSince >= SettleMs;
}

const svg = (name, attributes, parent) => {
    const node = document.createElementNS(SvgNamespace, name);
    for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, value);
    parent?.appendChild(node);
    return node;
};

/** Draws the riders into one [data-track-map] element. Rebuilt when display.js swaps a new frame in. */
function createDrawing(element) {
    const data = JSON.parse(element.dataset.track);
    const format = element.dataset.values ? JSON.parse(element.dataset.values) : null;
    const layer = element.querySelector("[data-track-riders]");
    const status = element.querySelector("[data-track-status]");
    const count = element.querySelector("[data-track-count]");
    const nodes = new Map();
    const show = (node, text) => {
        if (!node) return;
        if (node.textContent !== text) node.textContent = text;
        node.hidden = text === "";
    };
    return {
        tracks: data.tracks.map(measure),
        format,
        draw(riders, onTrack, state) {
            show(status, state ? element.dataset[state] ?? "" : "");
            show(count, state ? "" : (element.dataset.count ?? "{0}").replace("{0}", onTrack));
            const seen = new Set(riders.map(rider => rider.id));
            for (const [id, node] of nodes) if (!seen.has(id)) { node.group.remove(); nodes.delete(id); }
            const dots = riders.map(({ place }) => ({ x: place.x - DotRadius, y: place.y - DotRadius, w: 2 * DotRadius, h: 2 * DotRadius }));
            const taken = [...data.labels.map(([x, y, w, h]) => ({ x, y, w, h })), ...dots];
            for (const rider of riders) {
                let node = nodes.get(rider.id);
                if (!node) {
                    const group = svg("g", { class: `vt-display-track-rider vt-display-track-rider-${colourOf(rider.id)}` }, layer);
                    const dot = svg("g", {}, group);
                    svg("circle", { r: DotRadius }, dot);
                    node = { group, dot, letters: svg("text", { class: "vt-display-track-initials", dy: "0.36em" }, dot),
                        name: svg("text", { class: "vt-display-track-name", dy: "0.36em" }, group),
                        values: format && svg("text", { class: "vt-display-track-values", dy: "0.36em" }, group) };
                    nodes.set(rider.id, node);
                }
                const { x, y } = rider.place;
                node.dot.setAttribute("transform", `translate(${x.toFixed(1)} ${y.toFixed(1)})`);
                node.group.classList.toggle("vt-display-track-rider-late", rider.late);
                if (node.text !== rider.name) {
                    node.text = rider.name;
                    node.letters.textContent = initials(rider.name);
                    node.name.textContent = rider.name;
                }
                node.spot = placeName(rider.place, rider.name, taken, data, rider.view.side ?? 1);
                if (node.spot) taken.push(node.spot.box);
            }
            // Names first, for everyone they fit for; then the values where there is still room for both lines. Those that
            // show keep their room before others get any.
            for (const rider of [...riders].sort((a, b) => (b.view.steady ?? false) - (a.view.steady ?? false))) {
                const node = nodes.get(rider.id);
                let { spot } = node;
                const room = spot && rider.values
                    ? placeName(rider.place, rider.name, taken.filter(box => box !== spot.box), data, spot.side, rider.values) : null;
                const full = steady(rider.view, room !== null, performance.now()) ? room : null;
                if (full) {
                    taken[taken.indexOf(spot.box)] = full.box;
                    spot = full;
                }
                node.name.classList.toggle("vt-display-track-name-hidden", !spot);
                node.values?.classList.toggle("vt-display-track-name-hidden", !full);
                if (!spot) continue;
                rider.view.side = spot.side;
                node.name.setAttribute("x", spot.x.toFixed(1));
                node.name.setAttribute("y", (spot.box.y + NameSize * 0.55).toFixed(1));
                if (!full) continue;
                if (node.valuesText !== rider.values) node.values.textContent = node.valuesText = rider.values;
                node.values.setAttribute("x", full.x.toFixed(1));
                node.values.setAttribute("y", (full.box.y + full.box.h - ValuesSize * 0.6).toFixed(1));
            }
        }
    };
}

/** The riders to draw on these tracks at `nowMs` (server time), longest on track first so names keep their places. */
export function locate(state, views, tracks, nowMs, format = null) {
    const placed = [];
    for (const [id, rider] of state.riders) {
        const sample = latestSample(rider);
        const track = sample && trackOf(tracks, sample);
        const target = track && estimate(track, sample, nowMs);
        if (!target || target.overdue > HideSeconds) { views.delete(id); continue; }
        if (!views.has(id)) views.set(id, {});
        const view = views.get(id);
        placed.push({ id, name: rider.name, values: valuesOf(rider, format, nowMs), view, late: target.overdue > 0, place: pointAt(track, smooth(view, track, sample, target, nowMs)) });
    }
    for (const id of views.keys()) if (!state.riders.has(id)) views.delete(id);
    return placed;
}

/**
 * Follows one facility's live stream until stop(), opening it again when it ends. `now()` is the server's clock and
 * `connection()` one of waiting, live, lost or off (the facility shows no live times). An info screen passes itself as
 * `screen` ({ slug, key }); without one the stream needs the signed-in user's cookie.
 */
export function connect(facilityId, { screen = null, fetch: fetchImpl = globalThis.fetch.bind(globalThis), clock = () => performance.now(),
    setTimer = setTimeout, clearTimer = clearTimeout } = {}) {
    const url = `/bff/facilities/${encodeURIComponent(facilityId)}/live` +
        (screen ? `?screen=${encodeURIComponent(screen.slug)}${screen.key ? `&k=${encodeURIComponent(screen.key)}` : ""}` : "");
    const state = createState();
    // The server's clock minus ours: the riders' times are the server's, and a TV's clock may be minutes off.
    let offset = 0;
    let connection = "waiting";
    let failures = 0;
    let stopped = false;
    let controller = null;
    let retry = null;

    const receive = ({ type, data }) => {
        const value = JSON.parse(data);
        if (type === "snapshot") {
            offset = Date.parse(value.asOfUtc) - clock();
            connection = "live";
            failures = 0;
        }
        state.apply(type, value);
    };

    /** Follows the stream until it ends. Returns whether the facility shows no live times. */
    const follow = async () => {
        const own = controller = typeof AbortController === "function" ? new AbortController() : null;
        let silence = null;
        const heard = () => {
            if (silence !== null) clearTimer(silence);
            silence = setTimer(() => own?.abort(), SilenceMs);
        };
        heard();
        try {
            const response = await fetchImpl(url, { cache: "no-store", credentials: screen ? "omit" : "same-origin", signal: own?.signal,
                headers: { Accept: "text/event-stream" } });
            if (response.status === 402 || response.status === 403) return true;
            if (response.status !== 200 || !response.body) throw new Error(`live ${response.status}`);
            const reader = response.body.getReader();
            const decoder = new TextDecoder();
            let buffer = "";
            for (;;) {
                const { done, value } = await reader.read();
                if (done || stopped) return false;
                heard();
                const parsed = parseEvents(buffer + decoder.decode(value, { stream: true }));
                buffer = parsed.rest;
                parsed.events.forEach(receive);
            }
        } finally {
            clearTimer(silence);
            // Whatever ended it, an error included: no stream may stay open beside the next one.
            own?.abort();
        }
    };

    const run = async () => {
        let off = false;
        try { off = await follow(); } catch { /* interrupted: opened again below */ }
        if (stopped) return;
        // A stream that ends in between is opened again at once; the riders ride on meanwhile.
        if (off) { state.riders.clear(); connection = "off"; }
        else if (connection !== "live" || failures > 0) connection = "lost";
        const delay = off ? MaximumRetryMs : Math.min(1000 * 2 ** Math.min(failures, 10), MaximumRetryMs);
        failures++;
        retry = setTimer(run, delay);
    };

    run();
    return {
        riders: state.riders, state, now: () => clock() + offset, connection: () => connection, failures: () => failures,
        stop() {
            stopped = true;
            if (retry !== null) clearTimer(retry);
            controller?.abort();
        }
    };
}

export function start(root, { clock = () => performance.now(), nextFrame = requestAnimationFrame, drawingOf = createDrawing, ...options } = {}) {
    const feed = connect(root.dataset.liveFacility, { clock, screen: { slug: root.dataset.slug, key: root.dataset.key }, ...options });
    // The riders' drawing state per track map, in page order: it outlives the frames that display.js swaps in.
    const views = [];
    const drawings = new WeakMap();
    let lastDrawn = -Infinity;

    const draw = () => {
        nextFrame(draw);
        const at = clock();
        const elements = root.querySelectorAll("[data-track-map]");
        const fresh = [...elements].some(element => !drawings.has(element));
        // A frame that was just swapped in is drawn before it shows; otherwise 30 times a second.
        if (!fresh && at - lastDrawn < FrameMs) return;
        lastDrawn = at;
        for (const [index, element] of [...elements].entries()) {
            if (!drawings.has(element)) drawings.set(element, drawingOf(element));
            const drawing = drawings.get(element);
            const placed = locate(feed.state, views[index] ??= new Map(), drawing.tracks, feed.now(), drawing.format);
            const message = feed.connection() !== "live" ? feed.connection() : feed.riders.size === 0 ? "nobody" : null;
            drawing.draw(placed, feed.riders.size, message);
        }
    };

    draw();
    return feed;
}

if (typeof document !== "undefined") {
    const root = document.getElementById("vt-display-screen");
    if (root?.dataset.liveFacility) start(root);
}
