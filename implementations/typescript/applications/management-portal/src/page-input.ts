import { isCursor, isOperationKey, isOrderedInteger, isUtf8Text, isUuid } from "@cislib/management-client";

export type PageInput = Record<string, string | string[] | undefined>;
export interface ReportedJobSelection {
  readonly registration?: string; readonly report?: string; readonly scope?: string; readonly job?: string;
  readonly resource?: string; readonly mode?: string; readonly cursor?: string; readonly instanceCursor?: string; readonly view?: string;
}

export function reportedJobSelection(input: PageInput): ReportedJobSelection | undefined {
  const fields = ["registration", "report", "scope", "job", "resource", "mode", "cursor", "instanceCursor", "view"] as const;
  if (!validRouteParameters(input, fields)) { return undefined; }
  const target: ReportedJobSelection = Object.fromEntries(fields.flatMap(name => {
    const value = parameter(input, name); return value === undefined ? [] : [[name, value]];
  }));
  if (!isUtf8Text(target.scope, 256) || !isUtf8Text(target.job, 128)
    || target.resource !== undefined && !isUtf8Text(target.resource, target.view === "history" ? 256 : 512)
    || target.mode !== undefined && !isUtf8Text(target.mode, 128)
    || target.cursor !== undefined && !isCursor(target.cursor)
    || target.instanceCursor !== undefined && !isCursor(target.instanceCursor)) { return undefined; }
  if (target.view === "history") {
    return target.registration === undefined && target.report === undefined && target.mode === undefined ? target : undefined;
  }
  return isUuid(target.registration) && isOrderedInteger(target.report) ? target : undefined;
}
export function validApplicationId(value: string) { return isUuid(value); }
/** URL state selects a view; native authorization is performed again for every data read. */
export function parameter(input: PageInput, name: string): string | undefined {
  const value = input[name];
  if (typeof value !== "string" || value.length === 0 || value.length > 2048 || /[\u0000-\u001f\u007f-\u009f]/u.test(value)) { return undefined; }
  return value;
}
/** Duplicate or malformed selectors must not become missing optional parameters. */
export function validRouteParameters(input: PageInput, names: readonly string[]): boolean {
  return names.every(name => input[name] === undefined || parameter(input, name) !== undefined);
}
/** Slugs are cosmetic. Legacy UUID paths remain exact; readable paths require their retained UUID query selector. */
export function applicationSelection(path: string, input: PageInput): string | undefined {
  if (!validRouteParameters(input, ["applicationId"])) { return undefined; }
  const selected = parameter(input, "applicationId");
  if (selected !== undefined && !validApplicationId(selected)) { return undefined; }
  if (validApplicationId(path)) { return selected === undefined || selected === path ? path : undefined; }
  return validCosmeticSlug(path) ? selected : undefined;
}
export function configurationSelection(applicationPath: string, configurationPath: string, input: PageInput, legacy = false): {
  readonly applicationId: string; readonly configurationId: string; readonly schemaVersion: string;
} | undefined {
  if (!validRouteParameters(input, ["applicationId", "configurationId", "schemaVersion"])) { return undefined; }
  const applicationId = applicationSelection(applicationPath, input), selected = parameter(input, "configurationId");
  const configurationId = legacy ? selected === undefined || selected === configurationPath ? configurationPath : undefined
    : validCosmeticSlug(configurationPath) ? selected : undefined;
  const schemaVersion = parameter(input, "schemaVersion");
  return applicationId !== undefined && isOperationKey(configurationId) && isOrderedInteger(schemaVersion)
    ? { applicationId, configurationId, schemaVersion } : undefined;
}
function validCosmeticSlug(value: string): boolean {
  return [...value].length <= 80 && /^[\p{L}\p{N}]+(?:-[\p{L}\p{N}]+)*$/u.test(value);
}
export function listContext(input: PageInput) {
  const fromQuery = parameter(input, "fromQuery");
  const fromEnvironment = parameter(input, "fromEnvironment");
  const fromCursor = parameter(input, "fromCursor");
  return { ...(fromQuery === undefined ? {} : { fromQuery }), ...(fromEnvironment === undefined ? {} : { fromEnvironment }), ...(fromCursor === undefined ? {} : { fromCursor }) };
}
