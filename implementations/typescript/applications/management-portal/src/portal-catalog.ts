import { isCursor, isOrderedInteger, isScalarText, isUtf8Text } from "@cislib/management-client";
import type { PortalFeatureDefinition, PortalFeatureKey } from "./portal-model.ts";

/** Exact opaque selectors; labels and legacy inventory never become a logical key. */
export function featureKey(value: PortalFeatureKey): string {
  return JSON.stringify([value.ownerApplication, value.kind, value.executionScope, value.definitionId, value.definitionVersion]);
}
export function featureQuery(value: PortalFeatureKey): Record<string, string> {
  return { ownerApplication: value.ownerApplication, kind: value.kind, executionScope: value.executionScope,
    definitionId: value.definitionId, definitionVersion: value.definitionVersion };
}
export function featureSupported(value: Pick<PortalFeatureDefinition, "key" | "supportedOperations">): boolean {
  return ["job", "triggerProvider", "ruleEngine"].includes(value.key.kind)
    && value.supportedOperations.every(item => ["inspect", "configure", "createConfigured", "manual", "cancel"].includes(item));
}
export function participationLabel(value: string | undefined): string {
  if (value === undefined) { return "Not reported"; }
  const labels: Readonly<Record<string, string>> = { available: "Reported available", unavailable: "Reported unavailable", unknown: "Unknown",
    active: "Active registration", current: "Current observation", stale: "Stale", closed: "Closed registration", matched: "Matched definition",
    conflict: "Definition conflict", unregistered: "Unregistered definition" };
  return Object.hasOwn(labels, value) ? labels[value]! : `Unsupported (${value})`;
}

/** Validate original catalog transport before Next can replace malformed query bytes. */
export function validateCatalogRequestTransport(method: string | undefined, requestTarget: string | undefined): void {
  if (method !== "GET" || requestTarget === undefined) { return; }
  let url: URL;
  let path: string;
  try {
    url = new URL(requestTarget, "http://portal.invalid");
    path = decodeURIComponent(url.pathname);
  } catch { return; } // Existing routing owns malformed or unrelated paths.
  if (/^\/api\/portal\/applications\/[^/]+\/capability-(?:definitions|definition|participation)\/?$/u.test(path)) {
    decodeURIComponent(url.search);
  }
}

/** Closed bounded filters for the existing native catalog ports. */
export function catalogQuery(parameters: URLSearchParams, exact: boolean, rawQuery?: string): Record<string, string> {
  // URLSearchParams replaces malformed UTF-8. Validate the original transport before
  // a replacement character can become a different exact opaque selector.
  if (rawQuery !== undefined) { decodeURIComponent(rawQuery); }
  const limits: Record<string, number> = { kind: 128, executionScope: 256, definitionId: 128, definitionVersion: 19,
    ...(exact ? { ownerApplication: 1024 } : { cursor: 2048 }) };
  const result: Record<string, string> = {};
  for (const [name, value] of parameters) {
    if (!Object.hasOwn(limits, name) || Object.hasOwn(result, name) || !isUtf8Text(value, limits[name]!)
      || name === "ownerApplication" && !isScalarText(value, 255)
      || name === "kind" && !/^[A-Za-z0-9._-]{1,128}$/u.test(value)
      || name === "definitionVersion" && !isOrderedInteger(value) || name === "cursor" && !isCursor(value)) { throw new TypeError("Invalid exact catalog query."); }
    result[name] = value;
  }
  if (exact && ["ownerApplication", "kind", "executionScope", "definitionId", "definitionVersion"].some(name => result[name] === undefined)) {
    throw new TypeError("Supply the complete five-part feature key.");
  }
  return result;
}
