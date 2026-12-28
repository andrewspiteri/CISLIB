import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { ManagementSchedulerClient, decodeScheduler, SchedulerWireError, schedulerAttemptLimits,
  knownSchedulerAttemptAdmissionKind, knownSchedulerEffectProvenanceState } from "@cislib/management-client";
import { ClientTransportFailure } from "@cislib/client-core";

const cases = JSON.parse(await readFile(new URL("../../../conformance/management/v1/scheduler-cases.json", import.meta.url), "utf8"));
const sample = id => JSON.parse(cases.cases.find(row => row.id === id).json);
const command = () => sample("scheduler-terminal-reconciliation-fresh-committed-result");
const result = () => {
  const value = sample("scheduler-reconciliation-settled-terminal-record");
  value.attempt.observedAtUtc = command().observedAtUtc; value.attempt.summaryJson = command().summaryJson;
  return value;
};
const run = sample("scheduler-run-attempt-counter-is-lossless"), app = run.applicationId, runId = run.runId;

test("terminal reconciliation uses the optional route without an ownership generation or automatic mutation key", async () => {
  const requests = []; let disposed = 0;
  const client = new ManagementSchedulerClient({ baseUrl: "https://example.test/prefix", transport: { async send(request) {
    requests.push(request); return response(request, result(), async () => { disposed++; });
  } } });
  const completed = await client.reconcileRun(app, runId, command());
  assert.equal(completed.kind, "http"); assert.deepEqual(completed.value, result()); assert.equal(disposed, 1);
  assert.equal(requests.length, 1); assert.equal(requests[0].method, "POST");
  assert.equal(requests[0].url, `https://example.test/prefix/management/v1/applications/${app}/scheduler/runs/${runId}/reconcile`);
  assert.deepEqual(JSON.parse(new TextDecoder().decode(requests[0].body)), command());
  assert.equal(requests[0].headers["Idempotency-Key"], undefined); assert.equal(requests[0].headers["If-Match"], undefined);
});

test("reconciliation validates exact resolver echoes and awaits cleanup after every refusal", async () => {
  const patches = [
    value => { value.runId = command().attemptId; },
    value => { value.attempt.attemptId = command().originalAttemptId; },
    value => { value.attempt.registrationId = command().attemptId; },
    value => { value.attempt.build.buildId = "another-resolver"; },
    value => { value.attempt.businessOutcome = "failed"; },
    value => { value.attempt.observedAtUtc = "2026-11-25T00:00:00.0000000Z"; },
    value => { value.attempt.summaryJson = '{"changed":2}'; }
  ];
  for (const patch of patches) {
    const wrong = result(); patch(wrong); let disposed = 0;
    const client = new ManagementSchedulerClient({ baseUrl: "https://example.test/", transport: { async send(request) {
      return response(request, wrong, async () => { disposed++; });
    } } });
    const completed = await client.reconcileRun(app, runId, command());
    assert.equal(completed.kind, "protocolFailure"); assert.equal(completed.value, undefined); assert.equal(disposed, 1);
  }
});

test("a current read failure never proves an original commit and cannot be submitted as terminal proof", async () => {
  let sends = 0;
  const client = new ManagementSchedulerClient({ baseUrl: "https://example.test/", transport: { async send() { sends++; throw new Error("not reached"); } } });
  for (const patch of [
    { businessOutcome: "unknown" }, { ownershipGeneration: "1" }, { evidenceKind: "notFound" },
    { attemptId: command().originalAttemptId }, { summaryJson: "[]" }
  ]) { await assert.rejects(client.reconcileRun(app, runId, { ...command(), ...patch }), SchedulerWireError); }
  assert.equal(sends, 0);
});

test("terminal-only reconciliation never retries transport failure even when read retries are selected", async () => {
  let sends = 0;
  const client = new ManagementSchedulerClient({ baseUrl: "https://example.test/", readRetries: 2,
    transport: { async send() { sends++; throw new ClientTransportFailure("network"); } } });
  const completed = await client.reconcileRun(app, runId, command(), { readRetries: 2 });
  assert.equal(completed.kind, "transportFailure"); assert.equal(completed.mutationUncertain, true); assert.equal(sends, 1);
});

test("an unchanged reconciliation carries no invented terminal record and preserves independent original provenance", async () => {
  const client = new ManagementSchedulerClient({ baseUrl: "https://example.test/", transport: { async send(request) {
    return response(request, { runId, disposition: "unchanged" });
  } } });
  assert.deepEqual((await client.reconcileRun(app, runId, command())).value, { runId, disposition: "unchanged" });
  const detail = sample("scheduler-original-attempt-can-be-on-another-page");
  const decoded = await decodeScheduler("SchedulerRunDetail", JSON.stringify(detail), "response");
  assert.equal(decoded.attempts.length, 0); assert.equal(decoded.originalEffectProvenance.state, "established");
  assert.ok(Object.isFrozen(decoded.originalEffectProvenance.build));
});

test("the admission profile reserves one terminal record without changing lossless attempt history or business retries", async () => {
  assert.deepEqual(schedulerAttemptLimits, { maximumOrdinaryAttemptAdmissions: 64, maximumTerminalReconciliationRecords: 1, maximumAttemptRecords: 65 });
  assert.ok(Object.isFrozen(schedulerAttemptLimits));
  const attempt = sample("scheduler-recovery-number-is-not-business-retry-ceiling");
  assert.equal((await decodeScheduler("SchedulerAttempt", JSON.stringify(attempt), "response")).number, attempt.number);
  assert.equal(knownSchedulerAttemptAdmissionKind("futureAdmission").isKnown, false);
  assert.equal(knownSchedulerEffectProvenanceState("futureState").isKnown, false);
});

test("an ordinary admission never grants callback entry from a terminal-only or future admission kind", async () => {
  const ordinary = sample("scheduler-attempt-command-retains-native-effective-policy");
  for (const kind of ["terminalReconciliation", "futureAdmission"]) {
    const attempt = sample("scheduler-attempt-observes-acquisition-and-monotonic-duration");
    attempt.admissionKind = kind;
    if (kind === "terminalReconciliation") { attempt.role = "recovery"; delete attempt.enteredAtUtc; delete attempt.acquisitionId; }
    let disposed = 0;
    const client = new ManagementSchedulerClient({ baseUrl: "https://example.test/", transport: { async send(request) {
      return response(request, { disposition: "admitted", attempt }, async () => { disposed++; });
    } } });
    const completed = await client.admitAttempt(app, runId, ordinary);
    assert.equal(completed.kind, "protocolFailure"); assert.equal(completed.value, undefined); assert.equal(disposed, 1);
  }
});

test("terminal reconciliation joins cleanup and retains an established HTTP result when cancellation arrives during disposal", async () => {
  const entered = deferred(), release = deferred(); let settled = false, nativeSignal;
  const controller = new AbortController();
  const client = new ManagementSchedulerClient({ baseUrl: "https://example.test/", transport: { async send(request) {
    nativeSignal = request.signal;
    return response(request, result(), async () => { entered.resolve(); await release.promise; });
  } } });
  const pending = client.reconcileRun(app, runId, command(), { signal: controller.signal });
  void pending.then(() => { settled = true; });
  try {
    await entered.promise; controller.abort(); await Promise.resolve();
    assert.equal(nativeSignal.aborted, true); assert.equal(settled, false);
    release.resolve(); const completed = await pending;
    assert.equal(completed.kind, "http"); assert.deepEqual(completed.value, result());
    assert.equal(completed.cleanupSucceeded, true); assert.equal(completed.mutationUncertain, false);
  } finally { release.resolve(); await pending.catch(() => undefined); }
});

function response(request, body, dispose = async () => {}) {
  return { status: 200, url: request.url, redirected: false, headers: { "content-type": "application/json" },
    body: new ReadableStream({ start(controller) { controller.enqueue(new TextEncoder().encode(JSON.stringify(body))); controller.close(); } }), dispose };
}
function deferred() { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; }
