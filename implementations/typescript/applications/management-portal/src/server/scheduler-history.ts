import "server-only";
import { isUuid } from "@cislib/management-client";
import type { SchedulerCallResult } from "@cislib/management-client";
import { historyEventSelection, historyFilterNames, historyOnly, historyPage, projectHistoryAttempt, projectHistoryDetail,
  projectHistoryEvent, projectHistoryRun, readHistoryQuery } from "../scheduler-history-model.ts";
import { PortalRequestInvalid } from "./portal-call.ts";
import type { PortalCallScope } from "./portal-call.ts";

/** Borrows the editor's existing authenticated request owner; no worker/report port is exposed. */
export async function handleSchedulerHistory(scope: PortalCallScope, request: Request, path: readonly string[]): Promise<Response | undefined> {
  if (request.method !== "GET" || path[0] !== "applications" || path[2] !== "scheduler") { return undefined; }
  const applicationId = path[1], route = path[3], query = new URL(request.url).searchParams;
  if (!isUuid(applicationId)) { throw new PortalRequestInvalid(); }
  const client = scope.runtime.scheduler;
  try {
    if (route === "runs" && path.length === 4) {
      const filters = await readHistoryQuery(query, scope.signal), page = historyPage(query, historyFilterNames);
      return historyRead(scope, await client.getRuns(applicationId, filters, page, scope.context), value => ({
        items: value.items.map(projectHistoryRun), ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }));
    }
    if (route === "runs" && isUuid(path[4])) {
      if (path.length === 5) {
        historyOnly(query, []);
        return historyRead(scope, await client.getRun(applicationId, path[4], scope.context), projectHistoryDetail);
      }
      if (path.length === 6 && path[5] === "attempts") {
        return historyRead(scope, await client.getAttempts(applicationId, path[4], historyPage(query, [], 10), scope.context), value => ({
          items: value.items.map(projectHistoryAttempt), ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }));
      }
    }
    if (route === "events" && (path.length === 7 || path.length === 8 && path[7] === "runs")) {
      const sourceApplication = path[4], trigger = path[5], event = path[6];
      if (sourceApplication === undefined || trigger === undefined || event === undefined) { throw new PortalRequestInvalid(); }
      historyEventSelection(sourceApplication, trigger, event);
      if (path.length === 7) {
        historyOnly(query, []);
        return historyRead(scope, await client.getEvent(sourceApplication, trigger, event, scope.context), projectHistoryEvent);
      }
      const page = historyPage(query);
      // The common native selector retains this consuming application; it does not silently
      // turn a source event into permission to read runs in every consuming application.
      return historyRead(scope, await client.getRuns(applicationId,
        { triggerApplicationId: sourceApplication, triggerId: trigger, eventId: event }, page, scope.context), value => ({
        items: value.items.map(projectHistoryRun), ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }));
    }
  } catch (error) {
    if (scope.signal.aborted) { throw error; }
    if (error instanceof TypeError || error instanceof RangeError || error instanceof SyntaxError) {
      throw new PortalRequestInvalid("Select one exact bounded history scope and restart paging when its filters change.");
    }
    throw error;
  }
  return undefined;
}

function historyRead<T, U>(scope: PortalCallScope, value: SchedulerCallResult<T>, project: (value: T) => U): Response {
  if (value.kind === "http" && value.status === 200 && value.cleanupSucceeded && value.value !== undefined) { return scope.ready(project(value.value)); }
  if (value.status === 401) { return scope.failure("unauthenticated", "Sign in to continue.", 401); }
  if (value.status === 403 || value.status === 404) { return scope.failure("not-found", "This history target is unavailable.", 404); }
  if (value.status === 410) { return scope.failure("not-found", "Attempt details have expired. The retained run aggregate remains available.", 410); }
  if (value.status === 400 || value.status === 422) { return scope.failure("invalid", "The exact history selection or cursor is invalid. Restart this page walk.", 400); }
  return scope.failure("unavailable", "History could not be refreshed. An earlier observation does not prove current ownership or completion.", 503);
}
