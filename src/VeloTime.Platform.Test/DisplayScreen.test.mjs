import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
// Pure parts of the info-screen driver: backoff, rotation timing, nightly reload and clock formatting.
const source = await readFile(new URL("../Ui.Tokens/wwwroot/display.js", import.meta.url), "utf8");
const display = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);

test("backoff starts at the refresh interval, doubles per failure and caps at 60 s", () => {
    assert.equal(display.backoffDelay(0, 10), 10_000);
    assert.equal(display.backoffDelay(1, 10), 10_000);
    assert.equal(display.backoffDelay(2, 10), 20_000);
    assert.equal(display.backoffDelay(3, 10), 40_000);
    assert.equal(display.backoffDelay(4, 10), 60_000);
    assert.equal(display.backoffDelay(50, 5), 60_000);
    assert.equal(display.backoffDelay(0, 120), 60_000);
    assert.equal(display.backoffDelay(0, undefined), 10_000);
});

test("rotation wraps and uses each page's duration", () => {
    assert.equal(display.nextPage(0, 3), 1);
    assert.equal(display.nextPage(2, 3), 0);
    assert.equal(display.nextPage(0, 1), 0);
    assert.equal(display.nextPage(0, 0), 0);
    assert.equal(display.pageDuration([12, 30], 1), 30_000);
    assert.equal(display.pageDuration([12], 4), display.DefaultPageSeconds * 1000);
    assert.equal(display.pageDuration([0], 0), display.DefaultPageSeconds * 1000);
});

test("nightly reload happens once during 03:00 in the display zone", () => {
    const zone = "Europe/Oslo";
    const loaded = new Date("2026-11-28T12:00:00Z");
    assert.equal(display.shouldNightlyReload(new Date("2026-11-29T01:59:59Z"), loaded, zone), false); // 02:59 Oslo
    assert.equal(display.shouldNightlyReload(new Date("2026-11-29T02:00:00Z"), loaded, zone), true); // 03:00 Oslo
    // Reloaded at 03:00: no second reload that night, but the next night again.
    const reloaded = new Date("2026-11-29T02:00:05Z");
    assert.equal(display.shouldNightlyReload(new Date("2026-11-29T02:30:00Z"), reloaded, zone), false);
    assert.equal(display.shouldNightlyReload(new Date("2026-11-30T02:10:00Z"), reloaded, zone), true);
    // 03:00 UTC is 04:00 in Oslo in winter.
    assert.equal(display.shouldNightlyReload(new Date("2026-11-29T03:00:00Z"), loaded, zone), false);
    assert.equal(display.shouldNightlyReload(new Date("2026-11-29T03:00:00Z"), loaded, "UTC"), true);
});

test("facility notice turns follow the wall clock and leave other animations alone", () => {
    const turn = { animationName: "vt-display-notice-turn-3", currentTime: 0 };
    const pair = { animationName: "vt-display-notice-turn-2", currentTime: 0 };
    const other = { animationName: "vt-fade", currentTime: 5 };
    display.alignNoticeTurns({ getAnimations: () => [turn, pair, other] }, 100_000);
    assert.equal(turn.currentTime, 100_000 % 24_000);
    assert.equal(pair.currentTime, 100_000 % 16_000);
    assert.equal(other.currentTime, 5);
    display.alignNoticeTurns({}, 1); // browsers without getAnimations keep the CSS turns as they are
});

test("clock and version helpers", () => {
    assert.equal(display.formatClock(new Date("2026-07-01T10:05:09Z"), "Europe/Oslo"), "12:05");
    assert.equal(display.formatClock(new Date("2026-07-01T22:05:09Z"), "Europe/Oslo", true), "00:05:09");
    assert.equal(display.formatClock(new Date("2026-07-01T10:05:09Z"), "Not/AZone", true), "10:05:09");
    assert.equal(display.versionChanged("3", "4"), true);
    assert.equal(display.versionChanged("3", "3"), false);
    assert.equal(display.versionChanged("3", null), false);
});

// start(): the poll, rotation and reload loop over a fake root, fetch, clock and timers.

function frame(root, html) {
    return { outerHTML: html, dataset: { page: /data-page="(\d+)"/.exec(html)?.[1] ?? "0" }, replaceWith(next) { root.frame = next; } };
}

const pageHtml = index => `<div data-display-frame data-page="${index}">page ${index}</div>`;

function response(status, { headers = {}, body = "" } = {}) {
    const lower = Object.fromEntries(Object.entries(headers).map(([key, value]) => [key.toLowerCase(), value]));
    return {
        status,
        headers: { get: name => lower[name.toLowerCase()] ?? null },
        text: async () => body,
        json: async () => JSON.parse(body)
    };
}

const notFoundProblem = () => response(404, {
    headers: { "Content-Type": "application/problem+json" },
    body: JSON.stringify({ status: 404, code: "displays.not_found" })
});
const frameOk = (index, { version = "3", etag = `"t${index}"` } = {}) =>
    response(200, { headers: { "X-Display-Version": version, ETag: etag }, body: pageHtml(index) });

/** A screen at 2026-11-29 12:00 UTC with fake timers; `routes` answers fetches by URL. */
function screen({ pages = [12, 12], key, routes, startAt = "2026-11-29T12:00:00Z" } = {}) {
    let clock = Date.parse(startAt);
    let nextId = 1;
    const timers = new Map();
    const tickers = [];
    const requests = [];
    const reloads = [];
    const offline = { hidden: true, textContent: "", dataset: { format: "Offline since {0}" } };
    const updated = { textContent: "" };
    const clockLabel = { textContent: "" };
    const root = {
        dataset: { slug: "sample", version: "3", timeZone: "UTC", refreshSeconds: "10", pages: JSON.stringify(pages), frameEtag: "\"t0\"" },
        frame: null,
        querySelector: selector => selector === "[data-display-frame]" ? root.frame : null,
        querySelectorAll: selector => ({
            "[data-display-offline]": [offline], "[data-display-updated]": [updated], "[data-display-clock]": [clockLabel]
        })[selector] ?? []
    };
    if (key) root.dataset.key = key;
    root.frame = frame(root, pageHtml(0));
    const fetch = (url, init) => {
        requests.push({ url, init });
        try { return Promise.resolve(routes(url, init, requests.length)); } catch (error) { return Promise.reject(error); }
    };
    const flush = async () => { for (let i = 0; i < 20; i++) await new Promise(resolve => setImmediate(resolve)); };
    const handle = display.start(root, {
        fetch, now: () => new Date(clock), reload: () => reloads.push(clock), createFrame: html => frame(root, html),
        setTimer: (fn, ms) => { const id = nextId++; timers.set(id, { fn, due: clock + ms }); return id; },
        clearTimer: id => { timers.delete(id); },
        setTicker: fn => { tickers.push(fn); return 0; }
    });
    return {
        root, offline, requests, reloads, handle, flush,
        frameUrls: () => requests.map(request => request.url).filter(url => url.includes("/frame")),
        page: () => root.frame.dataset.page,
        at: () => clock,
        set: async iso => { clock = Date.parse(iso); },
        tick: async () => { tickers.forEach(fn => fn()); await flush(); },
        /** Runs every timer due within `ms`, in order, letting each callback's promises settle. */
        advance: async ms => {
            const target = clock + ms;
            for (;;) {
                let id = null;
                for (const [key, timer] of timers) if (timer.due <= target && (id === null || timer.due < timers.get(id).due)) id = key;
                if (id === null) break;
                const timer = timers.get(id);
                timers.delete(id);
                clock = timer.due;
                timer.fn();
                await flush();
            }
            clock = target;
        }
    };
}

test("start: a foreign 404 on a frame is an outage, not a reload", async () => {
    const env = screen({ pages: [10], routes: url => url.includes("/frame") ? response(404, { headers: { "Content-Type": "text/html" }, body: "default backend" }) : assert.fail(url) });
    await env.advance(10_000);
    assert.deepEqual(env.reloads, []);
    assert.equal(env.offline.hidden, false);
    assert.equal(env.offline.textContent, "Offline since 12:00");
    assert.equal(env.handle.state().failures, 1);
    assert.ok(env.requests.every(request => request.url.includes("/frame")), "no probe of the screen document");
    // A 404 problem with another code is not ours either.
    const other = screen({ pages: [10], routes: () => response(404, { headers: { "Content-Type": "application/problem+json" }, body: "{\"code\":\"other\"}" }) });
    await other.advance(10_000);
    assert.deepEqual(other.reloads, []);
    assert.equal(other.handle.state().failures, 1);
});

test("start: displays.not_found reloads only after the screen document answers with the VeloTime marker", async () => {
    let probe = () => response(404, { headers: { "X-VeloTime-Display": "1" } });
    const env = screen({ pages: [10], routes: url => url === "/d/sample" ? probe() : notFoundProblem() });
    await env.advance(10_000);
    assert.equal(env.reloads.length, 1);
    const probeRequest = env.requests.find(request => request.url === "/d/sample");
    assert.equal(probeRequest.init.credentials, "omit");
    assert.ok(probeRequest.init.signal, "the probe has a timeout");

    // Probe answers without the marker (a proxy's 404), with a 502, or not at all: keep the content, retry later.
    for (const failing of [() => response(404), () => response(502), () => { throw new TypeError("network"); }]) {
        probe = failing;
        const kept = screen({ pages: [10], routes: url => url === "/d/sample" ? probe() : notFoundProblem() });
        await kept.advance(10_000);
        assert.deepEqual(kept.reloads, []);
        assert.equal(kept.page(), "0");
        assert.equal(kept.offline.hidden, false);
        assert.equal(kept.handle.state().reloading, false);
        // The next (backed-off) poll tries again and reloads once VeloTime answers.
        probe = () => response(200);
        await kept.advance(10_000);
        assert.equal(kept.reloads.length, 1);
    }
});

test("start: facility.subscription_inactive reloads onto the inactive page, which answers 402 with the marker", async () => {
    const inactive = () => response(402, {
        headers: { "Content-Type": "application/problem+json" },
        body: JSON.stringify({ status: 402, code: "facility.subscription_inactive" })
    });
    const env = screen({ pages: [10], routes: url => url === "/d/sample" ? response(402, { headers: { "X-VeloTime-Display": "1" } }) : inactive() });
    await env.advance(10_000);
    assert.equal(env.reloads.length, 1);

    // A 402 with another code, or a probe 402 without the marker, is not ours.
    const other = screen({ pages: [10], routes: () => response(402, { headers: { "Content-Type": "application/problem+json" }, body: "{\"code\":\"displays.not_found\"}" }) });
    await other.advance(10_000);
    assert.deepEqual(other.reloads, []);
    assert.equal(other.handle.state().failures, 1);
    const proxy = screen({ pages: [10], routes: url => url === "/d/sample" ? response(402) : inactive() });
    await proxy.advance(10_000);
    assert.deepEqual(proxy.reloads, []);
});

test("start: displays.restricted reloads onto the refusal page, and the key of a secret link goes with every request", async () => {
    const restricted = () => response(403, { headers: { "Content-Type": "application/problem+json" }, body: JSON.stringify({ code: "displays.restricted" }) });
    const env = screen({ pages: [10], key: "abcdefghjk", routes: url => url.startsWith("/d/") ? response(403, { headers: { "X-VeloTime-Display": "1" } }) : restricted() });
    await env.advance(10_000);
    assert.equal(env.reloads.length, 1);
    assert.deepEqual(env.requests.map(request => request.url), ["/bff/displays/sample/frame?page=0&k=abcdefghjk", "/d/sample?k=abcdefghjk"]);

    // A firewall's own 403 is an outage.
    const firewall = screen({ pages: [10], routes: () => response(403) });
    await firewall.advance(10_000);
    assert.deepEqual(firewall.reloads, []);
    assert.equal(firewall.handle.state().failures, 1);
});

test("start: a new display version reloads once the screen document answers 200", async () => {
    let probeStatus = 503;
    const env = screen({ pages: [10], routes: url => url === "/d/sample"
        ? response(probeStatus) : frameOk(0, { version: "4", etag: "\"t0b\"" }) });
    await env.advance(10_000);
    assert.deepEqual(env.reloads, [], "503 without the marker: no reload");
    assert.equal(env.page(), "0");
    assert.equal(env.offline.hidden, false);
    probeStatus = 200;
    await env.advance(10_000);
    assert.equal(env.reloads.length, 1);
    // Nothing more is requested while the reload is underway.
    const count = env.requests.length;
    await env.advance(60_000);
    assert.equal(env.requests.length, count);
});

test("start: an outage shows offline since, backs off and clears on recovery", async () => {
    let down = true;
    const env = screen({ pages: [10], routes: url => {
        if (down) return response(503, { headers: { "Content-Type": "application/problem+json" }, body: "{\"code\":\"displays.dependency_unavailable\"}" });
        return url.includes("If-None-Match") ? assert.fail() : frameOk(0, { etag: "\"t0c\"" });
    } });
    await env.advance(10_000);
    assert.equal(env.offline.hidden, false);
    assert.equal(env.offline.textContent, "Offline since 12:00");
    await env.advance(10_000); // second failure at +20 s; the next poll waits 20 s
    assert.equal(env.handle.state().failures, 2);
    await env.advance(19_000);
    assert.equal(env.frameUrls().length, 2);
    down = false;
    await env.advance(1_000);
    assert.equal(env.frameUrls().length, 3);
    assert.equal(env.offline.hidden, true);
    assert.equal(env.offline.textContent, "");
    assert.equal(env.handle.state().failures, 0);
    assert.equal(env.handle.state().offlineSince, null);
    assert.deepEqual(env.reloads, []);
});

test("start: a page change answered 304 shows the cached frame", async () => {
    const env = screen({ pages: [12, 12], routes: (url, init) => {
        const index = Number(/page=(\d+)/.exec(url)[1]);
        return init.headers["If-None-Match"] === `"t${index}"` ? response(304, { headers: { ETag: `"t${index}"` } }) : frameOk(index);
    } });
    await env.advance(12_000); // poll at 10 s: 304 for page 0; rotation at 12 s fetches page 1
    assert.equal(env.page(), "1");
    await env.advance(12_000); // back to page 0: the screen's initial frame tag answers 304
    assert.equal(env.page(), "0");
    const last = env.requests.at(-1);
    assert.match(last.url, /page=0$/);
    assert.equal(last.init.headers["If-None-Match"], "\"t0\"");
    assert.equal(env.handle.state().failures, 0);
});

test("start: a request that hangs is aborted after 10 s and counts as offline", async () => {
    const env = screen({ pages: [10], routes: (url, init) => new Promise((_, reject) =>
        init.signal.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError")))) });
    await env.advance(10_000);
    assert.equal(env.handle.state().inFlight, true);
    assert.equal(env.offline.hidden, true);
    await env.advance(display.RequestTimeoutMs);
    assert.equal(env.requests[0].init.signal.aborted, true);
    assert.equal(env.handle.state().inFlight, false);
    assert.equal(env.offline.hidden, false);
    assert.equal(env.handle.state().failures, 1);
});

test("start: while offline, rotation uses cached frames and only the backed-off poll fetches", async () => {
    let down = false;
    const env = screen({ pages: [5, 5, 5], routes: url => down ? response(502) : frameOk(Number(/page=(\d+)/.exec(url)[1])) });
    await env.advance(5_000); // rotation to page 1 fetches it
    assert.equal(env.page(), "1");
    down = true;
    await env.advance(5_000); // page 2 fails: offline, keeps page 1
    assert.equal(env.page(), "1");
    assert.equal(env.handle.state().failures, 1);
    const fetched = env.frameUrls().length;
    await env.advance(5_000); // rotation to page 0 while offline: cached frame, no fetch
    assert.equal(env.page(), "0");
    assert.equal(env.frameUrls().length, fetched);
    await env.advance(5_000); // page 1 from cache; the poll (10 s after the failure) fetches once
    assert.equal(env.page(), "1");
    assert.equal(env.frameUrls().length, fetched + 1);
    assert.equal(env.handle.state().failures, 2);
});

test("start: one request at a time when rotation meets a slow poll", async () => {
    let release;
    let active = 0;
    let peak = 0;
    const env = screen({ pages: [11, 11], routes: url => {
        active++;
        peak = Math.max(peak, active);
        const index = Number(/page=(\d+)/.exec(url)[1]);
        return new Promise(resolve => { release = () => { active--; resolve(frameOk(index, { etag: `"s${index}"` })); }; });
    } });
    await env.advance(11_000); // poll at 10 s in flight; rotation at 11 s waits for it
    assert.equal(peak, 1);
    assert.equal(env.frameUrls().length, 1);
    release();
    await env.flush();
    assert.equal(env.frameUrls().length, 2);
    assert.match(env.frameUrls()[1], /page=1$/);
    release();
    await env.flush();
    assert.equal(peak, 1);
    assert.equal(env.page(), "1");
});

test("start: the nightly reload also waits for the screen document", async () => {
    let probe = () => response(502);
    const env = screen({ pages: [10], startAt: "2026-11-29T02:59:59Z", routes: url => url === "/d/sample" ? probe() : frameOk(0) });
    await env.set("2026-11-29T03:00:00Z");
    await env.tick();
    assert.deepEqual(env.reloads, []);
    assert.equal(env.offline.hidden, false);
    await env.tick();
    assert.equal(env.requests.filter(request => request.url === "/d/sample").length, 1, "no probe per second while offline");
    probe = () => response(200);
    await env.advance(10_000); // a good poll clears offline; the next tick reloads
    await env.tick();
    assert.equal(env.reloads.length, 1);
});
