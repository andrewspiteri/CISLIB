import type { SchedulerCalendar, SchedulerTaskPreview, SchedulerTaskPreviewCommand } from "@cislib/management-client";
import { encodeScheduler } from "@cislib/management-client";
import type { SchedulerEditorDraft } from "./scheduler-editor-model.ts";
import { schedulerEditorDefinition } from "./scheduler-editor-model.ts";
import { schedulerKey } from "./scheduler-model.ts";
import type { ProtectedSnapshot, ProtectedView } from "./protected-state.ts";

export interface SchedulerPreviewCandidate {
  readonly key: string;
  readonly payloadJson: string;
}

/** A retained earlier preview is not current validation while its retry is loading or after that retry fails. */
export function currentSchedulerPreview<T>(view: Pick<ProtectedView<T>, "state" | "snapshot">): ProtectedSnapshot<T> | undefined {
  return view.state === "ready" ? view.snapshot : undefined;
}

/** Validate and encode the actual request DTO before the native Calendar preview transport is opened. */
export async function schedulerCalendarPreviewBody(calendar: SchedulerCalendar, fromUtc: string, count = 5): Promise<string> {
  const body = await encodeScheduler("SchedulerCalendarPreviewCommand", { commandVersion: 1, calendar, fromUtc, count }, "request");
  return new TextDecoder().decode(body);
}

export function schedulerTriggerDraftKey(value: SchedulerEditorDraft["trigger"]): string | undefined {
  return value === undefined ? undefined : JSON.stringify([value.applicationId, value.triggerId]);
}

/** Candidate values belong to the same exact definition/source as this Task draft. They never select or deploy settings. */
export function schedulerPreviewCommand(value: SchedulerEditorDraft, taskId: string | undefined, candidates: {
  readonly job?: SchedulerPreviewCandidate | undefined;
  readonly trigger?: SchedulerPreviewCandidate | undefined;
}): SchedulerTaskPreviewCommand {
  if (candidates.job !== undefined && (value.job === undefined || candidates.job.key !== schedulerKey(value.job))) {
    throw new TypeError("The local Job settings belong to a different definition. Select and review the current Job settings.");
  }
  if (candidates.trigger !== undefined && candidates.trigger.key !== schedulerTriggerDraftKey(value.trigger)) {
    throw new TypeError("The local Trigger settings belong to a different configured source. Select and review the current Trigger settings.");
  }
  return {
    commandVersion: 1,
    definition: schedulerEditorDefinition(value),
    ...(taskId === undefined ? {} : { taskId }),
    ...(candidates.job === undefined ? {} : { candidateJobPayloadJson: candidates.job.payloadJson }),
    ...(candidates.trigger === undefined ? {} : { candidateTriggerPayloadJson: candidates.trigger.payloadJson })
  };
}

export function schedulerMappingIssues(preview: SchedulerTaskPreview | undefined) {
  return preview?.issues.filter(issue => /(?:input|mapping|resource)/iu.test(issue.path)
    || /\.(?:mapper|input|required_input|resource)_/u.test(issue.code)) ?? [];
}

/** Presentation only: recurrence remains the native evaluator's decision. */
export function schedulerOccurrenceLabel(instant: string, calendar: SchedulerCalendar): string {
  try {
    return new Intl.DateTimeFormat("en-GB", {
      dateStyle: "medium", timeStyle: "long", timeZone: calendar.timeZoneId ?? "UTC"
    }).format(new Date(instant));
  } catch (error) {
    if (!(error instanceof RangeError)) { throw error; }
    return `${instant} (local time unavailable)`;
  }
}
