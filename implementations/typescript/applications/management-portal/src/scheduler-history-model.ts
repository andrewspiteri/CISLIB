import { decodeScheduler, isCursor, isUuid } from "@cislib/management-client";
import type { SchedulerAttempt, SchedulerCapturedSettings, SchedulerEffectProvenance, SchedulerEvent,
  SchedulerHistoryQuery, SchedulerProgress, SchedulerRun, SchedulerRunCapsule, SchedulerRunDetail,
  WorkerBuildReference } from "@cislib/management-client";
import { projectSchedulerKey, schedulerActor, schedulerContract, schedulerIdentity, schedulerSettings } from "./scheduler-model.ts";
import { jobDetailsRoute } from "./portal-routes.ts";

/** Attempt telemetry is optional; absence never becomes a zero total or successful cleanup. */
export interface HistoryAttempt extends SchedulerAttempt { readonly progress?: SchedulerProgress; }
export interface HistoryRunDetail {
  readonly run: SchedulerRun;
  readonly capturedContentAccess: string;
  readonly capsule?: SchedulerRunCapsule;
  readonly originalEffectProvenance?: SchedulerEffectProvenance;
}

function optional<T extends object, K extends keyof T>(value: T, names: readonly K[]): Partial<Pick<T, K>> {
  return Object.fromEntries(names.flatMap(name => value[name] === undefined ? [] : [[name, value[name]]])) as Partial<Pick<T, K>>;
}
export function historyBuild(value: WorkerBuildReference): WorkerBuildReference {
  return { applicationVersion: value.applicationVersion, buildId: value.buildId, handlerId: value.handlerId,
    ...optional(value, ["sourceRevision"]) };
}
function capturedSettings(value: SchedulerCapturedSettings): SchedulerCapturedSettings {
  return { selection: schedulerSettings(value.selection), payloadJson: value.payloadJson, sha256: value.sha256 };
}
export function projectHistoryRun(value: SchedulerRun): SchedulerRun {
  return { applicationId: value.applicationId, runId: value.runId, taskId: value.taskId, taskRevision: value.taskRevision,
    trigger: { applicationId: value.trigger.applicationId, triggerId: value.trigger.triggerId }, eventId: value.eventId,
    job: projectSchedulerKey(value.job), resourceId: value.resourceId, state: value.state, createdAtUtc: value.createdAtUtc,
    attemptCount: value.attemptCount,
    ...optional(value, ["businessOutcome", "completedAtUtc", "waitingReason", "cancellationRequested", "scheduledAtUtc",
      "nextAttemptAtUtc", "correlationId", "causationId", "workerWaitingReason", "workerWaitingRegistrationId", "workerWaitingReceivedAtUtc"]),
    ...(value.actions === undefined ? {} : { actions: value.actions.map(action => ({ operationId: action.operationId,
      supported: action.supported, allowed: action.allowed, ...optional(action, ["reasonCode"]) })) }) };
}
export function projectHistoryAttempt(value: HistoryAttempt): HistoryAttempt {
  return { runId: value.runId, attemptId: value.attemptId, number: value.number, role: value.role, state: value.state,
    admittedAtUtc: value.admittedAtUtc, build: historyBuild(value.build), executor: schedulerIdentity(value.executor),
    registrationId: value.registrationId, effectivePolicy: value.effectivePolicy, sequence: value.sequence,
    ...optional(value, ["enteredAtUtc", "settledAtUtc", "businessCompletion", "callbackEntered", "callbackSettled", "cleanupSucceeded",
      "summaryJson", "acquisitionId", "durationMs", "businessOutcome", "observedAtUtc", "receivedAtUtc", "reportedInstanceId", "admissionKind"]),
    ...(value.progress === undefined ? {} : { progress: optional(value.progress, ["completed", "total", "message"]) }) };
}
function projectCapsule(value: SchedulerRunCapsule): SchedulerRunCapsule {
  return { runId: value.runId, applicationId: value.applicationId, taskId: value.taskId, taskRevision: value.taskRevision,
    trigger: { applicationId: value.trigger.applicationId, triggerId: value.trigger.triggerId }, eventId: value.eventId,
    job: projectSchedulerKey(value.job), resourceId: value.resourceId, inputEnvelopeJson: value.inputEnvelopeJson,
    executionSettings: { idleDelayTicks: value.executionSettings.idleDelayTicks, maximumDrainTicks: value.executionSettings.maximumDrainTicks,
      acquisitionRetryDelayTicks: value.executionSettings.acquisitionRetryDelayTicks, ...optional(value.executionSettings, ["timeoutTicks"]) },
    executionContract: schedulerContract(value.executionContract), originalOperation: { operationName: value.originalOperation.operationName,
      requestedScope: value.originalOperation.requestedScope, key: value.originalOperation.key }, jobSettings: capturedSettings(value.jobSettings),
    executionIdentity: schedulerIdentity(value.executionIdentity), configuredBy: schedulerActor(value.configuredBy), producer: schedulerActor(value.producer),
    ...(value.triggerSettings === undefined ? {} : { triggerSettings: capturedSettings(value.triggerSettings) }),
    ...(value.requestedBy === undefined ? {} : { requestedBy: schedulerActor(value.requestedBy) }),
    ...(value.originalResultContract === undefined ? {} : { originalResultContract: schedulerContract(value.originalResultContract) }),
    ...(value.checkpointContract === undefined ? {} : { checkpointContract: schedulerContract(value.checkpointContract) }),
    ...optional(value, ["scheduledAtUtc", "eventOccurredAtUtc", "eventReceivedAtUtc", "correlationId", "causationId"]) };
}
export function projectHistoryDetail(value: SchedulerRunDetail): HistoryRunDetail {
  const provenance = value.originalEffectProvenance;
  return { run: projectHistoryRun(value.run), capturedContentAccess: value.capturedContentAccess,
    ...(value.capturedContentAccess !== "allowed" || value.capsule === undefined ? {} : { capsule: projectCapsule(value.capsule) }),
    ...(provenance === undefined ? {} : { originalEffectProvenance: provenance.state !== "established" ? { state: provenance.state }
      : { state: provenance.state, ...optional(provenance, ["attemptId"]),
        ...(provenance.build === undefined ? {} : { build: historyBuild(provenance.build) }),
        ...(provenance.executor === undefined ? {} : { executor: schedulerIdentity(provenance.executor) }) } }) };
}
export function projectHistoryEvent(value: SchedulerEvent): SchedulerEvent {
  return { applicationId: value.applicationId, triggerId: value.triggerId, eventId: value.eventId, occurredAtUtc: value.occurredAtUtc,
    receivedAtUtc: value.receivedAtUtc, contract: schedulerContract(value.contract), producer: schedulerActor(value.producer),
    payloadAccess: value.payloadAccess, ...optional(value, ["scheduledAtUtc", "correlationId", "causationId"]),
    ...(value.payloadAccess !== "allowed" ? {} : { ...optional(value, ["payloadJson"]),
      ...(value.sourceSettings === undefined ? {} : { sourceSettings: capturedSettings(value.sourceSettings) }) }) };
}

export const historyFilterNames = Object.freeze(["taskId", "executionScope", "jobId", "eventId", "triggerApplicationId", "triggerId",
  "resourceId", "fromUtc", "untilUtc", "state", "applicationVersion", "buildId", "executionContractName", "executionContractVersion"]);
export function historyOnly(query: URLSearchParams, names: readonly string[]): void {
  const seen = new Set<string>();
  for (const name of query.keys()) {
    if (!names.includes(name) || seen.has(name)) { throw new TypeError("Use one exact history selection."); }
    seen.add(name);
  }
}
export function historyPage(query: URLSearchParams, names: readonly string[] = [], pageSize = 25): { pageSize: number; cursor?: string } {
  historyOnly(query, [...names, "cursor"]);
  const cursor = query.get("cursor");
  if (cursor !== null && !isCursor(cursor)) { throw new TypeError("Restart history paging for this selection."); }
  if (!Number.isSafeInteger(pageSize) || pageSize < 1 || pageSize > 100) { throw new RangeError("Select a bounded history page."); }
  return { pageSize, ...(cursor === null ? {} : { cursor }) };
}
export async function readHistoryQuery(query: URLSearchParams, signal?: AbortSignal): Promise<SchedulerHistoryQuery> {
  historyPage(query, historyFilterNames);
  const value: Record<string, unknown> = {};
  for (const name of historyFilterNames) {
    if (name.startsWith("executionContract")) { continue; }
    const item = query.get(name);
    if (item !== null) { value[name] = item; }
  }
  const contract = query.get("executionContractName"), version = query.get("executionContractVersion");
  if (contract !== null || version !== null) {
    if (contract === null || version === null || !/^[1-9][0-9]{0,9}$/u.test(version)
      || BigInt(version) > 2147483647n) { throw new TypeError("Select one complete execution contract."); }
    value.executionContract = { name: contract, version: Number(version) };
  }
  try { return await decodeScheduler<SchedulerHistoryQuery>("SchedulerHistoryQuery", JSON.stringify(value), "request", {}, signal); }
  catch (error) {
    if (signal?.aborted) { throw error; }
    throw new TypeError("Use one complete native history selector and valid bounded filters.");
  }
}
/** Display only; age is not a cross-host execution duration or proof of worker liveness. */
export function historyAge(timestamp: string | undefined, now = Date.now()): string {
  if (timestamp === undefined) { return "Not reported"; }
  const age = now - Date.parse(timestamp);
  if (!Number.isFinite(age) || !Number.isFinite(now)) { return "Unknown age"; }
  if (age < 0) { return "Observation is ahead of this browser clock"; }
  if (age < 60000) { return "Less than a minute ago"; }
  if (age < 3600000) { return `${Math.floor(age / 60000)} minutes ago`; }
  if (age < 86400000) { return `${Math.floor(age / 3600000)} hours ago`; }
  return `${Math.floor(age / 86400000)} days ago`;
}
export function historyLabel(value: string | undefined): string {
  if (value === undefined) { return "Not reported"; }
  const labels: Readonly<Record<string, string>> = { pending: "Pending", admitted: "Admitted", running: "Running", retryPending: "Retry pending",
    succeeded: "Succeeded", failed: "Failed", cancelled: "Cancelled", outcomeUnknown: "Original outcome unknown", settled: "Settled",
    interrupted: "Interrupted", execution: "Execution", recovery: "Recovery", continuation: "Checkpoint continuation", committed: "Committed",
    notCommitted: "Not committed", unknown: "Unknown", allowed: "Available", redacted: "Redacted", expired: "Expired", unavailable: "Unavailable",
    established: "Established original producer", terminalReconciliation: "Original-result reconciliation", noCompatibleWorkerVersion: "No compatible worker version" };
  return Object.hasOwn(labels, value) ? labels[value]! : `Reported ${value}`;
}
export function historyEventSelection(applicationId: string, triggerId: string, eventId: string): void {
  if (![applicationId, triggerId, eventId].every(isUuid)) { throw new TypeError("Select the exact source event."); }
}
export function jobHistoryRoute(applicationId: string, executionScope: string, jobId: string, resourceId?: string): string {
  return jobDetailsRoute({ applicationId, target: { scope: executionScope, job: jobId, view: "history",
    ...(resourceId === undefined ? {} : { resource: resourceId }) } });
}
