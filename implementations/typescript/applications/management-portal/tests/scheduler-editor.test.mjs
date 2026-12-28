import test from "node:test";
import assert from "node:assert/strict";
import { clearSchedulerJob, clearSchedulerTrigger, clearSchedulerTriggerType, schedulerEditorDefinition, seedSchedulerEditor, selectSchedulerJob, selectSchedulerTrigger, selectSchedulerTriggerType } from "../src/scheduler-editor-model.ts";
import { mergeSchedulerOperation, projectSchedulerDefinition, projectSchedulerOperation, projectSchedulerProviderChoice, projectSchedulerTask, projectSchedulerTrigger, schedulerOperationClean,
  schedulerProviderChoiceKey, schedulerTriggerChoiceSupported, schedulerTriggerKey } from "../src/scheduler-model.ts";
import { schedulerRoute, validateSchedulerRequestTransport } from "../src/scheduler-routes.ts";

const app = "11111111-1111-4111-8111-111111111111", taskId = "22222222-2222-4222-8222-222222222222";
const triggerId = "33333333-3333-4333-8333-333333333333", releaseId = "44444444-4444-4444-8444-444444444444";
const key = { ownerApplication: "Billing", kind: "job", executionScope: "billing", definitionId: "invoice", definitionVersion: "1" };
const actor = { kind: "application", issuer: "issuer", subject: "subject" };
const settings = { applicationId: app, configurationId: "billing.settings", schemaVersion: "1", releaseId, assignmentGeneration: "9007199254740993" };
const source = { applicationId: app, triggerId, revision: "1", eTag: '"source"', state: "enabled", changedAtUtc: "time", configuredBy: actor,
  definition: { name: "Invoice source", provider: { ...key, kind: "triggerProvider", definitionId: "source" }, configuration: settings } };
const definition = { name: "Invoice reconciliation", enabled: true, trigger: { applicationId: app, triggerId }, job: key,
  resource: { kind: "constant", constant: "account-1" }, inputMappings: [{ targetPath: "/Amount", kind: "constant", constantJson: "9007199254740993.0001" }],
  jobConfiguration: settings, triggerConfiguration: settings, executionProfileId: "app-default" };
const task = { applicationId: app, taskId, eTag: '"task"', desiredRevision: "9007199254740993", activeRevision: "7", state: "pending",
  definition, configuredBy: actor, changedAtUtc: "time" };

test("a Trigger type remains a local choice and cannot substitute for a publisher-owned source", () => {
  const initial = seedSchedulerEditor(task);
  const local = selectSchedulerTriggerType(initial, app, source.definition.provider);
  assert.equal(local.trigger, undefined);
  assert.equal(local.triggerConfiguration, undefined);
  assert.deepEqual(local.triggerType, { applicationId: app, provider: source.definition.provider });
  assert.throws(() => schedulerEditorDefinition(local));
  assert.equal(selectSchedulerTriggerType(local, app, source.definition.provider), local);
  const published = selectSchedulerTrigger(local, source);
  assert.deepEqual(schedulerEditorDefinition(published), definition);
  assert.equal("triggerType" in schedulerEditorDefinition(published), false);
  const foreign = selectSchedulerTriggerType(published, releaseId, source.definition.provider);
  assert.equal(foreign.trigger, undefined);
  assert.deepEqual(foreign.mappings, []);
  const cleared = clearSchedulerTriggerType(foreign);
  assert.equal(cleared.triggerType, undefined);
  assert.equal(cleared.trigger, undefined);
});

test("clearing a Job retains the authored pair for an explicit exact reselection", () => {
  const initial = seedSchedulerEditor(task);
  const cleared = clearSchedulerJob(initial);
  assert.equal(cleared.job, undefined);
  assert.equal(cleared.jobConfiguration, undefined);
  assert.deepEqual(cleared.mappings, []);
  assert.deepEqual(selectSchedulerJob(cleared, key).mappings, initial.mappings);
  assert.deepEqual(selectSchedulerJob(cleared, key).jobConfiguration, settings);
});

test("changing exact Job version isolates settings and mappings and restores the original authored bytes", () => {
  const original = seedSchedulerEditor(task), other = { ...key, definitionVersion: "2" };
  const switched = selectSchedulerJob(original, other);
  assert.equal(switched.jobConfiguration, undefined);
  assert.deepEqual(switched.mappings, []);
  assert.throws(() => schedulerEditorDefinition(switched));
  const back = selectSchedulerJob({ ...switched, mappings: [{ targetPath: "/Different", kind: "constant", constantJson: "null" }] }, key);
  assert.deepEqual(back.jobConfiguration, settings);
  assert.equal(back.mappings[0].constantJson, "9007199254740993.0001");
  assert.equal(schedulerEditorDefinition(back).jobConfiguration.assignmentGeneration, "9007199254740993");
  assert.equal(back.baselineETag, '"task"');
});

test("changing source application or configured trigger cannot carry mappings into another source and preserves the earlier pair", () => {
  const original = seedSchedulerEditor(task);
  const cleared = clearSchedulerTrigger(original);
  assert.equal(cleared.trigger, undefined);
  assert.deepEqual(cleared.mappings, []);
  const other = { ...source, triggerId: "55555555-5555-4555-8555-555555555555" };
  const moved = selectSchedulerTrigger(cleared, other);
  assert.deepEqual(moved.mappings, []);
  const restored = selectSchedulerTrigger(moved, source);
  assert.deepEqual(restored.mappings, original.mappings);
  assert.equal(restored.triggerConfiguration.releaseId, releaseId);
});

test("globally selected publishers with the same Trigger UUID retain separate identities, mappings and Job settings", () => {
  const foreign = { ...source, applicationId: "55555555-5555-4555-8555-555555555555",
    definition: { name: "Catalogue publication completed", provider: { ...source.definition.provider, ownerApplication: "Catalogue" } } };
  assert.notEqual(schedulerTriggerKey(source), schedulerTriggerKey(foreign));
  const original = seedSchedulerEditor(task), switched = selectSchedulerTrigger(original, foreign);
  assert.deepEqual(switched.trigger, { applicationId: foreign.applicationId, triggerId });
  assert.equal(switched.triggerConfiguration, undefined);
  assert.deepEqual(switched.job, original.job);
  assert.deepEqual(switched.jobConfiguration, original.jobConfiguration);
  assert.equal(switched.name, original.name);
  assert.deepEqual(switched.mappings, []);
  const foreignMapped = { ...switched, mappings: [{ targetPath: "/Reason", kind: "field", sourcePath: "/Reason" }] };
  const restored = selectSchedulerTrigger(foreignMapped, source);
  assert.deepEqual(restored.mappings, original.mappings);
  assert.deepEqual(restored.triggerConfiguration, settings);
  assert.deepEqual(selectSchedulerTrigger(restored, foreign).mappings, foreignMapped.mappings);
  assert.deepEqual(schedulerEditorDefinition(foreignMapped).trigger, switched.trigger);
});

test("global provider choices preserve their publisher and project only trusted public definition fields", () => {
  const provider = { key: source.definition.provider, displayName: "Published events", supportedOperations: ["inspect"], privateNative: "secret" };
  const choice = { applicationId: app, definition: provider, publisherCredential: "secret" };
  const projected = projectSchedulerProviderChoice(choice);
  assert.deepEqual(projected, { applicationId: app, definition: projectSchedulerDefinition(provider) });
  assert.equal(JSON.stringify(projected).includes("secret"), false);
  assert.notEqual(schedulerProviderChoiceKey(choice), schedulerProviderChoiceKey({ ...choice, applicationId: releaseId }));
  assert.notEqual(schedulerProviderChoiceKey(choice), schedulerProviderChoiceKey({ ...choice, definition: { ...provider, key: { ...provider.key, definitionVersion: "2" } } }));
});

test("unknown provider kinds remain observable without changing the selected Task or its exact draft", () => {
  const original = seedSchedulerEditor(task);
  assert.equal(schedulerTriggerChoiceSupported(source), true);
  for (const kind of ["futureProvider", "job", "ruleEngine"]) {
    const observed = projectSchedulerTrigger({ ...source, definition: { ...source.definition, provider: { ...source.definition.provider, kind } } });
    assert.equal(observed.definition.provider.kind, kind);
    assert.equal(schedulerTriggerChoiceSupported(observed), false);
    assert.equal(selectSchedulerTrigger(original, observed), original);
    assert.deepEqual(schedulerEditorDefinition(original), definition);
  }
});

test("isolated authored drafts are not silently evicted after sixteen selections", () => {
  let value = seedSchedulerEditor(task);
  for (let index = 2; index <= 20; index++) { value = selectSchedulerJob(value, { ...key, definitionVersion: String(index) }); }
  const restored = selectSchedulerJob(value, key);
  assert.equal(restored.mappings[0].constantJson, "9007199254740993.0001");
  assert.deepEqual(restored.jobConfiguration, settings);
});

test("editor projections preserve desired versus active identity and recursively omit future private fields", () => {
  const projected = projectSchedulerTask({ ...task, privateCredential: "root secret", configuredBy: { ...actor, accessToken: "actor secret" },
    definition: { ...definition, job: { ...key, privateNative: "key secret" }, jobConfiguration: { ...settings, password: "settings secret" },
      resource: { ...definition.resource, privateResolver: "resource secret" } } });
  assert.equal(projected.desiredRevision, "9007199254740993");
  assert.equal(projected.activeRevision, "7");
  assert.equal(projected.definition.inputMappings[0].constantJson, "9007199254740993.0001");
  for (const secret of ["root secret", "actor secret", "key secret", "settings secret", "resource secret"]) { assert.equal(JSON.stringify(projected).includes(secret), false); }
  const registered = projectSchedulerDefinition({ key, displayName: "Invoice", supportedOperations: ["inspect"], inputContract: { name: "input", version: 1, secret: "contract secret" },
    inputShape: { kind: "object", nullable: false, members: [{ name: "Amount", required: true, shape: { kind: "number", nullable: false, defaultJson: "shape secret" } }] },
    form: { fields: [{ path: "/Amount", editor: "number", label: "Amount", script: "form secret" }] } });
  for (const secret of ["contract secret", "shape secret", "form secret"]) { assert.equal(JSON.stringify(registered).includes(secret), false); }
});

const intent = { family: "management.scheduler.task.write", target: { applicationId: app, taskId } };
const original = { operation: { name: intent.family, key: "original-key", scope: `management.scheduler.v1/${intent.family}/${app}/${taskId}/management.actor.v1.${"a".repeat(64)}` },
  originalCompletion: "committed", resultSource: "found", result: { commandVersion: 1, kind: "taskUpdated", decision: "applied", code: "ok",
    decidedAtUtc: "time", applicationId: app, objectId: taskId, revision: "8" }, attemptCompletion: { outcome: "notCommitted", cleanupSucceeded: true } };
const call = value => ({ kind: "http", status: 200, value, cleanupSucceeded: true, mutationUncertain: false });

test("a clean original commit remains known when a later lookup is unavailable and a first NotFound stays unresolved", () => {
  const known = projectSchedulerOperation(call(original), intent, "original-key");
  assert.equal(schedulerOperationClean(known), true);
  const missing = projectSchedulerOperation({ kind: "http", status: 404, cleanupSucceeded: true, mutationUncertain: false }, intent, "original-key");
  assert.equal(missing.disposition, "unresolved");
  const combined = mergeSchedulerOperation(known, missing);
  assert.equal(combined.disposition, "applied");
  assert.equal(combined.recoveryUnavailable, true);
  assert.equal(combined.original.result.revision, "8");
  const incompleteLookup = projectSchedulerOperation({ kind: "unavailable", cleanupSucceeded: false, mutationUncertain: false }, intent, "original-key");
  const retained = mergeSchedulerOperation(known, incompleteLookup);
  assert.equal(retained.original.result.revision, "8");
  assert.equal(retained.disposition, "applied");
  assert.equal(retained.transport.cleanupSucceeded, false);
  assert.equal(schedulerOperationClean(retained), false);
});

test("original mismatch unsupported decisions and unconfirmed cleanup cannot advance the next step", () => {
  const wrong = projectSchedulerOperation(call({ ...original, result: { ...original.result, objectId: releaseId } }), intent, "original-key");
  assert.equal(wrong.disposition, "unresolved");
  assert.equal(projectSchedulerOperation(call({ ...original, result: { ...original.result, kind: "futureApplied" } }), intent, "original-key").disposition, "unresolved");
  const unclean = projectSchedulerOperation({ ...call(original), cleanupSucceeded: false }, intent, "original-key");
  assert.equal(unclean.disposition, "applied");
  assert.equal(schedulerOperationClean(unclean), false);
  const rejected = projectSchedulerOperation(call({ ...original, result: { ...original.result, decision: "rejected", code: "management.scheduler.precondition_failed" } }), intent, "original-key");
  assert.equal(rejected.disposition, "conflict");
});

test("Task routes keep exact UUIDs and raw transport rejects malformed UTF8 while preserving literal replacement characters and percent", () => {
  const route = schedulerRoute({ applicationId: app, applicationName: "Billing Service", taskId, create: true });
  assert.match(route, /billing-service\/scheduled-tasks/u);
  assert.equal(new URL(route, "https://portal.invalid").searchParams.get("taskId"), taskId);
  assert.throws(() => schedulerRoute({ applicationId: app, create: true }));
  const path = `/api/portal/applications/${app}/scheduler/definition`;
  assert.throws(() => validateSchedulerRequestTransport("GET", path + "?definitionId=%FF"));
  assert.throws(() => validateSchedulerRequestTransport("GET", path + "?executionScope=%ED%A0%80"));
  assert.throws(() => validateSchedulerRequestTransport("GET", `/api/portal/applications/${app}/scheduler/available-triggers?cursor=%FF`));
  assert.throws(() => validateSchedulerRequestTransport("GET", `/api/portal/applications/${app}/scheduler/available-trigger-providers?cursor=%ED%A0%80`));
  assert.doesNotThrow(() => validateSchedulerRequestTransport("GET", path + "?definitionId=%EF%BF%BD%25"));
  assert.doesNotThrow(() => validateSchedulerRequestTransport("GET", "/api/portal/applications/other/rule-engine?definitionId=%FF"));
});
