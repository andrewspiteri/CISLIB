import type { CapabilityDefinition, CapabilityKey, ConfigurationShape, MessageContract, SchedulerActor, SchedulerCalendar,
  SchedulerCallResult, SchedulerExecutionIdentity, SchedulerOperationResult, SchedulerSettingsSelection, SchedulerTask,
  SchedulerTaskDraft, SchedulerTaskPreview, SchedulerTrigger, SchedulerTriggerProviderChoice } from "@cislib/management-client";
import { isOperationKey, isUuid } from "@cislib/management-client";
import type { CommandReceiptIntent } from "./command-receipts.ts";

export type SchedulerIntent = Extract<CommandReceiptIntent, { readonly family:
  "management.scheduler.trigger.write" | "management.scheduler.task.write" | "management.scheduler.run.write" }>;
export interface SchedulerOperationObservation {
  readonly family: SchedulerIntent["family"]; readonly target: SchedulerIntent["target"]; readonly key: string;
  readonly disposition: "applied" | "rejected" | "conflict" | "notCommitted" | "unresolved";
  readonly original?: SchedulerOperationResult; readonly code?: string;
  readonly transport: { readonly kind: string; readonly status?: number; readonly cleanupSucceeded: boolean; readonly mutationUncertain: boolean };
  readonly recoveryUnavailable?: boolean;
}
export const schedulerKey = (key: CapabilityKey): string => JSON.stringify([key.ownerApplication, key.kind,
  key.executionScope, key.definitionId, key.definitionVersion]);
export const schedulerTriggerKey = (trigger: Pick<SchedulerTrigger, "applicationId" | "triggerId">): string => JSON.stringify([trigger.applicationId, trigger.triggerId]);
export const schedulerTriggerChoiceSupported = (trigger: SchedulerTrigger): boolean => trigger.definition.provider.kind === "triggerProvider";
export const schedulerProviderChoiceKey = (choice: SchedulerTriggerProviderChoice): string => JSON.stringify([choice.applicationId, schedulerKey(choice.definition.key)]);
export function projectSchedulerProviderChoice(choice: SchedulerTriggerProviderChoice): SchedulerTriggerProviderChoice {
  return { applicationId: choice.applicationId, definition: projectSchedulerDefinition(choice.definition) };
}
export function projectSchedulerKey(key: CapabilityKey): CapabilityKey {
  return { ownerApplication: key.ownerApplication, kind: key.kind, executionScope: key.executionScope,
    definitionId: key.definitionId, definitionVersion: key.definitionVersion };
}
export const schedulerContract = (value: MessageContract): MessageContract => ({ name: value.name, version: value.version });
export function schedulerSettings(value: SchedulerSettingsSelection): SchedulerSettingsSelection {
  return { applicationId: value.applicationId, configurationId: value.configurationId, schemaVersion: value.schemaVersion,
    releaseId: value.releaseId, assignmentGeneration: value.assignmentGeneration };
}
export function schedulerActor(value: SchedulerActor): SchedulerActor {
  return { kind: value.kind, issuer: value.issuer, subject: value.subject, ...pick(value, "displayName"),
    ...pick(value, "application"), ...pick(value, "environment") };
}
export function schedulerIdentity(value: SchedulerExecutionIdentity): SchedulerExecutionIdentity {
  return { application: value.application, environment: value.environment, issuer: value.issuer,
    subject: value.subject, bindingId: value.bindingId, profileId: value.profileId };
}
export function schedulerShape(value: ConfigurationShape): ConfigurationShape {
  return { kind: value.kind, nullable: value.nullable,
    ...(value.members === undefined ? {} : { members: value.members.map(member => ({ name: member.name,
      required: member.required, shape: schedulerShape(member.shape) })) }),
    ...(value.element === undefined ? {} : { element: schedulerShape(value.element) }),
    ...(value.allowedValues === undefined ? {} : { allowedValues: [...value.allowedValues] }) };
}
export function schedulerCalendar(value: SchedulerCalendar): SchedulerCalendar {
  return { form: value.form, missedRunPolicy: value.missedRunPolicy, ...pick(value, "delayMs"), ...pick(value, "localTime"),
    ...pick(value, "timeZoneId"), ...pick(value, "maximumCatchUp"), ...pick(value, "catchUpWindowMs"),
    ...pick(value, "initialDelayMs"), ...pick(value, "runImmediately"), ...pick(value, "failurePolicy"),
    ...(value.weekdays === undefined ? {} : { weekdays: [...value.weekdays] }) };
}
/** Explicit authorized metadata for editing; future native additions never become browser fields. */
export function projectSchedulerDefinition(value: CapabilityDefinition): CapabilityDefinition {
  return { key: projectSchedulerKey(value.key), displayName: value.displayName, supportedOperations: [...value.supportedOperations],
    ...pick(value, "description"), ...pick(value, "categoryId"),
    ...(value.configurationContract === undefined ? {} : { configurationContract: { configurationId: value.configurationContract.configurationId,
      schemaVersion: value.configurationContract.schemaVersion, shape: schedulerShape(value.configurationContract.shape) } }),
    ...(value.inputContract === undefined ? {} : { inputContract: schedulerContract(value.inputContract) }),
    ...(value.eventContract === undefined ? {} : { eventContract: schedulerContract(value.eventContract) }),
    ...(value.resultSummaryContract === undefined ? {} : { resultSummaryContract: schedulerContract(value.resultSummaryContract) }),
    ...(value.inputShape === undefined ? {} : { inputShape: schedulerShape(value.inputShape) }),
    ...(value.eventShape === undefined ? {} : { eventShape: schedulerShape(value.eventShape) }),
    ...(value.resultSummaryShape === undefined ? {} : { resultSummaryShape: schedulerShape(value.resultSummaryShape) }),
    ...(value.executionSupport === undefined ? {} : { executionSupport: {
      currentContract: schedulerContract(value.executionSupport.currentContract),
      supportedStarts: value.executionSupport.supportedStarts.map(schedulerContract),
      supportedRecoveries: value.executionSupport.supportedRecoveries.map(schedulerContract),
      ...pick(value.executionSupport, "operationName"),
      ...(value.executionSupport.checkpointContract === undefined ? {} : { checkpointContract: schedulerContract(value.executionSupport.checkpointContract) }),
      ...(value.executionSupport.originalResultContract === undefined ? {} : { originalResultContract: schedulerContract(value.executionSupport.originalResultContract) })
    } }),
    ...(value.form === undefined ? {} : { form: { fields: value.form.fields.map(field => ({ path: field.path, editor: field.editor,
      label: field.label, ...pick(field, "description"), ...pick(field, "groupId"), ...pick(field, "order"),
      ...pick(field, "unit"), ...pick(field, "readOnly"), ...pick(field, "lookupId") })),
      ...(value.form.groups === undefined ? {} : { groups: value.form.groups.map(group => ({ id: group.id, label: group.label, ...pick(group, "order") })) }),
      ...(value.form.lookups === undefined ? {} : { lookups: value.form.lookups.map(lookup => ({ id: lookup.id,
        ownerApplication: lookup.ownerApplication, executionScope: lookup.executionScope, lookupName: lookup.lookupName,
        contract: schedulerContract(lookup.contract) })) }) } }) };
}
export function schedulerDraft(value: SchedulerTaskDraft): SchedulerTaskDraft {
  return { name: value.name, trigger: { applicationId: value.trigger.applicationId, triggerId: value.trigger.triggerId },
    job: projectSchedulerKey(value.job), resource: { kind: value.resource.kind, ...pick(value.resource, "constant"),
      ...pick(value.resource, "eventPath"), ...pick(value.resource, "parametersJson"),
      ...(value.resource.resolver === undefined ? {} : { resolver: schedulerContract(value.resource.resolver) }) },
    inputMappings: value.inputMappings.map(mapping => ({ targetPath: mapping.targetPath, kind: mapping.kind,
      ...pick(mapping, "sourcePath"), ...pick(mapping, "constantJson"), ...pick(mapping, "parametersJson"),
      ...(mapping.transformation === undefined ? {} : { transformation: schedulerContract(mapping.transformation) }) })),
    jobConfiguration: schedulerSettings(value.jobConfiguration), ...pick(value, "enabled"), ...pick(value, "executionProfileId"),
    ...(value.triggerConfiguration === undefined ? {} : { triggerConfiguration: schedulerSettings(value.triggerConfiguration) }),
    ...(value.retry === undefined ? {} : { retry: { enabled: value.retry.enabled, maximumAttempts: value.retry.maximumAttempts,
      initialDelayMs: value.retry.initialDelayMs, maximumDelayMs: value.retry.maximumDelayMs } }),
    ...(value.executionSettings === undefined ? {} : { executionSettings: { idleDelayTicks: value.executionSettings.idleDelayTicks,
      maximumDrainTicks: value.executionSettings.maximumDrainTicks, acquisitionRetryDelayTicks: value.executionSettings.acquisitionRetryDelayTicks,
      ...pick(value.executionSettings, "timeoutTicks") } }) };
}
export function projectSchedulerTask(value: SchedulerTask): SchedulerTask {
  return { applicationId: value.applicationId, taskId: value.taskId, desiredRevision: value.desiredRevision,
    ...pick(value, "activeRevision"), eTag: value.eTag, definition: schedulerDraft(value.definition), state: value.state,
    configuredBy: schedulerActor(value.configuredBy), changedAtUtc: value.changedAtUtc, ...pick(value, "waitingReason"),
    ...(value.actions === undefined ? {} : { actions: value.actions.map(action => ({ operationId: action.operationId,
      supported: action.supported, allowed: action.allowed, ...pick(action, "reasonCode") })) }),
    ...(value.activeSnapshot === undefined ? {} : { activeSnapshot: { revision: value.activeSnapshot.revision,
      definition: schedulerDraft(value.activeSnapshot.definition), configuredBy: schedulerActor(value.activeSnapshot.configuredBy),
      changedAtUtc: value.activeSnapshot.changedAtUtc } }) };
}
export function projectSchedulerTrigger(value: SchedulerTrigger): SchedulerTrigger {
  return { applicationId: value.applicationId, triggerId: value.triggerId, revision: value.revision, eTag: value.eTag,
    definition: { name: value.definition.name, provider: projectSchedulerKey(value.definition.provider), ...pick(value.definition, "enabled"),
      ...(value.definition.configuration === undefined ? {} : { configuration: schedulerSettings(value.definition.configuration) }) },
    state: value.state, configuredBy: schedulerActor(value.configuredBy), changedAtUtc: value.changedAtUtc, ...pick(value, "waitingReason"),
    ...(value.calendar === undefined ? {} : { calendar: schedulerCalendar(value.calendar) }),
    ...(value.actions === undefined ? {} : { actions: value.actions.map(action => ({ operationId: action.operationId,
      supported: action.supported, allowed: action.allowed, ...pick(action, "reasonCode") })) }) };
}
export function projectSchedulerPreview(value: SchedulerTaskPreview): SchedulerTaskPreview {
  return { valid: value.valid, issues: value.issues.map(issue => ({ path: issue.path, code: issue.code, message: issue.message })),
    affectedTasks: value.affectedTasks.map(task => ({ applicationId: task.applicationId, taskId: task.taskId, name: task.name, revision: task.revision })),
    impactFullyDisclosed: value.impactFullyDisclosed, nextOccurrencesUtc: [...value.nextOccurrencesUtc], activationState: value.activationState,
    ...pick(value, "draftDigest"), ...pick(value, "taskETag"), ...pick(value, "triggerETag"),
    ...(value.definition === undefined ? {} : { definition: schedulerDraft(value.definition) }),
    ...(value.preconditions === undefined ? {} : { preconditions: value.preconditions.map(schedulerSettings) }),
    ...(value.inheritedExecutionIdentity === undefined ? {} : { inheritedExecutionIdentity: schedulerIdentity(value.inheritedExecutionIdentity) }) };
}
export function schedulerObject(intent: SchedulerIntent): string {
  return "taskId" in intent.target ? intent.target.taskId : "triggerId" in intent.target ? intent.target.triggerId : intent.target.runId;
}
export function projectSchedulerOperation(call: SchedulerCallResult<SchedulerOperationResult>, intent: SchedulerIntent, key: string): SchedulerOperationObservation {
  if (!isUuid(intent.target.applicationId) || !isUuid(schedulerObject(intent)) || !isOperationKey(key)) { throw new TypeError("Select the exact original Scheduler operation."); }
  const base = { family: intent.family, target: intent.target, key, transport: { kind: call.kind, cleanupSucceeded: call.cleanupSucceeded,
    mutationUncertain: call.mutationUncertain, ...(call.status === undefined ? {} : { status: call.status }) } };
  const value = call.value ?? call.problem?.result;
  const scope = `management.scheduler.v1/${intent.family}/${intent.target.applicationId}/${schedulerObject(intent)}/management.actor.v1.`;
  if (value === undefined) { return { ...base, disposition: "unresolved", ...pick(call, "code") }; }
  if (value.operation.name !== intent.family || value.operation.key !== key || !value.operation.scope.startsWith(scope)
    || !/^[a-f0-9]{64}$/u.test(value.operation.scope.slice(scope.length))
    || value.result !== undefined && (value.result.applicationId !== intent.target.applicationId || value.result.objectId !== schedulerObject(intent))) {
    return { ...base, disposition: "unresolved", code: "portal.scheduler.original_mismatch" };
  }
  const original: SchedulerOperationResult = { operation: { name: value.operation.name, scope: value.operation.scope, key: value.operation.key },
    resultSource: value.resultSource, originalCompletion: value.originalCompletion,
    ...(value.result === undefined ? {} : { result: { commandVersion: value.result.commandVersion, kind: value.result.kind,
      decision: value.result.decision, code: value.result.code, decidedAtUtc: value.result.decidedAtUtc,
      applicationId: value.result.applicationId, objectId: value.result.objectId, ...pick(value.result, "revision"),
      ...pick(value.result, "eTag"), ...pick(value.result, "runId"), ...pick(value.result, "attemptId") } }),
    ...(value.rejection === undefined ? {} : { rejection: { code: value.rejection.code, message: value.rejection.message } }),
    ...(value.attemptCompletion === undefined ? {} : { attemptCompletion: { outcome: value.attemptCompletion.outcome,
      cleanupSucceeded: value.attemptCompletion.cleanupSucceeded, ...(value.attemptCompletion.cleanupCodes === undefined ? {}
        : { cleanupCodes: [...value.attemptCompletion.cleanupCodes] }) } }) };
  const knownKind = (intent.family === "management.scheduler.task.write" ? ["taskCreated", "taskUpdated", "taskActivated", "taskStateChanged", "manualRunAdmitted"]
    : intent.family === "management.scheduler.trigger.write" ? ["triggerCreated", "triggerUpdated", "triggerStateChanged"] : ["cancellationRequested"]).includes(original.result?.kind ?? "");
  const decision = original.result;
  const disposition = original.originalCompletion === "notCommitted" ? "notCommitted" : original.originalCompletion !== "committed"
    || !["prepared", "replayed", "found"].includes(original.resultSource) ? "unresolved"
    : knownKind && decision?.decision === "applied" ? "applied" : decision?.decision === "rejected" || original.rejection !== undefined
      ? (decision?.code ?? original.rejection?.code)?.includes("precondition") ? "conflict" : "rejected" : "unresolved";
  return { ...base, disposition, original, ...(call.problem?.code === undefined ? {} : { code: call.problem.code }) };
}
export function schedulerOperationResolved(value: SchedulerOperationObservation | undefined): boolean {
  return value !== undefined && value.disposition !== "unresolved";
}
export function schedulerOperationClean(value: SchedulerOperationObservation | undefined): boolean {
  return value?.disposition === "applied" && value.transport.cleanupSucceeded && value.original?.originalCompletion === "committed"
    && value.original.attemptCompletion?.cleanupSucceeded !== false;
}
export function mergeSchedulerOperation(previous: SchedulerOperationObservation | undefined, current: SchedulerOperationObservation): SchedulerOperationObservation {
  return previous !== undefined && previous.key === current.key && previous.family === current.family
    && JSON.stringify(previous.target) === JSON.stringify(current.target) && schedulerOperationResolved(previous)
    && !schedulerOperationResolved(current) ? { ...previous, transport: current.transport, recoveryUnavailable: true } : current;
}
function pick<T extends object, K extends keyof T>(value: T, key: K): { [P in K]?: Exclude<T[P], undefined> } {
  return value[key] === undefined ? {} : { [key]: value[key] } as { [P in K]?: Exclude<T[P], undefined> };
}
