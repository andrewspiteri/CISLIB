import assert from "node:assert/strict";

/** Decode a completed status GET started during this action, including a refresh of the same URL. */
export async function readAfter(page, url, action) {
  // A previous controlled 503 can finish after the next refresh starts. Match by
  // request identity, keeping the status and body checks for the current read.
  const started = new WeakSet();
  const remember = request => started.add(request);
  page.on("request", remember);
  try {
    const response = page.waitForEvent("requestfinished", {
      predicate: request => started.has(request) && request.url() === url && request.method() === "GET", timeout: 15000
    }).then(async request => {
      const value = await request.response();
      assert.ok(value, "A completed native read must retain its response.");
      assert.equal(value.status(), 200);
      const reply = await value.json();
      assert.equal(reply.state, "ready");
      return reply;
    });
    const outcomes = await Promise.allSettled([response, Promise.resolve().then(action)]);
    for (const outcome of outcomes) { if (outcome.status === "rejected") { throw outcome.reason; } }
    return outcomes[0].value;
  } finally {
    page.off("request", remember);
  }
}
