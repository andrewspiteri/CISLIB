import type { ConfigurationShape, FormDescription, FormFieldHint, FormGroup, SchedulerCalendar } from "@cislib/management-client";
import { configurationDraftLimits, configurationFields, configurationNumberToken, configurationStringValue, omitConfigurationValue, setConfigurationValue } from "./configuration-draft.ts";
import type { ConfigurationField } from "./configuration-draft.ts";
import type { ConfigurationCommandObservation } from "./configuration-command-results.ts";

export interface PresentedConfigurationField extends ConfigurationField {
  readonly label: string; readonly editor: string; readonly readOnly: boolean; readonly hint?: FormFieldHint; readonly groupId?: string;
}
export interface ConfigurationFormGroup { readonly id?: string; readonly label?: string; readonly fields: readonly PresentedConfigurationField[]; }
export interface ConfigurationForm {
  readonly supported: boolean; readonly message?: string; readonly groups: readonly ConfigurationFormGroup[]; readonly fallback: boolean;
}
const editors = new Set(["text", "number", "boolean", "enum", "duration", "group", "calendar"]);
const durationUnits = new Set(["milliseconds", "seconds", "minutes", "hours", "days"]);

export function configurationMutationIdentity(value: ConfigurationCommandObservation | undefined): string | undefined {
  return value?.disposition === "applied" && value.originalCompletion === "committed" ? `${value.family}/${value.key}` : undefined;
}
export function configurationCandidatePayload(raw: string | undefined, dirty: boolean, available: boolean, busy: boolean, pendingFields: number): string | undefined {
  return dirty && available && !busy && pendingFields === 0 ? raw : undefined;
}

export function configurationPointer(path: readonly string[]): string {
  return "/" + path.map(part => part.replaceAll("~", "~0").replaceAll("/", "~1")).join("/");
}
function contains(parent: readonly string[], child: readonly string[]): boolean {
  return parent.length < child.length && parent.every((part, index) => child[index] === part);
}

/** Presentation comes only from the exact registered description. Value tokens remain in the existing draft owner. */
export function presentConfigurationForm(shape: ConfigurationShape, raw: string, description?: FormDescription): ConfigurationForm {
  const declared = configurationFields(shape, raw), hints = new Map<string, FormFieldHint>();
  const unsupported = (message: string): ConfigurationForm => ({ supported: false, message, groups: [], fallback: declared.fallback });
  const paths = new Map(declared.fields.map(field => [configurationPointer(field.path), field]));
  for (const hint of description?.fields ?? []) {
    const field = paths.get(hint.path);
    if (field === undefined || hints.has(hint.path)) { return unsupported("The registered form does not match this bounded Configuration schema."); }
    if (!editors.has(hint.editor)) { return unsupported(`The registered editor “${hint.editor}” is unsupported. The exact JSON draft is retained.`); }
    if (hint.lookupId !== undefined) { return unsupported("This registered form requires a named lookup that this editor does not support. No lookup URL is inferred."); }
    if (hint.editor === "duration" && (hint.unit === undefined || !durationUnits.has(hint.unit))) {
      return unsupported("The registered duration field has no supported declared unit.");
    }
    const compatible = hint.editor === "calendar" || hint.editor === "group" ? field.shape.kind === "object"
      : hint.editor === "duration" ? ["string", "number", "integer"].includes(field.shape.kind)
        : hint.editor === "number" ? ["number", "integer"].includes(field.shape.kind)
          : hint.editor === "boolean" ? field.shape.kind === "boolean"
            : hint.editor === "enum" ? field.shape.kind === "string" && field.shape.allowedValues !== undefined
              : field.shape.kind === "string";
    if (!compatible) { return unsupported("The registered editor does not match its structural field type."); }
    hints.set(hint.path, hint);
  }
  const calendars = declared.fields.filter(field => hints.get(configurationPointer(field.path))?.editor === "calendar");
  const fields = declared.fields.filter(field => !calendars.some(calendar => contains(calendar.path, field.path))).map((field, index) => {
    const hint = hints.get(configurationPointer(field.path));
    const groupId = hint?.groupId ?? declared.fields.filter(parent => contains(parent.path, field.path))
      .sort((left, right) => right.path.length - left.path.length).map(parent => hints.get(configurationPointer(parent.path))?.groupId).find(id => id !== undefined);
    const inheritedReadOnly = declared.fields.some(parent => contains(parent.path, field.path) && hints.get(configurationPointer(parent.path))?.readOnly === true);
    const editor = hint?.editor ?? (field.shape.kind === "object" ? "group" : field.shape.allowedValues !== undefined ? "enum"
      : field.shape.kind === "boolean" ? "boolean" : field.shape.kind === "number" || field.shape.kind === "integer" ? "number" : "text");
    return { field: { ...field, label: hint?.label ?? field.path.join(" / "), editor, readOnly: hint?.readOnly === true || inheritedReadOnly,
      ...(hint === undefined ? {} : { hint }), ...(groupId === undefined ? {} : { groupId }) }, index };
  });
  const groups: readonly FormGroup[] = [...description?.groups ?? []].sort((left, right) => (left.order ?? 0) - (right.order ?? 0));
  const ordered = (id?: string) => fields.filter(item => item.field.groupId === id)
    .sort((left, right) => (left.field.hint?.order ?? 0) - (right.field.hint?.order ?? 0) || left.index - right.index).map(item => item.field);
  const ungrouped = ordered();
  return { supported: true, groups: [...(ungrouped.length === 0 ? [] : [{ fields: ungrouped }]),
    ...groups.map(group => ({ id: group.id, label: group.label, fields: ordered(group.id) }))], fallback: declared.fallback && (calendars.length === 0
      || fields.some(item => ["array", "dictionary"].includes(item.field.shape.kind)
        || item.field.shape.kind === "object" && item.field.path.length >= configurationDraftLimits.maximumFormDepth)
      || declared.fields.length >= configurationDraftLimits.maximumControls) };
}

/** A duration is edited in its declared source unit; no floating-point conversion or normalization takes place. */
export function configurationDurationToken(kind: string, text: string): string {
  configurationNumberToken(text);
  return kind === "string" ? JSON.stringify(text) : text;
}
export function configurationDurationText(field: ConfigurationField): string {
  return field.shape.kind === "string" ? configurationStringValue(field.rawValue) : field.rawValue === "null" ? "" : field.rawValue ?? "";
}

export function supportedCalendarForms(shape: ConfigurationShape): readonly string[] {
  const fields = new Map(shape.members?.map(member => [member.name, member.shape]));
  const declared = fields.get("form")?.allowedValues;
  return ["daily", "weekly", "fixedDelay"].filter(form => (declared === undefined || declared.includes(form))
    && (form === "fixedDelay" ? fields.has("delayMs") : fields.has("localTime") && fields.has("timeZoneId") && (form !== "weekly" || fields.has("weekdays"))));
}
export function calendarLocalTimeToken(text: string): string {
  const match = /^(\d{2}):(\d{2})(?::(\d{2})(?:\.(\d{1,7}))?)?$/u.exec(text);
  if (match === null || Number(match[1]) > 23 || Number(match[2]) > 59 || Number(match[3] ?? "0") > 59) {
    throw new TypeError("Use a local time such as 09:00, with optional seconds and up to seven fractional digits.");
  }
  return JSON.stringify(`${match[1]}:${match[2]}:${match[3] ?? "00"}.${(match[4] ?? "").padEnd(7, "0")}`);
}
export function calendarConfigurationValue(shape: ConfigurationShape, raw: string, path: readonly string[]): Record<string, unknown> | undefined {
  const value = configurationFields(shape, raw).fields.find(field => configurationPointer(field.path) === configurationPointer(path))?.rawValue;
  if (value === undefined || value === "null") { return undefined; }
  const parsed: unknown = JSON.parse(value);
  return typeof parsed === "object" && parsed !== null && !Array.isArray(parsed) ? parsed as Record<string, unknown> : undefined;
}
const nullableCalendarMembers = new Set(["delayMs", "initialDelayMs", "localTime", "timeZoneId", "weekdays", "maximumCatchUp", "catchUpWindowMs"]);
const calendarMemberKinds = new Map([
  ["form", "string"], ["missedRunPolicy", "string"], ["delayMs", "string"], ["initialDelayMs", "string"],
  ["localTime", "string"], ["timeZoneId", "string"], ["weekdays", "array"], ["maximumCatchUp", "integer"],
  ["catchUpWindowMs", "string"], ["runImmediately", "boolean"], ["failurePolicy", "string"]
]);

/** Only the explicit nullable owner form translates known optional nulls into absent preview DTO members. Source bytes never change. */
export function calendarCandidate(shape: ConfigurationShape, raw: string, path: readonly string[], description?: FormDescription): SchedulerCalendar | undefined {
  const source = calendarConfigurationValue(shape, raw, path);
  const fields = configurationFields(shape, raw).fields;
  const registered = fields.find(field => configurationPointer(field.path) === configurationPointer(path))?.shape;
  if (source === undefined || registered === undefined) { return undefined; }
  const nullableOwnerForm = description?.fields.some(hint => hint.path === configurationPointer(path) && hint.editor === "calendar" && hint.lookupId === undefined) === true;
  const members = new Map(registered.members?.map(member => [member.name, member]));
  const value: Record<string, unknown> = {};
  for (const [name, item] of Object.entries(source)) {
    const kind = calendarMemberKinds.get(name), declared = members.get(name);
    if (kind === undefined || declared === undefined || declared.shape.kind !== kind) { return undefined; }
    if (item === null) {
      if (nullableOwnerForm && nullableCalendarMembers.has(name) && !declared.required && declared.shape.nullable) { continue; }
      return undefined;
    }
    if (kind === "array") {
      const token = fields.find(field => configurationPointer(field.path) === configurationPointer([...path, name]))?.rawValue;
      if (!Array.isArray(item) || item.length === 0 || item.length > 7 || new Set(item).size !== item.length
        || item.some(day => typeof day !== "number" || !Number.isInteger(day) || day < 0 || day > 6)
        || token === undefined || !/^\[\s*[0-6](?:\s*,\s*[0-6])*\s*\]$/u.test(token)) { return undefined; }
    } else if (kind === "integer") {
      const token = fields.find(field => configurationPointer(field.path) === configurationPointer([...path, name]))?.rawValue;
      if (typeof item !== "number" || !Number.isInteger(item) || token === undefined || !/^(?:[1-9][0-9]{0,3}|10000)$/u.test(token)) { return undefined; }
    } else if (typeof item !== kind) { return undefined; }
    value[name] = item;
  }
  if (!["daily", "weekly", "fixedDelay"].includes(String(value.form))
    || !supportedCalendarForms(registered).includes(String(value.form))
    || !["skip", "runLatestOnce", "catchUpBounded"].includes(String(value.missedRunPolicy))) { return undefined; }
  const declaredPolicies = registered.members?.find(member => member.name === "missedRunPolicy")?.shape.allowedValues;
  if (declaredPolicies !== undefined && !declaredPolicies.includes(String(value.missedRunPolicy))) { return undefined; }
  if (value.form === "fixedDelay" ? typeof value.delayMs !== "string"
    : typeof value.localTime !== "string" || typeof value.timeZoneId !== "string" || value.timeZoneId.length === 0
      || value.form === "weekly" && (!Array.isArray(value.weekdays) || value.weekdays.length === 0)) { return undefined; }
  if (value.missedRunPolicy === "catchUpBounded" && (typeof value.maximumCatchUp !== "number" || typeof value.catchUpWindowMs !== "string")) { return undefined; }
  return value as unknown as SchedulerCalendar;
}
function clearCalendarMembers(raw: string, path: readonly string[], names: readonly string[], shape?: ConfigurationShape): string {
  let result = raw;
  for (const name of names) {
    const declared = shape?.members?.find(member => member.name === name);
    result = nullableCalendarMembers.has(name) && declared?.required === false && declared.shape.nullable
      ? setConfigurationValue(result, [...path, name], "null") : omitConfigurationValue(result, [...path, name]);
  }
  return result;
}
/** Nullable inactive owner fields explicitly mask inherited defaults; legacy nonnullable fields retain omission. */
export function selectCalendarForm(raw: string, path: readonly string[], form: string, shape?: ConfigurationShape): string {
  let result = setConfigurationValue(raw, [...path, "form"], JSON.stringify(form));
  result = clearCalendarMembers(result, path, form === "fixedDelay" ? ["localTime", "timeZoneId", "weekdays", "maximumCatchUp", "catchUpWindowMs"]
    : ["delayMs", "initialDelayMs", ...(form === "daily" ? ["weekdays"] : [])], shape);
  if (shape === undefined || shape.members?.some(member => member.name === "runImmediately")) {
    result = setConfigurationValue(result, [...path, "runImmediately"], "false");
  }
  if (shape === undefined || shape.members?.some(member => member.name === "failurePolicy")) {
    result = setConfigurationValue(result, [...path, "failurePolicy"], '"pause"');
  }
  if (form === "fixedDelay") { result = setConfigurationValue(result, [...path, "missedRunPolicy"], '"skip"'); }
  return result;
}
export function selectCalendarMissedPolicy(raw: string, path: readonly string[], policy: string, shape?: ConfigurationShape): string {
  const result = setConfigurationValue(raw, [...path, "missedRunPolicy"], JSON.stringify(policy));
  return policy === "catchUpBounded" ? result : clearCalendarMembers(result, path, ["maximumCatchUp", "catchUpWindowMs"], shape);
}
