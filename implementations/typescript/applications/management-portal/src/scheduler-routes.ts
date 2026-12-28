import { isUuid } from "@cislib/management-client";
import { readableSlug } from "./portal-routes.ts";
import type { PortalListContext } from "./portal-routes.ts";

export function schedulerRoute(input: { readonly applicationId: string; readonly applicationName?: string | undefined;
  readonly taskId?: string | undefined; readonly create?: boolean | undefined; readonly view?: "history" | undefined;
  readonly context?: PortalListContext | undefined }): string {
  if (!isUuid(input.applicationId) || input.taskId !== undefined && !isUuid(input.taskId) || input.create && input.taskId === undefined) {
    throw new TypeError("Select one exact Scheduled Task route.");
  }
  const query = new URLSearchParams({ applicationId: input.applicationId });
  if (input.taskId !== undefined) { query.set("taskId", input.taskId); }
  if (input.create) { query.set("create", "true"); }
  if (input.view !== undefined) { query.set("view", input.view); }
  for (const [name, value] of Object.entries(input.context ?? {})) { if (value !== undefined) { query.set(name, value); } }
  return `/applications/${readableSlug(input.applicationName, "application")}/scheduled-tasks?${query}`;
}

/** Original transport is checked before Next can turn malformed UTF8 into another opaque selector. */
export function validateSchedulerRequestTransport(method: string | undefined, requestTarget: string | undefined): void {
  if (method !== "GET" || requestTarget === undefined) { return; }
  let url: URL;
  let path: string;
  try { url = new URL(requestTarget, "http://portal.invalid"); path = decodeURIComponent(url.pathname); }
  catch { return; }
  if (/^\/api\/portal\/applications\/[^/]+\/scheduler\/(?:definitions|definition|available-triggers|available-trigger-providers|tasks|triggers|runs|events)(?:\/[^/]*)*\/?$/u.test(path)
    || /^\/applications\/[^/]+\/jobs\/details\/?$/u.test(path)) {
    decodeURIComponent(url.search);
  }
}
