import type { ConfigurationShape, SchedulerInputMapping, SchedulerRetryPolicy } from "@cislib/management-client";
import { captureConfigurationDraft, configurationNumberToken } from "./configuration-draft.ts";

export interface FriendlySchedulerInput {
  readonly targetPath: string;
  readonly label: string;
  readonly shape: ConfigurationShape;
  readonly state: "unset" | "constant" | "advanced";
  readonly rawJson?: string;
  readonly text?: string;
  readonly message?: string;
}
export interface FriendlySchedulerInputs {
  readonly fields: readonly FriendlySchedulerInput[];
  readonly advancedCount: number;
  readonly hasAdditionalFields: boolean;
}

/** The first-release UI opt-in is three total attempts; disabled is exactly one. */
export function normalizeSchedulerRetry(enabled: boolean, current?: SchedulerRetryPolicy): SchedulerRetryPolicy {
  const validTiming = current !== undefined && /^[1-9][0-9]{0,4}$/u.test(current.initialDelayMs)
    && /^[1-9][0-9]{0,4}$/u.test(current.maximumDelayMs)
    && Number(current.initialDelayMs) >= 5000 && Number(current.initialDelayMs) <= Number(current.maximumDelayMs)
    && Number(current.maximumDelayMs) <= 60000;
  const attempts = enabled && current?.enabled === true && Number.isInteger(current.maximumAttempts)
    && current.maximumAttempts >= 1 && current.maximumAttempts <= 16 ? current.maximumAttempts : 3;
  return { enabled, maximumAttempts: enabled ? attempts : 1,
    initialDelayMs: validTiming ? current.initialDelayMs : "5000", maximumDelayMs: validTiming ? current.maximumDelayMs : "60000" };
}

/** Required scalar arguments only; complex, optional and overlapping mappings stay in Advanced. */
export function readFriendlyMappings(shape: ConfigurationShape | undefined, mappings: readonly SchedulerInputMapping[]): FriendlySchedulerInputs {
  const declared: { readonly targetPath: string; readonly label: string; readonly shape: ConfigurationShape }[] = [];
  let hasAdditionalFields = false, visited = 0;
  function visit(current: ConfigurationShape, path: readonly string[], depth: number): void {
    if (++visited > 128 || depth > 4 || declared.length >= 64) { hasAdditionalFields = true; return; }
    if (current.kind === "object" && !current.nullable) {
      for (const member of current.members ?? []) {
        if (member.required) { visit(member.shape, [...path, member.name], depth + 1); }
        else { hasAdditionalFields = true; }
      }
    } else if (path.length > 0 && ["string", "number", "integer", "boolean"].includes(current.kind)) {
      declared.push({ targetPath: pointer(path), label: path.map(label).join(" / "), shape: current });
    } else { hasAdditionalFields = true; }
  }
  if (shape !== undefined) { visit(shape, [], 0); }
  const editable = new Set<number>();
  const fields = declared.map(field => {
    const related = mappings.map((mapping, index) => ({ mapping, index })).filter(item => overlaps(item.mapping.targetPath, field.targetPath));
    if (related.length === 0) { return { ...field, state: "unset" as const }; }
    const entry = related[0]!;
    if (related.length !== 1 || entry.mapping.targetPath !== field.targetPath || entry.mapping.kind !== "constant"
      || entry.mapping.constantJson === undefined || entry.mapping.sourcePath !== undefined || entry.mapping.transformation !== undefined
      || entry.mapping.parametersJson !== undefined) {
      return { ...field, state: "advanced" as const, message: "Supplied by an event field, transformation or overlapping mapping. Edit it in Advanced execution." };
    }
    try {
      const text = schedulerInputConstantText(field.shape, entry.mapping.constantJson);
      editable.add(entry.index);
      return { ...field, state: "constant" as const, rawJson: entry.mapping.constantJson, text };
    } catch {
      return { ...field, state: "advanced" as const, message: "The existing exact value needs Advanced execution. Its original mapping is retained." };
    }
  });
  return { fields, advancedCount: mappings.length - editable.size, hasAdditionalFields };
}

/** Validate a scalar token without converting numeric digits through JavaScript Number. */
export function schedulerInputConstantText(shape: ConfigurationShape, rawJson: string): string {
  if (new TextEncoder().encode(rawJson).length > 65536) { throw new TypeError("Keep this argument within the native input byte limit."); }
  captureConfigurationDraft('{"value":' + rawJson + "}");
  const token = rawJson.trim();
  if (token === "null") {
    if (!shape.nullable) { throw new TypeError("This argument does not allow null."); }
    return token;
  }
  if (shape.kind === "string") {
    const value: unknown = JSON.parse(token);
    if (typeof value !== "string" || shape.allowedValues !== undefined && !shape.allowedValues.includes(value)) {
      throw new TypeError("Choose a declared string value.");
    }
    return value;
  }
  if (shape.kind === "boolean" && (token === "true" || token === "false")) { return token; }
  if (shape.kind === "number" || shape.kind === "integer") {
    configurationNumberToken(token);
    if (shape.kind === "integer" && !/^-?(?:0|[1-9][0-9]*)$/u.test(token)) { throw new TypeError("Enter a whole JSON integer token."); }
    return token;
  }
  throw new TypeError("This argument requires Advanced execution.");
}

/** Change one unambiguous constant and retain every unrelated mapping and untouched token verbatim. */
export function setFriendlyMappingConstant(shape: ConfigurationShape | undefined, mappings: readonly SchedulerInputMapping[],
  targetPath: string, rawJson: string): readonly SchedulerInputMapping[] {
  const field = editableField(shape, mappings, targetPath);
  const text = schedulerInputConstantText(field.shape, rawJson);
  if (field.rawJson !== undefined && (field.rawJson.trim() === rawJson.trim()
    || field.shape.kind === "string" && field.text === text && field.rawJson.trim() !== "null" && rawJson.trim() !== "null")) { return mappings; }
  const index = mappings.findIndex(mapping => mapping.targetPath === targetPath);
  if (index < 0) {
    if (mappings.length >= 64) { throw new TypeError("The Task already has the maximum number of input mappings."); }
    return [...mappings, { targetPath, kind: "constant", constantJson: rawJson }];
  }
  return mappings.map((mapping, position) => position === index ? { ...mapping, constantJson: rawJson } : mapping);
}

/** Omission is explicit and can leave a required argument invalid until supplied again. */
export function removeFriendlyMapping(shape: ConfigurationShape | undefined, mappings: readonly SchedulerInputMapping[],
  targetPath: string): readonly SchedulerInputMapping[] {
  editableField(shape, mappings, targetPath);
  if (!mappings.some(mapping => mapping.targetPath === targetPath)) { return mappings; }
  return mappings.filter(mapping => mapping.targetPath !== targetPath);
}

function editableField(shape: ConfigurationShape | undefined, mappings: readonly SchedulerInputMapping[], targetPath: string): FriendlySchedulerInput {
  const field = readFriendlyMappings(shape, mappings).fields.find(candidate => candidate.targetPath === targetPath);
  if (field === undefined || field.state === "advanced") { throw new TypeError("Edit this exact mapping in Advanced execution."); }
  return field;
}
function pointer(path: readonly string[]): string { return "/" + path.map(part => part.replaceAll("~", "~0").replaceAll("/", "~1")).join("/"); }
function overlaps(left: string, right: string): boolean { return left === right || left.startsWith(right + "/") || right.startsWith(left + "/"); }
function label(name: string): string { return name.replace(/([a-z0-9])([A-Z])/gu, "$1 $2").replaceAll("_", " "); }
