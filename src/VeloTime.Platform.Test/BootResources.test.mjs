import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import vm from "node:vm";

const source = readFileSync(new URL("../WebUI.Mud/wwwroot/boot-resources.js", import.meta.url), "utf8");

function loader(respond) {
    const requests = [];
    const window = {};
    vm.runInNewContext(source, {
        window,
        setTimeout: callback => { callback(); },
        fetch: async (uri, options) => {
            requests.push({ uri, ...options });
            return respond(options, requests.length);
        }
    });
    return { load: window.velotimeBootResource, requests };
}

const uri = "https://velotime.test/_framework/System.Net.Primitives.abc.wasm";
const ok = { ok: true, status: 200 };

test("a good stored file is used without asking again", async () => {
    const { load, requests } = loader(() => ok);
    assert.equal(await load("assembly", "System.Net.Primitives.wasm", uri, "sha256-x"), ok);
    assert.deepEqual(requests, [{ uri, cache: "force-cache", integrity: "sha256-x" }]);
});

test("a stored error is replaced by a fresh download", async () => {
    const { load, requests } = loader(options => {
        if (options.cache === "force-cache") throw new TypeError("Failed to fetch");
        return ok;
    });
    assert.equal(await load("assembly", "System.Net.Primitives.wasm", uri, "sha256-x"), ok);
    assert.deepEqual(requests.map(r => r.cache), ["force-cache", "reload"]);
    assert.equal(requests[1].integrity, "sha256-x");
});

test("an old pod's error is retried until a new pod answers", async () => {
    const { load, requests } = loader((_, count) => count < 4 ? { ok: false, status: 404 } : ok);
    assert.equal(await load("dotnetwasm", "dotnet.native.wasm", uri, ""), ok);
    assert.deepEqual(requests.map(r => r.cache), ["force-cache", "reload", "reload", "reload"]);
});

test("a file that stays missing fails", async () => {
    const { load, requests } = loader(() => ({ ok: false, status: 404 }));
    await assert.rejects(load("globalization", "icudt.dat", uri, ""), /status 404/);
    assert.equal(requests.length, 4);
});

test("JavaScript modules keep the default loading", () => {
    const { load, requests } = loader(() => ok);
    assert.equal(load("dotnetjs", "dotnet.runtime.js", uri, ""), undefined);
    assert.equal(requests.length, 0);
});
