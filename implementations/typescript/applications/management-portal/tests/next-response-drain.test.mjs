import assert from "node:assert/strict";
import http from "node:http";
import { createRequire } from "node:module";
import { mkdtemp, rmdir, unlink, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import test from "node:test";

const require = createRequire(import.meta.url);
const { pipeToNodeResponse } = require("next/dist/server/pipe-readable.js");
const { serveStatic } = require("next/dist/server/serve-static.js");
const nativeFs = require("node:fs");
const payload = Buffer.from('{"large":9007199254740993,"unicode":"日本語 🌍","enabled":false}', "utf8");

test("the installed Next response pipe joins an ordinary finished HTTP response with exact bytes", { timeout: 5000 }, async () => {
  const probe = await nativeResponseProbe(false);
  const outcome = await probe.pipe;
  if ("error" in outcome) { throw outcome.error; }
  assert.equal(probe.finished, true);
  assert.equal(probe.endIntercepted, false);
  assert.equal(probe.clientError, undefined);
  assert.deepEqual(probe.received, payload);
});

test("the installed Next response pipe settles after actual close during its in-flight end without a finish event", { timeout: 5000 }, async () => {
  const probe = await nativeResponseProbe(true);
  // On the uncorrected pinned module, all native owners above are already
  // closed but this actual pipe promise remains pending. Retain that failed
  // test outcome. Its test deadline can only fail, never stand in for a join.
  const outcome = await probe.pipe;
  if ("error" in outcome) { throw outcome.error; }
  assert.equal(probe.endIntercepted, true, "The real WritableStream close must reach the response's public end method.");
  assert.equal(probe.finished, false, "A closed transport is not a fabricated successful finish event.");
  assert.equal(probe.responseClosed, true);
  assert.equal(probe.nativeJoined, true);
});

async function nativeResponseProbe(destroyBeforeEnd) {
  const handlerEntered = deferred();
  const accepted = new Map();
  const serverCloses = [];
  const chunks = [];
  let request;
  let requestClosed = Promise.resolve();
  let clientSocketClosed = Promise.resolve();
  let incomingClosed = Promise.resolve();
  let responseClosed = Promise.resolve();
  let pipe;
  let finished = false;
  let responseDidClose = false;
  let endIntercepted = false;
  let clientError;
  let nativeJoined = false;
  let serverClose;
  const server = http.createServer((_request, response) => {
    response.once("finish", () => { finished = true; });
    responseClosed = new Promise(resolve => response.once("close", () => { responseDidClose = true; resolve(); }));
    if (destroyBeforeEnd) {
      const end = response.end;
      response.end = function (...args) {
        endIntercepted = true;
        this.destroy();
        return end.apply(this, args);
      };
    }
    const body = new ReadableStream({
      start(controller) { controller.enqueue(payload); controller.close(); }
    });
    pipe = pipeToNodeResponse(body, response).then(value => ({ value }), error => ({ error }));
    handlerEntered.resolve();
  });
  server.on("connection", socket => {
    const closed = new Promise(resolve => socket.once("close", () => { accepted.delete(socket); resolve(); }));
    accepted.set(socket, closed);
    serverCloses.push(closed);
  });
  function closeServer() {
    serverClose ??= server.listening ? new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve())) : Promise.resolve();
    return serverClose;
  }
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", () => { server.off("error", reject); resolve(); });
  });
  try {
    const address = server.address();
    assert.ok(address !== null && typeof address !== "string");
    request = http.request({ hostname: "127.0.0.1", port: address.port, method: "GET", agent: false,
      headers: { Connection: "close" } });
    requestClosed = new Promise(resolve => request.once("close", resolve));
    request.once("socket", socket => { clientSocketClosed = new Promise(resolve => socket.once("close", resolve)); });
    request.once("response", response => {
      incomingClosed = new Promise(resolve => response.once("close", resolve));
      response.on("data", chunk => chunks.push(Buffer.from(chunk)));
      response.on("error", error => { clientError ??= error; });
    });
    request.on("error", error => { clientError ??= error; });
    request.end();
    await handlerEntered.promise;
    await responseClosed;
    await requestClosed;
    await Promise.all([clientSocketClosed, incomingClosed]);
    await closeServer();
    await Promise.all(serverCloses);
    assert.equal(accepted.size, 0);
    nativeJoined = true;
    // Fixed booleans only: evidence of actual native closure is retained even
    // when the old framework's remaining promise makes this test cancel.
    process.stdout.write("[NextResponseDrain] " + JSON.stringify({ destroyBeforeEnd, endIntercepted,
      responseClosed: responseDidClose, finished, nativeJoined }) + "\n");
    return { pipe, finished, endIntercepted, responseClosed: responseDidClose, nativeJoined,
      clientError, received: Buffer.concat(chunks) };
  } finally {
    if (!nativeJoined) {
      request?.destroy();
      for (const socket of accepted.keys()) { socket.destroy(); }
      await closeServer();
      await Promise.all([requestClosed, clientSocketClosed, incomingClosed, ...serverCloses]);
      if (pipe !== undefined) { await pipe; }
    }
  }
}

function deferred() {
  let resolve;
  const promise = new Promise(done => { resolve = done; });
  return { promise, resolve };
}


const staticPayload = Buffer.concat(Array.from({ length: 2048 }, () => payload));

test("the installed Next static sender joins an ordinary GET with exact file bytes", { timeout: 5000 }, async () => {
  const probe = await nativeStaticResponseProbe("get");
  const outcome = await probe.handler;
  if ("error" in outcome) { throw outcome.error; }
  assert.equal(probe.status, 200);
  assert.equal(probe.finished, true);
  assert.equal(probe.sourceSeen, true);
  assert.equal(probe.sourceClosed, true);
  assert.deepEqual(probe.received, staticPayload);
});

test("the installed Next static sender joins actual file closure after a client abort", { timeout: 5000 }, async () => {
  const probe = await nativeStaticResponseProbe("abort");
  const outcome = await probe.handler;
  if ("error" in outcome) { throw outcome.error; }
  assert.equal(probe.status, 200);
  assert.equal(probe.finished, false, "A native abort must not manufacture a successful finish.");
  assert.equal(probe.responseClosed, true);
  assert.equal(probe.sourceSeen, true);
  assert.equal(probe.sourceClosed, true);
  assert.equal(probe.sourceClosedBeforeHandlerJoin(), true, "The actual file stream must close before Next releases its handler.");
  assert.equal(probe.nativeJoined, true);
});

test("the installed Next static sender joins delayed stat after an early client abort", { timeout: 5000 }, async () => {
  const probe = await nativeStaticResponseProbe("early-abort");
  const outcome = await probe.handler;
  if ("error" in outcome) { throw outcome.error; }
  assert.equal(probe.finished, false);
  assert.equal(probe.responseClosed, true);
  assert.equal(probe.closedBeforeStatDelivery, true, "Native stat completion is delivered only after the response actually closes.");
  assert.equal(probe.sourceSeen, true, "The delayed actual stat must exercise the later real file-stream creation.");
  assert.equal(probe.sourceClosed, true);
  assert.equal(probe.sourceClosedBeforeHandlerJoin(), true);
  assert.equal(probe.nativeJoined, true);
});

test("the installed Next static sender preserves HEAD and conditional 304 without file bodies", { timeout: 5000 }, async () => {
  for (const mode of ["head", "not-modified"]) {
    const probe = await nativeStaticResponseProbe(mode);
    const outcome = await probe.handler;
    if ("error" in outcome) { throw outcome.error; }
    assert.equal(probe.status, mode === "head" ? 200 : 304);
    assert.equal(probe.finished, true);
    assert.equal(probe.sourceSeen, false);
    assert.equal(probe.received.length, 0);
  }
});

test("the installed Next static sender preserves the original missing-file error", { timeout: 5000 }, async () => {
  const probe = await nativeStaticResponseProbe("missing");
  const outcome = await probe.handler;
  assert.ok("error" in outcome);
  assert.equal(outcome.error.code, "ENOENT");
  assert.equal(probe.sourceSeen, false);
  assert.equal(probe.nativeJoined, true);
});

async function nativeStaticResponseProbe(mode) {
  const directory = await mkdtemp(join(tmpdir(), "cis-next-static-drain-"));
  const file = join(directory, "owned.bin");
  await writeFile(file, staticPayload, { flag: "wx" });
  const entered = deferred();
  const statCompleted = deferred();
  const releaseStat = deferred();
  const statDelivered = deferred();
  const originalStat = nativeFs.stat;
  const accepted = new Set();
  const serverCloses = [];
  const chunks = [];
  let request;
  let requestClosed = Promise.resolve();
  let clientClosed = Promise.resolve();
  let incomingClosed = Promise.resolve();
  let responseClosed = Promise.resolve();
  let sourceClosedPromise = Promise.resolve();
  let handler;
  let sourceSeen = false;
  let sourceClosed = false;
  let sourceEnded = false;
  let closedBeforeHandler = false;
  let responseDidClose = false;
  let finished = false;
  let nativeJoined = false;
  let closedBeforeStatDelivery = false;
  let status;
  let clientError;
  let source;
  let closing;
  if (mode === "early-abort") {
    // Delay only the public callback for this owned file after actual native stat.
    // The real sender must still join work created after the transport closes.
    nativeFs.stat = function (...args) {
      if (resolve(String(args[0])) !== file) { return originalStat.apply(this, args); }
      const callback = args.pop();
      return originalStat.call(this, ...args, (...result) => {
        statCompleted.resolve();
        void releaseStat.promise.then(() => {
          closedBeforeStatDelivery = responseDidClose;
          callback(...result);
          statDelivered.resolve();
        });
      });
    };
  }
  const server = http.createServer((req, response) => {
    response.once("finish", () => { finished = true; });
    responseClosed = new Promise(done => response.once("close", () => { responseDidClose = true; done(); }));
    response.once("pipe", readable => {
      assert.ok(readable instanceof nativeFs.ReadStream, "The actual send path must expose its native file stream.");
      source = readable;
      sourceSeen = true;
      sourceClosedPromise = new Promise(done => readable.once("close", () => { sourceClosed = true; done(); }));
      readable.once("end", () => { sourceEnded = true; });
      if (mode === "abort") {
        readable.once("data", () => {
          // Pipe has written this genuine prefix. Detach its automatic drain
          // resume before holding the actual source for the client's abort.
          readable.unpipe(response);
          readable.pause();
        });
      }
    });
    handler = serveStatic(req, response, mode === "missing" ? "missing.bin" : "owned.bin", { root: directory }).then(
      value => { closedBeforeHandler = sourceClosed; return { value }; },
      error => {
        closedBeforeHandler = sourceClosed;
        // Match the router's ownership of its error response without rewriting the error.
        if (!response.destroyed) { response.statusCode = 404; response.end(); }
        return { error };
      });
    entered.resolve();
  });
  server.on("connection", socket => {
    accepted.add(socket);
    serverCloses.push(new Promise(done => socket.once("close", () => { accepted.delete(socket); done(); })));
  });
  function closeServer() {
    closing ??= server.listening ? new Promise((done, reject) => server.close(error => error ? reject(error) : done())) : Promise.resolve();
    return closing;
  }
  try {
    await new Promise((done, reject) => {
      server.once("error", reject);
      server.listen(0, "127.0.0.1", () => { server.off("error", reject); done(); });
    });
    const address = server.address();
    assert.ok(address !== null && typeof address !== "string");
    request = http.request({ hostname: "127.0.0.1", port: address.port, method: mode === "head" ? "HEAD" : "GET", agent: false,
      headers: { Connection: "close", ...(mode === "not-modified" ? { "If-None-Match": "*" } : {}) } });
    requestClosed = new Promise(done => request.once("close", done));
    request.once("socket", socket => { clientClosed = new Promise(done => socket.once("close", done)); });
    request.on("error", error => { clientError ??= error; });
    request.once("response", incoming => {
      status = incoming.statusCode;
      incomingClosed = new Promise(done => incoming.once("close", done));
      incoming.on("error", error => { clientError ??= error; });
      incoming.on("data", chunk => {
        chunks.push(Buffer.from(chunk));
        if (mode === "abort") { incoming.destroy(); request.destroy(); }
      });
    });
    request.end();
    await entered.promise;
    if (mode === "early-abort") {
      await statCompleted.promise;
      assert.equal(sourceSeen, false);
      request.destroy();
      await responseClosed;
      releaseStat.resolve();
      await statDelivered.promise;
    }
    await responseClosed;
    await Promise.all([requestClosed, clientClosed, incomingClosed]);
    await sourceClosedPromise;
    await closeServer();
    await Promise.all(serverCloses);
    assert.equal(accepted.size, 0);
    nativeJoined = true;
    if (clientError !== undefined && (!mode.includes("abort")
      || !["ECONNRESET", "ERR_STREAM_PREMATURE_CLOSE"].includes(clientError.code))) { throw clientError; }
    // A timeout may fail only. Actual stream/socket owners are already joined
    // before the test awaits the framework promise that hangs on the old source.
    process.stdout.write("[NextStaticDrain] " + JSON.stringify({ mode, responseClosed: responseDidClose, finished,
      sourceSeen, sourceClosed, sourceEnded, nativeJoined, closedBeforeStatDelivery }) + "\n");
    return { handler, status, received: Buffer.concat(chunks), finished, responseClosed: responseDidClose,
      sourceSeen, sourceClosed, nativeJoined, closedBeforeStatDelivery, sourceClosedBeforeHandlerJoin: () => closedBeforeHandler };
  } finally {
    releaseStat.resolve();
    if (!nativeJoined) {
      request?.destroy();
      source?.destroy();
      for (const socket of accepted) { socket.destroy(); }
      await closeServer();
      await Promise.all([requestClosed, clientClosed, incomingClosed, sourceClosedPromise, ...serverCloses]);
      if (handler !== undefined) { await handler; }
    }
    nativeFs.stat = originalStat;
    await unlink(file);
    await rmdir(directory);
  }
}
