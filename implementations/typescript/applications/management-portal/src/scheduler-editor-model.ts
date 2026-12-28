import type { CapabilityKey, SchedulerInputMapping, SchedulerSettingsSelection, SchedulerTask, SchedulerTaskDraft,
  SchedulerTrigger, SchedulerTriggerReference } from "@cislib/management-client";
import { schedulerDraft, schedulerKey, schedulerSettings, schedulerTriggerChoiceSupported } from "./scheduler-model.ts";

export interface SchedulerEditorDraft {
  readonly name: string; readonly enabled: boolean; readonly baselineETag?: string;
  readonly job?: CapabilityKey; readonly trigger?: SchedulerTriggerReference;
  readonly triggerType?: { readonly applicationId: string; readonly provider: CapabilityKey };
  readonly jobConfiguration?: SchedulerSettingsSelection; readonly triggerConfiguration?: SchedulerSettingsSelection;
  readonly resourceKind: "constant" | "field"; readonly resourceValue: string;
  readonly mappings: readonly SchedulerInputMapping[]; readonly executionProfileId: string;
  readonly retry?: SchedulerTaskDraft["retry"]; readonly executionSettings?: SchedulerTaskDraft["executionSettings"];
  readonly isolatedJobs: readonly { readonly key: string; readonly selection?: SchedulerSettingsSelection }[];
  readonly isolatedMappings: readonly { readonly key: string; readonly mappings: readonly SchedulerInputMapping[] }[];
}
export function seedSchedulerEditor(task?: SchedulerTask): SchedulerEditorDraft {
  const value = task === undefined ? undefined : schedulerDraft(task.definition);
  return { name: value?.name ?? "", enabled: value?.enabled ?? false, ...(task === undefined ? {} : { baselineETag: task.eTag }),
    ...(value?.job === undefined ? {} : { job: value.job }), ...(value?.trigger === undefined ? {} : { trigger: value.trigger }),
    ...(value?.jobConfiguration === undefined ? {} : { jobConfiguration: value.jobConfiguration }),
    ...(value?.triggerConfiguration === undefined ? {} : { triggerConfiguration: value.triggerConfiguration }),
    resourceKind: value?.resource.kind === "field" ? "field" : "constant",
    resourceValue: value?.resource.kind === "field" ? value.resource.eventPath ?? "" : value?.resource.constant ?? "",
    mappings: value?.inputMappings ?? [], executionProfileId: value?.executionProfileId ?? "app-default",
    ...(value?.retry === undefined ? {} : { retry: value.retry }), ...(value?.executionSettings === undefined ? {} : { executionSettings: value.executionSettings }),
    isolatedJobs: [], isolatedMappings: [] };
}
function pair(job?: CapabilityKey, trigger?: SchedulerTriggerReference): string {
  return JSON.stringify([job === undefined ? null : schedulerKey(job), trigger?.applicationId ?? null, trigger?.triggerId ?? null]);
}
export function selectSchedulerJob(value: SchedulerEditorDraft, job: CapabilityKey): SchedulerEditorDraft {
  const jobs = value.job === undefined ? value.isolatedJobs : [...value.isolatedJobs.filter(item => item.key !== schedulerKey(value.job!)),
    { key: schedulerKey(value.job), ...(value.jobConfiguration === undefined ? {} : { selection: value.jobConfiguration }) }];
  const previous = pair(value.job, value.trigger), next = pair(job, value.trigger);
  const mappings = [...value.isolatedMappings.filter(item => item.key !== previous), { key: previous, mappings: value.mappings }];
  const selected = jobs.find(item => item.key === schedulerKey(job))?.selection;
  const { jobConfiguration: _retired, ...rest } = value;
  return { ...rest, job, ...(selected === undefined ? {} : { jobConfiguration: schedulerSettings(selected) }),
    mappings: mappings.find(item => item.key === next)?.mappings ?? [], isolatedJobs: jobs, isolatedMappings: mappings };
}
export function selectSchedulerTrigger(value: SchedulerEditorDraft, trigger: SchedulerTrigger): SchedulerEditorDraft {
  if (!schedulerTriggerChoiceSupported(trigger)) { return value; }
  const selected = { applicationId: trigger.applicationId, triggerId: trigger.triggerId };
  const previous = pair(value.job, value.trigger), next = pair(value.job, selected);
  const mappings = [...value.isolatedMappings.filter(item => item.key !== previous), { key: previous, mappings: value.mappings }];
  const { triggerConfiguration: _retired, ...rest } = value;
  return { ...rest, trigger: selected, triggerType: { applicationId: trigger.applicationId, provider: trigger.definition.provider }, ...(trigger.definition.configuration === undefined ? {} : { triggerConfiguration: schedulerSettings(trigger.definition.configuration) }),
    mappings: mappings.find(item => item.key === next)?.mappings ?? [], isolatedMappings: mappings };
}
/** A type is a local authoring choice, never an executable source reference. */
export function selectSchedulerTriggerType(value: SchedulerEditorDraft, applicationId: string, provider: CapabilityKey): SchedulerEditorDraft {
  if (value.triggerType?.applicationId === applicationId && schedulerKey(value.triggerType.provider) === schedulerKey(provider)) { return value; }
  return { ...clearSchedulerTrigger(value), triggerType: { applicationId, provider } };
}
export function clearSchedulerTriggerType(value: SchedulerEditorDraft): SchedulerEditorDraft {
  const { triggerType: _type, ...rest } = clearSchedulerTrigger(value);
  return rest;
}
export function clearSchedulerJob(value: SchedulerEditorDraft): SchedulerEditorDraft {
  const previous = pair(value.job, value.trigger);
  const { job: _job, jobConfiguration: _settings, ...rest } = value;
  return { ...rest, mappings: [], isolatedJobs: value.job === undefined ? value.isolatedJobs : [...value.isolatedJobs.filter(item => item.key !== schedulerKey(value.job!)),
    { key: schedulerKey(value.job), ...(value.jobConfiguration === undefined ? {} : { selection: value.jobConfiguration }) }],
    isolatedMappings: [...value.isolatedMappings.filter(item => item.key !== previous), { key: previous, mappings: value.mappings }] };
}
export function clearSchedulerTrigger(value: SchedulerEditorDraft): SchedulerEditorDraft {
  const previous = pair(value.job, value.trigger);
  const { trigger: _source, triggerConfiguration: _settings, ...rest } = value;
  return { ...rest, mappings: [], isolatedMappings: [...value.isolatedMappings.filter(item => item.key !== previous),
    { key: previous, mappings: value.mappings }] };
}
export function schedulerEditorDefinition(value: SchedulerEditorDraft): SchedulerTaskDraft {
  if (value.job === undefined || value.trigger === undefined || value.jobConfiguration === undefined) {
    throw new TypeError("Select the exact configured trigger, registered Job and deployed Job settings.");
  }
  return { name: value.name, enabled: value.enabled, job: value.job, trigger: value.trigger,
    resource: value.resourceKind === "constant" ? { kind: "constant", constant: value.resourceValue } : { kind: "field", eventPath: value.resourceValue },
    inputMappings: value.mappings, jobConfiguration: value.jobConfiguration, executionProfileId: value.executionProfileId,
    ...(value.triggerConfiguration === undefined ? {} : { triggerConfiguration: value.triggerConfiguration }),
    ...(value.retry === undefined ? {} : { retry: value.retry }), ...(value.executionSettings === undefined ? {} : { executionSettings: value.executionSettings }) };
}
