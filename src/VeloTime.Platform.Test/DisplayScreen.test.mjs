import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
// Pure parts of the info-screen driver: backoff, rotation timing, nightly reload and clock formatting.
const source = await readFile(new URL("../WebUI.Mud/wwwroot/display.js", import.meta.url), "utf8");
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

test("clock and version helpers", () => {
    assert.equal(display.formatClock(new Date("2026-07-01T10:05:09Z"), "Europe/Oslo"), "12:05");
    assert.equal(display.formatClock(new Date("2026-07-01T22:05:09Z"), "Europe/Oslo", true), "00:05:09");
    assert.equal(display.formatClock(new Date("2026-07-01T10:05:09Z"), "Not/AZone", true), "10:05:09");
    assert.equal(display.versionChanged("3", "4"), true);
    assert.equal(display.versionChanged("3", "3"), false);
    assert.equal(display.versionChanged("3", null), false);
});
