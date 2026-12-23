import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
// Live riders on the Facilities map: when a track shows them, whose stream is open, and where the dots go.
const load = async path => import(`data:text/javascript;base64,${Buffer.from(await readFile(new URL(path, import.meta.url), "utf8")).toString("base64")}`);
const live = await load("../WebUI.Mud.Client/wwwroot/trackmap-live.js");
const riding = await load("../Ui.Tokens/wwwroot/display-track.js");

// About 111 x 56 m at 60 degrees north, where a degree of longitude is half as long as one of latitude.
const outline = [[10, 60], [10.002, 60], [10.002, 60.0005], [10, 60.0005]];
const track = { id: "oval", closed: true, lap: 334, outline, points: [{ id: "finish", at: 0, timed: true }, { id: "sprint", at: 200, timed: true }] };
const near = (actual, expected, slack) => assert.ok(Math.abs(actual - expected) <= slack, `${actual} is not ${expected}`);

function page() {
    const listeners = new Map();
    return { hidden: false, listeners, createElement: () => ({ children: [], setAttribute() {}, appendChild(child) { this.children.push(child); } }),
        addEventListener: (type, fn) => listeners.set(type, fn), removeEventListener: type => listeners.delete(type) };
}

/** A 400 x 400 map centred on the first track; `scale` is pixels per degree of longitude. */
function setup(facilities = [{ id: "f1", tracks: [track] }]) {
    const T0 = Date.parse("2026-12-23T18:00:00Z");
    const handlers = new Map(), feeds = [], markers = [], frames = [];
    const view = { scale: 100_000, centre: [10.001, 60.00025] };
    const map = { getContainer: () => ({ clientWidth: 400, clientHeight: 400 }), on: (type, fn) => handlers.set(type, fn), off: type => handlers.delete(type),
        project: ([lon, lat]) => ({ x: 200 + (lon - view.centre[0]) * view.scale, y: 200 - (lat - view.centre[1]) * view.scale * 2 }) };
    let clock = 0;
    const document = page();
    const layer = live.createLive(map, { ...riding, connect: id => {
        const feed = { id, stopped: false, riders: new Map(), now: () => T0 + clock, stop: () => { feed.stopped = true; } };
        feeds.push(feed);
        return feed;
    } }, (element, at) => {
        const marker = { element, at, removed: false, setLngLat: next => { marker.at = next; }, remove: () => { marker.removed = true; } };
        markers.push(marker);
        return marker;
    }, { page: document, nextFrame: fn => frames.push(fn), cancelFrame: () => frames.splice(0), clock: () => clock });
    layer.set(facilities);
    return { layer, view, feeds, markers, frames, document, handlers, T0,
        move: change => { Object.assign(view, change); handlers.get("moveend")(); },
        frame: ms => { clock += ms; frames.splice(0).forEach(fn => fn()); } };
}

const rider = (T0, pointEnd = "finish", layout = "oval") => ({ name: "Kari", samples: new Map([["s1", { id: "s1", pointStart: "sprint", pointEnd, end: T0, speed: 10, layout }]]) });

test("riders show from a drawn size on, and only on a track in view", () => {
    const s = setup();
    assert.deepEqual(s.feeds.map(feed => feed.id), ["f1"]); // 200 px wide
    s.move({ scale: 50_000 }); // 100 px
    assert.equal(s.feeds[0].stopped, true);
    s.move({ scale: 80_000 });
    assert.equal(s.feeds.length, 2);
    s.move({ centre: [11, 60] });
    assert.equal(s.feeds[1].stopped, true);
    assert.equal(s.feeds.length, 2);
});

test("a move that keeps the track in view keeps its stream", () => {
    const s = setup();
    s.move({ scale: 120_000 });
    assert.equal(s.feeds.length, 1);
    assert.equal(s.feeds[0].stopped, false);
});

test("a hidden page holds no stream", () => {
    const s = setup();
    s.document.hidden = true;
    s.document.listeners.get("visibilitychange")();
    assert.equal(s.feeds[0].stopped, true);
    s.document.hidden = false;
    s.document.listeners.get("visibilitychange")();
    assert.equal(s.feeds.length, 2);
});

test("a rider is an unnamed dot that moves along the outline and goes when they leave", () => {
    const s = setup();
    s.feeds[0].riders.set("a", rider(s.T0));
    s.frame(5000);
    const [marker] = s.markers;
    // 50 m on from the first corner, along the lower side.
    near(marker.at[0], 10 + 50 / (111_320 * 0.5), 1e-5);
    near(marker.at[1], 60, 1e-9);
    s.frame(10_000);
    near(marker.at[0], 10.002, 1e-9);
    near(marker.at[1], 60 + (150 - 111.32) / 111_320, 1e-5);
    assert.equal(s.markers.length, 1);
    assert.doesNotMatch(JSON.stringify(marker.element), /Kari/);
    assert.equal(marker.element.children[0].className, "vt-map-rider-dot");
    s.frame(15_000); // due at 200 m after 20 s, and 4 s of grace
    assert.equal(marker.element.children[0].className, "vt-map-rider-dot late");
    s.feeds[0].riders.clear();
    s.frame(100);
    assert.equal(marker.removed, true);
});

test("a rider on a facility with two tracks is drawn on the one they ride", () => {
    const road = { ...track, id: "road", outline: outline.map(([lon, lat]) => [lon, lat + 0.001]) };
    const s = setup([{ id: "f1", tracks: [track, road] }]);
    s.feeds[0].riders.set("a", rider(s.T0, "finish", "road"));
    s.frame(1000);
    assert.equal(s.markers.length, 1);
    near(s.markers[0].at[1], 60.001, 1e-9);
});

test("the map's end closes everything", () => {
    const s = setup();
    s.feeds[0].riders.set("a", rider(s.T0));
    s.frame(1000);
    s.layer.dispose();
    assert.equal(s.feeds[0].stopped, true);
    assert.equal(s.markers[0].removed, true);
    assert.deepEqual([s.frames.length, s.handlers.size, s.document.listeners.size], [0, 0, 0]);
});
