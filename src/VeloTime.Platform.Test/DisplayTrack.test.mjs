import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
// The live track map on info screens: stream parsing, where riders are between loops, and the connection loop.
const source = await readFile(new URL("../Ui.Tokens/wwwroot/display-track.js", import.meta.url), "utf8");
const track = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);

const T0 = Date.parse("2026-12-23T18:00:00Z");
// 250 m: finish at 0, an untimed line at 125, the 200 m loop at 200. Drawn as a 100 x 25 box from its top left corner.
const oval = { id: "oval", closed: true, lap: 250, xy: [0, 0, 100, 0, 100, 25, 0, 25], centre: [50, 12.5],
    points: [{ id: "finish", at: 0, timed: true }, { id: "pursuit", at: 125, timed: false }, { id: "sprint", at: 200, timed: true }] };
const road = { id: "road", closed: false, lap: 1000, xy: [0, 0, 100, 0], centre: [50, 0],
    points: [{ id: "a", at: 0, timed: true }, { id: "b", at: 600, timed: true }, { id: "c", at: 1000, timed: true }] };
const sample = (pointEnd, speed = 10, extra = {}) => ({ id: "s1", pointStart: "finish", pointEnd, end: T0, speed, layout: "oval", ...extra });
const near = (actual, expected, slack = 1e-6) => assert.ok(Math.abs(actual - expected) <= slack, `${actual} is not ${expected}`);

test("events are split at blank lines and the unfinished rest is kept", () => {
    const { events, rest } = track.parseEvents("event: rider\r\ndata: {\"a\":1}\r\n\r\n: comment\n\nevent: left\ndata: {}\n\nevent: sam");
    assert.deepEqual(events, [{ type: "rider", data: "{\"a\":1}" }, { type: "left", data: "{}" }]);
    assert.equal(rest, "event: sam");
    assert.equal(track.seconds("00:02:00"), 120);
    assert.equal(track.seconds("1.01:00:00.5"), 90_000.5);
});

test("a rider moves on from their last loop at that sample's speed", () => {
    near(track.estimate(oval, sample("finish"), T0 + 5000).at, 50);
    // Round past the lap line.
    near(track.estimate(oval, sample("sprint"), T0 + 7000).at, 20);
    assert.equal(track.estimate(oval, sample("elsewhere"), T0), null);
});

test("a rider overdue at the next loop waits just past it", () => {
    // 200 m to the next timed loop (the untimed line does not count) and 4 s of grace at 10 m/s.
    const late = track.estimate(oval, sample("finish"), T0 + 30_000);
    near(late.at, 240);
    near(late.overdue, 6);
    assert.equal(track.estimate(oval, sample("finish"), T0 + 23_000).overdue, 0);
});

test("a track with one loop allows a whole lap", () => {
    const single = { ...oval, points: [{ id: "finish", at: 0, timed: true }] };
    near(track.estimate(single, sample("finish"), T0 + 24_000).at, 240);
    assert.equal(track.estimate(single, sample("finish"), T0 + 24_000).overdue, 0);
});

test("an open course stops at its ends and can be ridden back", () => {
    near(track.estimate(road, { ...sample("b"), pointStart: "a" }, T0 + 10_000).at, 700);
    near(track.estimate(road, { ...sample("b"), pointStart: "a" }, T0 + 60_000).at, 1000);
    near(track.estimate(road, { ...sample("b"), pointStart: "c" }, T0 + 10_000).at, 500);
    near(track.estimate(road, { ...sample("a"), pointStart: "b" }, T0 + 10_000).at, 0);
});

test("a correction fades out without the rider rolling backwards", () => {
    const view = {};
    const first = sample("finish");
    near(track.smooth(view, oval, first, track.estimate(oval, first, T0 + 19_000), T0 + 19_000), 190);
    // The 200 m loop came a second later than estimated: 10 m behind the drawn place.
    const next = { ...sample("sprint"), id: "s2", end: T0 + 21_000 };
    let previous = track.smooth(view, oval, first, track.estimate(oval, first, T0 + 21_000), T0 + 21_000);
    near(previous, 210);
    for (let now = T0 + 21_000; now <= T0 + 24_000; now += 100) {
        const at = track.smooth(view, oval, next, track.estimate(oval, next, now), now);
        assert.ok(at >= previous - 1e-6, `rolled back at ${now - T0}`);
        previous = at;
    }
    near(previous, 230);
});

test("a large jump is taken at once", () => {
    const view = { key: "x", track: "oval", at: 20 };
    near(track.smooth(view, oval, sample("sprint"), track.estimate(oval, sample("sprint"), T0), T0), 200);
});

test("places follow the drawing, with the name side pointing out", () => {
    const drawn = track.measure(oval);
    assert.deepEqual(track.pointAt(drawn, 50), { x: 50, y: 0, nx: 0, ny: -1 });
    const right = track.pointAt(drawn, 112.5);
    assert.deepEqual([right.x, right.y, right.nx], [100, 12.5, 1]);
    const last = track.pointAt(drawn, 250);
    near(last.x, 0); near(last.y, 0);
});

test("names go outside, then inside, then give way", () => {
    const bounds = { w: 1000, h: 500 };
    const place = { x: 500, y: 100, nx: 0, ny: -1 };
    const outside = track.placeName(place, "Kari", [], bounds);
    assert.ok(outside.y < 100);
    const inside = track.placeName(place, "Kari", [outside.box], bounds);
    assert.ok(inside.y > 100);
    assert.equal(track.placeName(place, "Kari", [outside.box, inside.box], bounds), null);
    // All the way round, a name clears its own dot (radius 17).
    for (let degrees = 0; degrees < 360; degrees++) {
        const nx = Math.cos(degrees * Math.PI / 180), ny = Math.sin(degrees * Math.PI / 180);
        for (const values of ["", "47,5 · 15,151 · 16"])
            assert.equal(track.placeName({ x: 500, y: 250, nx, ny }, "Henrik Larsen", [{ x: 483, y: 233, w: 34, h: 34 }], bounds, 1, values)?.side, 1, `${degrees}`);
    }
    assert.equal(track.initials("Kari Anne Nordmann"), "KN");
    assert.equal(track.initials(" kari "), "K");
    assert.equal(track.initials(""), "");
});

const live = (id, session, end, point = "finish") => ({ id, sessionId: session, coursePointStartId: "sprint", coursePointEndId: point,
    timeEnd: new Date(end).toISOString(), speed: 10, courseLayoutId: "oval" });
const snapshot = (riders, samples, asOf = T0) => ({ asOfUtc: new Date(asOf).toISOString(), window: "00:02:00",
    riders: riders.map(id => ({ sessionId: id, profileName: `Rider ${id}` })), samples });

test("the state follows the stream and falls back when a sample is revised", () => {
    const state = track.createState();
    state.apply("snapshot", snapshot(["a", "b"], [live("1", "a", T0 - 20_000), live("2", "a", T0 - 5000, "sprint"), live("3", "b", T0)]));
    assert.equal(track.latestSample(state.riders.get("a")).id, "2");
    state.apply("revised", { removedSampleIds: ["2"], removedEntryIds: [] });
    assert.equal(track.latestSample(state.riders.get("a")).id, "1");
    state.apply("left", { sessionId: "b" });
    state.apply("sample", live("4", "b", T0));
    assert.deepEqual([...state.riders.keys()], ["a"]);
    state.apply("rider", { sessionId: "c", profileName: "Cy" });
    assert.equal(track.latestSample(state.riders.get("c")), null);
    state.apply("entry", {});
    state.apply("heartbeat", {});
    state.apply("snapshot", snapshot([], []));
    assert.equal(state.riders.size, 0);
});

test("riders without a place are left out, and hidden half a minute after they were due", () => {
    const state = track.createState();
    state.apply("snapshot", snapshot(["a", "b"], [live("1", "a", T0)]));
    const views = new Map(), tracks = [track.measure(oval)];
    assert.deepEqual(track.locate(state, views, tracks, T0 + 5000).map(r => [r.id, r.name, r.late]), [["a", "Rider a", false]]);
    assert.equal(track.locate(state, views, tracks, T0 + 40_000)[0].late, true);
    assert.deepEqual(track.locate(state, views, tracks, T0 + 55_000), []);
    assert.equal(views.size, 0);
});

const format = { show: ["speed", "time", "laps"], item: "flying", point: ",", speed: "{0} km/t", lap: "{0} runde", laps: "{0} runder", missing: "" };
const entry = (id, session, end, duration, item = "flying") => ({ id, sessionId: session, statisticsItemId: item, timeEnd: new Date(end).toISOString(), duration });

test("times are cut off to thousandths, never rounded to a better one", () => {
    assert.deepEqual(["00:00:11.2340000", "00:00:17.1239999", "00:01:04.5120000", "01:02:03.4000000", "00:00:09"].map(t => track.formatTime(track.seconds(t))),
        ["11.234", "17.123", "1:04.512", "1:02:03.400", "9.000"]);
});

test("the values under a name follow the stream", () => {
    const state = track.createState();
    const values = (at = T0) => track.valuesOf(state.riders.get("a"), format, at);
    state.apply("snapshot", { ...snapshot(["a"], [live("1", "a", T0)]), entries: [entry("e1", "a", T0 - 60_000, "00:00:12.5000000"), entry("x", "a", T0, "00:00:20", "lap")] });
    // An API that does not count laps yet sends none.
    assert.equal(values(), "36,0 km/t · 12,500");
    state.apply("rider", { sessionId: "a", profileName: "Rider a", lapCount: 1 });
    state.apply("entry", entry("e2", "a", T0 - 10_000, "00:00:11.2340000"));
    assert.equal(values(), "36,0 km/t · 11,234 · 1 runde");
    state.apply("rider", { sessionId: "a", profileName: "Rider a", lapCount: 0 });
    state.apply("revised", { removedSampleIds: [], removedEntryIds: ["e2"] });
    assert.equal(values(), "36,0 km/t · 12,500 · 0 runder");
    assert.equal(values(T0 + 61_000), "36,0 km/t · 0 runder"); // two minutes after it was set
    assert.equal(track.valuesOf(state.riders.get("a"), { ...format, show: ["laps"] }, T0), "0 runder");
    assert.equal(track.valuesOf(state.riders.get("a"), null, T0), "");
    // Bare numbers keep their order.
    const compact = { ...format, speed: "{0}", lap: "{0}", laps: "{0}", missing: "–" };
    assert.equal(track.valuesOf(state.riders.get("a"), compact, T0), "36,0 · 12,500 · 0");
    assert.equal(track.valuesOf(state.riders.get("a"), compact, T0 + 61_000), "36,0 · – · 0");
    assert.equal(track.valuesOf({ laps: null, samples: new Map(), entries: new Map() }, compact, T0), "");
    // A result for a rider who is not on track is ignored, and old ones go with the samples.
    state.apply("entry", entry("e3", "gone", T0, "00:00:11"));
    assert.equal(state.riders.has("gone"), false);
    state.apply("sample", live("2", "a", T0 + 200_000));
    assert.equal(state.riders.get("a").entries.size, 0);
});

test("a name with values takes room for both lines", () => {
    const bounds = { w: 1000, h: 500 }, place = { x: 500, y: 100, nx: 0, ny: -1 };
    const name = track.placeName(place, "Kari", [], bounds), both = track.placeName(place, "Kari", [], bounds, 1, "36,0 km/t · 11,234");
    assert.ok(both.box.w > name.box.w && both.box.h > name.box.h);
    assert.ok(both.box.y + both.box.h <= 100 - 17);
    // On the name's side or not at all.
    assert.equal(both.side, 1);
    assert.equal(track.placeName(place, "Kari", [name.box], bounds, 1, "36,0 km/t"), null);
    // Room for the name alone.
    const other = { x: 0, y: 0, w: 1000, h: name.box.y - 1 }, inside = { x: 0, y: 120, w: 1000, h: 300 };
    assert.ok(track.placeName(place, "Kari", [other, inside], bounds));
    assert.equal(track.placeName(place, "Kari", [other, inside], bounds, 1, "36,0 km/t"), null);
});

test("values give way at once and come back when they have fitted for a while", () => {
    const view = {};
    assert.equal(track.steady(view, true, 0), false);
    assert.equal(track.steady(view, true, track.SettleMs), true);
    assert.equal(track.steady(view, false, 1000), false);
    assert.equal(track.steady(view, true, 1033), false);
    assert.equal(track.steady(view, true, 1033 + track.SettleMs), true);
});

// start(): the stream, its retries and the messages, over fake fetch, clock, timers and drawing.
function screen(answers) {
    let clock = 1000; // the browser's own clock, nowhere near the server's
    let nextId = 1;
    const timers = new Map(), frames = [], requests = [], drawn = [];
    const root = { dataset: { liveFacility: "f1", slug: "lobby", key: "a&b" }, elements: [{}], querySelectorAll: () => root.elements };
    const flush = async () => { for (let i = 0; i < 20; i++) await new Promise(resolve => setImmediate(resolve)); };
    const handle = track.start(root, {
        fetch: async (url, init) => { requests.push({ url, init }); const answer = answers.shift(); if (!answer) throw new Error("down"); return answer; },
        clock: () => clock,
        setTimer: (fn, ms) => { const id = nextId++; timers.set(id, { fn, due: clock + ms }); return id; },
        clearTimer: id => timers.delete(id),
        nextFrame: fn => frames.push(fn),
        drawingOf: element => ({ tracks: [track.measure(oval)], draw: (riders, count, message) => drawn.push({ element, riders, count, message }) })
    });
    return {
        root, requests, drawn, handle, flush, timers,
        frame: () => { frames.splice(0).forEach(fn => fn()); return drawn.at(-1); },
        advance: async ms => {
            const target = clock + ms;
            for (;;) {
                const due = [...timers].filter(([, timer]) => timer.due <= target).sort((a, b) => a[1].due - b[1].due)[0];
                if (!due) break;
                timers.delete(due[0]);
                clock = due[1].due;
                due[1].fn();
                await flush();
            }
            clock = target;
        }
    };
}

function stream() {
    let push, end;
    const body = new ReadableStream({ start(controller) {
        push = text => controller.enqueue(new TextEncoder().encode(text));
        end = () => controller.close();
    } });
    return { response: { status: 200, body }, send: (type, data) => push(`event: ${type}\ndata: ${JSON.stringify(data)}\n\n`), end };
}

test("riders are placed on the server's clock, and a swapped-in frame is drawn at once", async () => {
    const first = stream();
    const s = screen([first.response]);
    assert.equal(s.drawn.at(-1).message, "waiting");
    assert.equal(s.requests[0].url, "/bff/facilities/f1/live?screen=lobby&k=a%26b");
    assert.equal(s.requests[0].init.credentials, "omit");
    first.send("snapshot", snapshot(["a"], [live("1", "a", T0 - 3000)]));
    await s.flush();
    await s.advance(2000);
    const { riders, count, message } = s.frame();
    // 3 s before the snapshot plus 2 s since: 50 m at 10 m/s, half way along the drawing's 250 units of outline.
    near(riders[0].place.x, 50, 0.01);
    assert.deepEqual([count, message], [1, null]);
    const before = s.drawn.length;
    s.frame();
    assert.equal(s.drawn.length, before); // within the same 33 ms
    s.root.elements = [{ swapped: true }];
    assert.equal(s.frame().element.swapped, true);
    first.send("left", { sessionId: "a" });
    await s.flush();
    await s.advance(40);
    assert.equal(s.frame().message, "nobody");
});

test("a stream that ends is opened again, and an outage backs off and says so", async () => {
    const first = stream(), second = stream();
    const s = screen([first.response, second.response]);
    first.send("snapshot", snapshot(["a"], []));
    await s.flush();
    first.end();
    await s.flush();
    await s.advance(500);
    assert.equal(s.frame().message, null);
    await s.advance(600);
    assert.equal(s.requests.length, 2);
    second.send("snapshot", snapshot([], []));
    await s.flush();
    second.end();
    await s.flush();
    await s.advance(1100);
    assert.equal(s.requests.length, 3);
    assert.equal(s.frame().message, "lost");
    await s.advance(1000);
    assert.equal(s.requests.length, 3);
    await s.advance(1100);
    assert.equal(s.requests.length, 4);
});

test("a refused stream says live timing is off and asks again after a minute", async () => {
    const back = stream();
    const s = screen([{ status: 403 }, back.response]);
    await s.flush();
    await s.advance(40);
    assert.equal(s.frame().message, "off");
    await s.advance(59_000);
    assert.equal(s.requests.length, 1);
    await s.advance(1000);
    back.send("snapshot", snapshot([], []));
    await s.flush();
    await s.advance(40);
    assert.equal(s.frame().message, "nobody");
});

test("a stream with an event that cannot be read is closed before the next one", async () => {
    const bad = stream(), next = stream();
    const s = screen([bad.response, next.response]);
    bad.send("snapshot", { ...snapshot([], []), riders: null });
    await s.flush();
    assert.equal(s.requests[0].init.signal.aborted, true);
    await s.advance(1000);
    assert.equal(s.requests.length, 2);
    assert.equal(s.requests[1].init.signal.aborted, false);
});

test("a silent stream is given up", async () => {
    const quiet = stream();
    const s = screen([quiet.response]);
    await s.advance(44_000);
    assert.equal(s.requests[0].init.signal.aborted, false);
    await s.advance(1000);
    assert.equal(s.requests[0].init.signal.aborted, true);
});

test("a stopped feed closes its stream and is not opened again", async () => {
    const requests = [], timers = [];
    const feed = track.connect("f/1", { clock: () => 0, setTimer: fn => timers.push(fn), clearTimer: id => { timers[id - 1] = null; },
        fetch: async (url, init) => { requests.push({ url, init }); return stream().response; } });
    assert.equal(requests[0].url, "/bff/facilities/f%2F1/live");
    assert.equal(requests[0].init.credentials, "same-origin");
    feed.stop();
    assert.equal(requests[0].init.signal.aborted, true);

    // Stopped while waiting to open it again.
    const down = track.connect("f2", { clock: () => 0, setTimer: fn => timers.push(fn), clearTimer: id => { timers[id - 1] = null; },
        fetch: async url => { requests.push({ url }); throw new Error("down"); } });
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(down.connection(), "lost");
    down.stop();
    assert.equal(timers.at(-1), null);
    assert.equal(requests.length, 2);
});
