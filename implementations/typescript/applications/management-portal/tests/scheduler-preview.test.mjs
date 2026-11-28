import test from "node:test";
import assert from "node:assert/strict";
import { currentSchedulerPreview, schedulerCalendarPreviewBody, schedulerPreviewCommand, schedulerTriggerDraftKey, schedulerMappingIssues, schedulerOccurrenceLabel } from "../src/scheduler-preview-model.ts";
import { seedSchedulerEditor, selectSchedulerJob, selectSchedulerTrigger } from "../src/scheduler-editor-model.ts";
import { schedulerKey } from "../src/scheduler-model.ts";
import { ProtectedStateOwner } from "../src/protected-state.ts";
import { CommandReceiptStore } from "../src/command-receipts.ts";
import { decodeScheduler } from "@cislib/management-client";

const app = "11111111-1111-4111-8111-111111111111";
const key = { ownerApplication: "CountryData", kind: "job", executionScope: "cache", definitionId: "refresh", definitionVersion: "1" };
const trigger = { applicationId: app, triggerId: "22222222-2222-4222-8222-222222222222", revision: "1", eTag: '"source"', state: "enabled",
  changedAtUtc: "time", configuredBy: { kind: "application", issuer: "issuer", subject: "subject" },
  definition: { name: "Morning source", provider: { ...key, kind: "triggerProvider", definitionId: "calendar" } } };
const settings = { applicationId: app, configurationId: "cache.settings", schemaVersion: "1", releaseId: "33333333-3333-4333-8333-333333333333", assignmentGeneration: "2" };
const draft = { ...selectSchedulerTrigger(selectSchedulerJob(seedSchedulerEditor(), key), trigger), name: "Morning cache refresh", jobConfiguration: settings,
  resourceValue: "europe", mappings: [{ targetPath: "/Count", kind: "constant", constantJson: "9007199254740993" }] };

test("whole-task preview carries exact current private candidates without altering deployed selections or authored number tokens", () => {
  const jobJson = '{\n  "Maximum": 9007199254740993.0001\n}';
  const triggerJson = '{"calendar":{"form":"weekly","localTime":"09:00:00","timeZoneId":"Europe/Malta","weekdays":["Monday","Tuesday"]}}';
  const before = JSON.stringify(draft);
  const command = schedulerPreviewCommand(draft, undefined, {
    job: { key: schedulerKey(key), payloadJson: jobJson },
    trigger: { key: schedulerTriggerDraftKey(draft.trigger), payloadJson: triggerJson }
  });
  assert.equal(command.candidateJobPayloadJson, jobJson);
  assert.equal(command.candidateTriggerPayloadJson, triggerJson);
  assert.deepEqual(command.definition.jobConfiguration, settings);
  assert.equal(command.definition.inputMappings[0].constantJson, "9007199254740993");
  assert.equal(command.taskId, undefined);
  assert.equal(JSON.stringify(draft), before);
});

test("a candidate from another Job version or source cannot enter a different Task preview", () => {
  assert.throws(() => schedulerPreviewCommand(selectSchedulerJob(draft, { ...key, definitionVersion: "2" }), undefined,
    { job: { key: schedulerKey(key), payloadJson: "{}" } }), /different definition/u);
  assert.throws(() => schedulerPreviewCommand(selectSchedulerTrigger(draft, { ...trigger, triggerId: "44444444-4444-4444-8444-444444444444" }), undefined,
    { trigger: { key: schedulerTriggerDraftKey(draft.trigger), payloadJson: "{}" } }), /different configured source/u);
});

test("a saved Task preview preserves its original identity and a clean preview carries no unpublished payload", () => {
  const taskId = "55555555-5555-4555-8555-555555555555";
  const command = schedulerPreviewCommand(draft, taskId, {});
  assert.equal(command.taskId, taskId);
  assert.equal("candidateJobPayloadJson" in command, false);
  assert.equal("candidateTriggerPayloadJson" in command, false);
});

test("the local Weekly Calendar preview encodes the supported command request and rejects invalid candidates before transport", async () => {
  const calendar = { form: "weekly", missedRunPolicy: "skip", localTime: "09:00:00.0000000", timeZoneId: "Europe/Malta", weekdays: [1, 2, 3, 4, 5] };
  const fromUtc = "2026-11-28T00:00:00.0000000Z", original = JSON.stringify(calendar);
  const body = await schedulerCalendarPreviewBody(calendar, fromUtc);
  assert.deepEqual(await decodeScheduler("SchedulerCalendarPreviewCommand", body, "request"), { commandVersion: 1, calendar, fromUtc, count: 5 });
  assert.equal(JSON.stringify(calendar), original, "Encoding an evaluator request cannot rewrite the private Calendar candidate.");
  await assert.rejects(schedulerCalendarPreviewBody({ ...calendar, weekdays: ["Monday"] }, fromUtc));
  await assert.rejects(schedulerCalendarPreviewBody({ ...calendar, delayMs: "1000" }, fromUtc));
  await assert.rejects(schedulerCalendarPreviewBody(calendar, fromUtc, 0));
});

test("an unavailable or failed same-target preview retry cannot reuse old validation and preserves the original command for recovery", async () => {
  for (const mode of ["unavailable", "failed"]) {
    const now = 1800000000000, taskId = "55555555-5555-4555-8555-555555555555";
    const context = { operatorId: "a".repeat(64), serviceAssociation: "b".repeat(64), sessionAssociation: "c".repeat(64), expiresAtMs: now + 600000 };
    let stored = null, createdKeys = 0;
    const receipts = new CommandReceiptStore({ context, now: () => now, createKey: () => { createdKeys++; return "66666666-6666-4666-8666-666666666666"; },
      storage: () => ({ getItem: () => stored, setItem: (_key, value) => { stored = value; }, removeItem: () => { stored = null; } }) });
    const owner = new ProtectedStateOwner({ context, receipts, now: () => now });
    owner.selectTarget({ requestKey: `/api/portal/applications/${app}/scheduler/tasks/preview#${taskId}/4`, applicationId: app });
    const prepared = receipts.prepare({ family: "management.scheduler.task.write", target: { applicationId: app, taskId } });
    assert.equal(prepared.kind, "prepared");
    await owner.request(async () => ({ state: "ready", context, value: { generation: 4, task: { valid: true, draftDigest: "earlier-native-preview" } } }));
    assert.equal(currentSchedulerPreview(owner.view).value.task.valid, true);
    let release;
    const held = new Promise(resolve => { release = resolve; });
    const retry = owner.request(async () => {
      await held;
      if (mode === "failed") { throw new Error("Preview transport failed."); }
      return { state: "unavailable", context };
    });
    assert.equal(owner.view.state, "loading");
    assert.equal(owner.view.snapshot.value.task.valid, true, "The owner may retain a dated observation while the same-target request runs.");
    assert.equal(currentSchedulerPreview(owner.view), undefined, "A pending preview cannot expose the earlier success as current Task validation.");
    release();
    if (mode === "failed") { await assert.rejects(retry, /Preview transport failed/u); } else { await retry; }
    assert.equal(owner.view.state, "stale"); assert.equal(owner.view.pendingRequests, 0);
    assert.equal(currentSchedulerPreview(owner.view), undefined, "A stale success cannot enable the Task Save validation gate.");
    assert.equal(receipts.load().receipts[0].key, prepared.receipt.key);
    const recovered = await receipts.recover(prepared.receipt, async original => {
      assert.equal(original.key, prepared.receipt.key);
      return { key: original.key, disposition: "applied", originalCompletion: "committed" };
    });
    assert.equal(recovered.kind, "settled"); assert.equal(recovered.value.key, prepared.receipt.key);
    assert.equal(createdKeys, 1, "Preview failure and original lookup never manufacture a replacement command identity.");
    await owner.request(async () => ({ state: "ready", context, value: { generation: 4, task: { valid: true, draftDigest: "fresh-native-preview" } } }));
    assert.equal(currentSchedulerPreview(owner.view).value.task.draftDigest, "fresh-native-preview");
    const earlierResult = currentSchedulerPreview(owner.view);
    const originalTarget = owner.view.target;
    owner.selectTarget({ ...originalTarget, requestKey: originalTarget.requestKey + "/another-candidate" });
    owner.selectTarget(originalTarget);
    assert.equal(earlierResult.value.task.valid, true);
    assert.equal(currentSchedulerPreview(owner.view), undefined, "Returning to an earlier candidate key cannot revive detached preview output after its owner was invalidated.");
  }
});

test("collapsed invocation mappings retain native mapping and resource problems without inventing validation", () => {
  const issues = [
    { path: "definition.inputMappings[0]", code: "invalid", message: "Choose a required input." },
    { path: "definition", code: "management.scheduler.resource_invalid", message: "Choose a resource." },
    { path: "/Reason", code: "management.scheduler.required_input_missing", message: "Supply the required invocation value." },
    { path: "jobConfiguration", code: "management.scheduler.configuration_pending", message: "Owner adoption pending." }
  ];
  assert.deepEqual(schedulerMappingIssues(undefined), []);
  assert.deepEqual(schedulerMappingIssues({ issues }), issues.slice(0, 3));
});

test("native UTC occurrences display the selected Malta time through both daylight-saving seasons", () => {
  const calendar = { form: "weekly", timeZoneId: "Europe/Malta", localTime: "09:00:00", weekdays: ["Monday"], missedEventPolicy: "skip" };
  assert.match(schedulerOccurrenceLabel("2026-01-12T08:00:00.0000000Z", calendar), /09:00:00/u);
  assert.match(schedulerOccurrenceLabel("2026-07-13T07:00:00.0000000Z", calendar), /09:00:00/u);
  const original = "2026-01-12T08:00:00.0000000Z";
  assert.equal(schedulerOccurrenceLabel(original, { ...calendar, timeZoneId: "Owner/Unavailable" }), `${original} (local time unavailable)`);
});
