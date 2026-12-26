import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import test from "node:test";
import { readAfter } from "./native-status-read.mjs";

const url = "https://portal.example/status";

function statusRequest(status) {
  return {
    url: () => url, method: () => "GET",
    response: async () => ({ status: () => status, json: async () => ({ state: "ready" }) })
  };
}

function statusPage() {
  const page = new EventEmitter();
  page.waitForEvent = (name, { predicate }) => new Promise(resolve => {
    const finish = request => {
      if (!predicate(request)) { return; }
      page.off(name, finish);
      resolve(request);
    };
    page.on(name, finish);
  });
  return page;
}

test("a late controlled failure cannot replace the next completed status refresh", async () => {
  const page = statusPage();
  const old = statusRequest(503);
  page.emit("request", old);
  const result = await readAfter(page, url, () => {
    const fresh = statusRequest(200);
    page.emit("request", fresh);
    page.emit("requestfinished", old);
    page.emit("requestfinished", fresh);
  });
  assert.equal(result.state, "ready");
  assert.equal(page.listenerCount("request"), 0);
});

test("a fresh failure is still reported even if an earlier success finishes first", async () => {
  const page = statusPage();
  const old = statusRequest(200);
  page.emit("request", old);
  await assert.rejects(readAfter(page, url, () => {
    const fresh = statusRequest(503);
    page.emit("request", fresh);
    page.emit("requestfinished", old);
    page.emit("requestfinished", fresh);
  }), { actual: 503, expected: 200 });
  assert.equal(page.listenerCount("request"), 0);
});
