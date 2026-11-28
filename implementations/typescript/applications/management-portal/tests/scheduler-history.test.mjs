import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { historyAge, historyLabel, historyPage, projectHistoryAttempt, projectHistoryDetail, projectHistoryEvent,
  projectHistoryRun, readHistoryQuery } from "../src/scheduler-history-model.ts";
import { validateSchedulerRequestTransport } from "../src/scheduler-routes.ts";

const source = JSON.parse(await readFile(new URL("../../../../../conformance/management/v1/scheduler-cases.json", import.meta.url), "utf8"));
function fixture(id) {
  const row = source.cases.find(item => item.id === id && item.valid);
  assert.ok(row, `Existing independent wire fixture missing: ${id}`);
  return JSON.parse(row.json);
}
const run = fixture("scheduler-run-attempt-counter-is-lossless");
const capsule = fixture("scheduler-capsule-existing-command-and-original-business-key");
const original = fixture("scheduler-run-original-provenance-matches-in-page-attempt");
const attempt = fixture("scheduler-attempt-observes-acquisition-and-monotonic-duration");

test("Task and aggregate Job selectors use one native run identity and preserve lossless counts", async () => {
  const task = await readHistoryQuery(new URLSearchParams({ taskId: run.taskId }));
  const job = await readHistoryQuery(new URLSearchParams({ executionScope: run.job.executionScope, jobId: run.job.definitionId }));
  assert.equal(task.taskId, run.taskId);
  assert.equal(job.jobId, run.job.definitionId);
  const projected = projectHistoryRun({ ...run, privateMarker: "private", job: { ...run.job, privateMarker: "private" },
    trigger: { ...run.trigger, privateMarker: "private" } });
  assert.equal(projected.runId, run.runId);
  assert.equal(projected.attemptCount, "9007199254740993");
  assert.equal(JSON.stringify(projected).includes("privateMarker"), false);
  assert.equal(projected.job.definitionVersion, run.job.definitionVersion);
});

test("history filters keep exact opaque Unicode and complete captured contracts with independent cursors", async () => {
  const query = new URLSearchParams({ executionScope: "scope/λ", jobId: "job%\uFFFD", resourceId: "region/λ",
    executionContractName: "job.execution", executionContractVersion: "2", state: "outcomeUnknown" });
  const value = await readHistoryQuery(query);
  assert.equal(value.executionScope, "scope/λ");
  assert.equal(value.jobId, "job%\uFFFD");
  assert.deepEqual(value.executionContract, { name: "job.execution", version: 2 });
  assert.deepEqual(historyPage(new URLSearchParams()), { pageSize: 25 });
});

test("incomplete contradictory duplicate and malformed history selections fail before native dispatch", async () => {
  for (const query of [new URLSearchParams(), new URLSearchParams({ executionScope: "scope" }),
    new URLSearchParams({ taskId: run.taskId, executionScope: "scope", jobId: "job" }),
    new URLSearchParams({ taskId: run.taskId, executionContractName: "job.execution" }),
    new URLSearchParams({ taskId: run.taskId, executionContractName: "job.execution", executionContractVersion: "01" }),
    new URLSearchParams({ taskId: run.taskId, fromUtc: "2026-11-29T00:00:00.0000000Z", untilUtc: "2026-11-28T00:00:00.0000000Z" }),
    new URLSearchParams(`taskId=${run.taskId}&taskId=${run.taskId}`), new URLSearchParams({ taskId: run.taskId, secret: "private" })]) {
    await assert.rejects(readHistoryQuery(query));
  }
  assert.throws(() => historyPage(new URLSearchParams("cursor=invalid space")));
});

test("captured actor producer requester executor and nested settings remain distinct detached facts", () => {
  const captured = structuredClone(capsule);
  captured.configuredBy = { kind: "user", issuer: "issuer", subject: "configurer", privateMarker: "private" };
  captured.producer = { kind: "application", issuer: "issuer", subject: "producer", privateMarker: "private" };
  captured.requestedBy = { kind: "user", issuer: "issuer", subject: "requester", privateMarker: "private" };
  captured.executionIdentity = { ...captured.executionIdentity, subject: "executor", privateMarker: "private" };
  captured.jobSettings.selection.privateMarker = "private";
  captured.jobSettings.privateMarker = "private";
  captured.originalOperation.privateMarker = "private";
  const detail = projectHistoryDetail({ run, attempts: [], capturedContentAccess: "allowed", capsule: captured });
  assert.equal(detail.capsule.configuredBy.subject, "configurer");
  assert.equal(detail.capsule.producer.subject, "producer");
  assert.equal(detail.capsule.requestedBy.subject, "requester");
  assert.equal(detail.capsule.executionIdentity.subject, "executor");
  assert.equal(JSON.stringify(detail).includes("privateMarker"), false);
  captured.jobSettings.selection.releaseId = "changed after projection";
  assert.notEqual(detail.capsule.jobSettings.selection.releaseId, captured.jobSettings.selection.releaseId);
  assert.equal(Object.hasOwn(detail, "attempts"), false, "Attempts are separately paged, not duplicated into another browser history.");
});

test("redacted expired unavailable and future capture states disclose no payload or optional provenance", () => {
  for (const access of ["redacted", "expired", "unavailable", "future-access"]) {
    const detail = projectHistoryDetail({ run, attempts: [], capturedContentAccess: access, capsule,
      originalEffectProvenance: { state: access, attemptId: attempt.attemptId, build: attempt.build, executor: attempt.executor } });
    assert.equal(Object.hasOwn(detail, "capsule"), false);
    assert.deepEqual(detail.originalEffectProvenance, { state: access });
  }
});

test("the original effect producer never becomes the newer recovery worker", () => {
  const value = structuredClone(original);
  const old = value.originalEffectProvenance.build.applicationVersion;
  value.attempts.push({ ...attempt, build: { ...attempt.build, applicationVersion: "new-resolver" } });
  const detail = projectHistoryDetail(value);
  assert.equal(detail.originalEffectProvenance.build.applicationVersion, old);
  assert.notEqual(detail.originalEffectProvenance.build.applicationVersion, "new-resolver");
});

test("attempts preserve actual lossless progress unknown totals build and independent cleanup facts", () => {
  const value = { ...attempt, businessCompletion: "committed", businessOutcome: "succeeded", callbackEntered: true, callbackSettled: true,
    cleanupSucceeded: false, progress: { completed: "9007199254740993", privateMarker: "private" },
    build: { ...attempt.build, privateMarker: "private" }, executor: { ...attempt.executor, privateMarker: "private" }, privateMarker: "private" };
  const projected = projectHistoryAttempt(value);
  assert.equal(projected.callbackEntered, true);
  assert.equal(projectHistoryAttempt({ ...value, callbackEntered: false }).callbackEntered, false);
  const legacy = { ...value }; delete legacy.callbackEntered;
  assert.equal(Object.hasOwn(projectHistoryAttempt(legacy), "callbackEntered"), false);
  assert.equal(projected.callbackSettled, true);
  assert.equal(projected.cleanupSucceeded, false);
  assert.equal(projected.progress.completed, "9007199254740993");
  assert.equal(Object.hasOwn(projected.progress, "total"), false);
  assert.equal(JSON.stringify(projected).includes("privateMarker"), false);
  assert.equal(projected.build.handlerId, attempt.build.handlerId);
});

test("event payload and source settings require explicit allowed access without rewriting source identity", () => {
  const event = { applicationId: capsule.trigger.applicationId, triggerId: capsule.trigger.triggerId, eventId: capsule.eventId,
    occurredAtUtc: run.createdAtUtc, receivedAtUtc: run.createdAtUtc, contract: { name: "event.input", version: 1, privateMarker: "private" },
    producer: capsule.producer, payloadJson: '{"private payload":true}', sourceSettings: capsule.jobSettings, payloadAccess: "redacted" };
  const hidden = projectHistoryEvent(event);
  assert.equal(hidden.applicationId, capsule.trigger.applicationId);
  assert.equal(Object.hasOwn(hidden, "payloadJson"), false);
  assert.equal(Object.hasOwn(hidden, "sourceSettings"), false);
  assert.equal(JSON.stringify(hidden).includes("privateMarker"), false);
  assert.equal(projectHistoryEvent({ ...event, payloadAccess: "allowed" }).payloadJson, event.payloadJson);
});

test("observed age unknown states and omitted cancellation remain observations rather than live success", () => {
  const time = "2026-11-28T10:00:00.0000000Z";
  assert.equal(historyAge(time, Date.parse("2026-11-28T12:00:00Z")), "2 hours ago");
  assert.equal(historyAge(undefined), "Not reported");
  assert.match(historyAge(time, Date.parse("2026-11-28T09:00:00Z")), /ahead/);
  assert.equal(historyLabel("outcomeUnknown"), "Original outcome unknown");
  assert.equal(historyLabel("__proto__"), "Reported __proto__");
  assert.equal(historyLabel("future-outcome"), "Reported future-outcome");
  const value = { ...run }; delete value.cancellationRequested;
  assert.equal(Object.hasOwn(projectHistoryRun(value), "cancellationRequested"), false);
});

test("history query transport rejects invalid bytes before normalization on native and public Job paths", () => {
  for (const path of ["/api/portal/applications/application/scheduler/runs", "/api/portal/applications/application/scheduler/events/source/trigger/event/runs/",
    "/applications/application/jobs/details", "/applications/application/jobs/details/"]) {
    assert.throws(() => validateSchedulerRequestTransport("GET", `${path}?executionScope=%FF`));
    assert.throws(() => validateSchedulerRequestTransport("GET", `${path}?job=%ED%A0%80`));
    assert.doesNotThrow(() => validateSchedulerRequestTransport("GET", `${path}?job=%EF%BF%BD%25`));
  }
  assert.doesNotThrow(() => validateSchedulerRequestTransport("GET", "/api/portal/applications/application/rule-engine?job=%FF"));
});
