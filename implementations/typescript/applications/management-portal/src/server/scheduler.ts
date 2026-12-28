import "server-only";
import { decodeScheduler, isCursor, isOperationKey, isStrongETag, isUuid } from "@cislib/management-client";
import type { CapabilityKey, SchedulerCalendarPreviewCommand, SchedulerCallResult, SchedulerManualRunCommand,
  SchedulerOperationResult, SchedulerSchema, SchedulerStateCommand, SchedulerTaskCommand, SchedulerTaskPreviewCommand,
  SchedulerTriggerCommand } from "@cislib/management-client";
import { catalogQuery } from "../portal-catalog.ts";
import { projectSchedulerDefinition, projectSchedulerOperation, projectSchedulerPreview, projectSchedulerProviderChoice, projectSchedulerTask,
  projectSchedulerTrigger } from "../scheduler-model.ts";
import type { SchedulerIntent } from "../scheduler-model.ts";
import { PortalRequestInvalid, readPortalJson, withPortalCall } from "./portal-call.ts";
import type { PortalCallScope } from "./portal-call.ts";
import { handleSchedulerHistory } from "./scheduler-history.ts";

export function isSchedulerPath(path: readonly string[]): boolean {
  return path[0] === "applications" && path[2] === "scheduler";
}

/** Fixed native administrative routes only. Worker entry/report/reconciliation ports are never exposed here. */
export function handleScheduler(request: Request, path: readonly string[]): Promise<Response> {
  const submitting = request.method !== "GET";
  return withPortalCall(request, { mutating: submitting, requireContext: submitting }, async scope => {
    const app = path[1], route = path[3], id = path[4], query = new URL(request.url).searchParams;
    if (!isSchedulerPath(path) || !isUuid(app) || path.length < 4 || !["GET", "PUT", "POST"].includes(request.method)
      || request.method === "GET" && request.body !== null) { throw new PortalRequestInvalid(); }
    const history = await handleSchedulerHistory(scope, request, path);
    if (history !== undefined) { return history; }
    const client = scope.runtime.scheduler;
    if (route === "available-triggers" && path.length === 4 && !submitting) {
      return schedulerRead(scope, await client.listAvailableTriggers(app, schedulerPage(query), scope.context), value => ({
        items: value.items.map(projectSchedulerTrigger), ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }));
    }
    if (route === "available-trigger-providers" && path.length === 4 && !submitting) {
      return schedulerRead(scope, await client.listAvailableTriggerProviders(app, schedulerPage(query), scope.context), value => ({
        items: value.items.map(projectSchedulerProviderChoice), ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }));
    }
    if (route === "definitions" && path.length === 4 && !submitting) {
      let fields: Record<string, string>;
      try { fields = catalogQuery(query, false, new URL(request.url).search); }
      catch { throw new PortalRequestInvalid("Select bounded exact definition filters."); }
      return schedulerRead(scope, await scope.runtime.applicationCatalog.getCapabilityDefinitions(app, {
        ...(fields.kind === undefined ? {} : { kind: fields.kind }), ...(fields.executionScope === undefined ? {} : { executionScope: fields.executionScope }),
        ...(fields.definitionId === undefined ? {} : { definitionId: fields.definitionId }),
        ...(fields.definitionVersion === undefined ? {} : { definitionVersion: fields.definitionVersion })
      }, { pageSize: 25, ...(fields.cursor === undefined ? {} : { cursor: fields.cursor }) }, scope.context), value => ({
        items: value.items.map(projectSchedulerDefinition), ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }));
    }
    if (route === "definition" && path.length === 4 && !submitting) {
      let key: CapabilityKey;
      try { key = await decodeScheduler<CapabilityKey>("CommandCapabilityKey", JSON.stringify(catalogQuery(query, true,
        new URL(request.url).search)), "request", {}, scope.signal); }
      catch { throw new PortalRequestInvalid("Select the complete exact definition key."); }
      return schedulerRead(scope, await scope.runtime.applicationCatalog.getCapabilityDefinition(app, key, scope.context), projectSchedulerDefinition);
    }
    if (route === "capabilities" && path.length === 4 && !submitting) {
      schedulerOnly(query, []);
      const first = await scope.runtime.management.listApplicationApiCapabilities(app, { pageSize: 64 }, scope.context);
      if (first.kind !== "http" || first.status !== 200 || !first.cleanupSucceeded || first.value === undefined) {
        return schedulerRead(scope, first, value => value);
      }
      const entries = [...first.value.items];
      if (first.value.nextCursor !== undefined) {
        const next = await scope.runtime.management.listApplicationApiCapabilities(app, { pageSize: 64, cursor: first.value.nextCursor }, scope.context);
        if (next.kind !== "http" || next.status !== 200 || !next.cleanupSucceeded || next.value === undefined) { return schedulerRead(scope, next, value => value); }
        if (next.value.nextCursor !== undefined) { return scope.failure("unavailable", "Current Scheduler action support could not be resolved within its bounded pages.", 503); }
        entries.push(...next.value.items);
      }
      const names = new Set(["createSchedulerTask", "createSchedulerTrigger", "previewSchedulerTask", "previewSchedulerCalendar"]);
      return scope.ready(entries.filter(item => names.has(item.feature.operationId)).map(item => ({ operationId: item.feature.operationId, allowed: item.allowed })));
    }
    if (route === "calendar" && id === "preview" && path.length === 5 && request.method === "POST") {
      schedulerOnly(query, []);
      const body = await schedulerCommand<SchedulerCalendarPreviewCommand>(request, scope, "SchedulerCalendarPreviewCommand");
      return schedulerRead(scope, await client.previewCalendar(app, body, scope.context), projectSchedulerPreview);
    }
    if ((route === "tasks" || route === "triggers") && path.length === 4 && !submitting) {
      const page = schedulerPage(query);
      return route === "tasks" ? schedulerRead(scope, await client.listTasks(app, page, scope.context), value => ({ items: value.items.map(projectSchedulerTask),
        ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }))
        : schedulerRead(scope, await client.listTriggers(app, page, scope.context), value => ({ items: value.items.map(projectSchedulerTrigger),
          ...(value.nextCursor === undefined ? {} : { nextCursor: value.nextCursor }) }));
    }
    if (route === "tasks" && id === "preview" && path.length === 5 && request.method === "POST") {
      schedulerOnly(query, []);
      return schedulerRead(scope, await client.previewTask(app,
        await schedulerCommand<SchedulerTaskPreviewCommand>(request, scope, "SchedulerTaskPreviewCommand"), scope.context), projectSchedulerPreview);
    }
    if (route === "tasks" || route === "triggers" || route === "runs") {
      if (path.length === 5 && !submitting && isUuid(id) && route !== "runs") {
        schedulerOnly(query, []);
        return route === "tasks" ? schedulerRead(scope, await client.getTask(app, id, scope.context), projectSchedulerTask)
          : schedulerRead(scope, await client.getTrigger(app, id, scope.context), projectSchedulerTrigger);
      }
      if (path.length === 7 && path[5] === "operations" && !submitting && isUuid(id) && isOperationKey(path[6])) {
        schedulerOnly(query, []);
        const intent: SchedulerIntent = route === "tasks" ? { family: "management.scheduler.task.write", target: { applicationId: app, taskId: id } }
          : route === "triggers" ? { family: "management.scheduler.trigger.write", target: { applicationId: app, triggerId: id } }
            : { family: "management.scheduler.run.write", target: { applicationId: app, runId: id } };
        const call = route === "tasks" ? await client.getTaskOperation(app, id, path[6]!, scope.context)
          : route === "triggers" ? await client.getTriggerOperation(app, id, path[6]!, scope.context)
            : await client.getRunOperation(app, id, path[6]!, scope.context);
        return schedulerOperation(scope, call, intent, path[6]!, true);
      }
      if (submitting) {
        schedulerOnly(query, []);
        const key = request.headers.get("idempotency-key");
        if (!isOperationKey(key)) { throw new PortalRequestInvalid("Retain the original Scheduler operation key before submitting."); }
        const creating = path.length === 4 && request.method === "POST" && route !== "runs";
        const ifMatch = request.headers.get("if-match");
        const cancel = route === "runs" && path.length === 6 && path[5] === "cancellation" && request.method === "POST";
        if (creating ? request.headers.get("if-none-match") !== "*" || ifMatch !== null
          : !cancel && !isStrongETag(ifMatch)) { throw new PortalRequestInvalid("Supply the exact create or current-revision precondition."); }
        if (cancel && isUuid(id)) {
          return schedulerOperation(scope, await client.cancelRun(app, id, key,
            await schedulerCommand<SchedulerStateCommand>(request, scope, "SchedulerRunCancellationCommand"), scope.context),
          { family: "management.scheduler.run.write", target: { applicationId: app, runId: id } }, key);
        }
        if (route !== "runs" && (creating || path.length === 5 && isUuid(id) && request.method === "PUT")) {
          if (route === "tasks") {
            const body = await schedulerCommand<SchedulerTaskCommand>(request, scope, "SchedulerTaskCommand");
            if (!creating && body.taskId !== id) { throw new PortalRequestInvalid(); }
            return schedulerOperation(scope, creating ? await client.createTask(app, key, body, scope.context)
              : await client.updateTask(app, id!, key, ifMatch!, body, scope.context),
            { family: "management.scheduler.task.write", target: { applicationId: app, taskId: body.taskId } }, key);
          }
          const body = await schedulerCommand<SchedulerTriggerCommand>(request, scope, "SchedulerTriggerCommand");
          if (!creating && body.triggerId !== id) { throw new PortalRequestInvalid(); }
          return schedulerOperation(scope, creating ? await client.createTrigger(app, key, body, scope.context)
            : await client.updateTrigger(app, id!, key, ifMatch!, body, scope.context),
          { family: "management.scheduler.trigger.write", target: { applicationId: app, triggerId: body.triggerId } }, key);
        }
        if (path.length === 6 && isUuid(id) && request.method === "POST" && route !== "runs") {
          const target: SchedulerIntent = route === "tasks" ? { family: "management.scheduler.task.write", target: { applicationId: app, taskId: id } }
            : { family: "management.scheduler.trigger.write", target: { applicationId: app, triggerId: id } };
          if (route === "tasks" && path[5] === "runs") {
            return schedulerOperation(scope, await client.runTaskNow(app, id, key,
              ifMatch!, await schedulerCommand<SchedulerManualRunCommand>(request, scope, "SchedulerManualRunCommand"), scope.context), target, key);
          }
          if (path[5] === "state") {
            const body = await schedulerCommand<SchedulerStateCommand>(request, scope, route === "tasks" ? "SchedulerTaskStateCommand" : "SchedulerTriggerStateCommand");
            return schedulerOperation(scope, route === "tasks" ? await client.changeTaskState(app, id, key, ifMatch!, body, scope.context)
              : await client.changeTriggerState(app, id, key, ifMatch!, body, scope.context), target, key);
          }
        }
      }
    }
    return scope.failure("not-found", "This Scheduler operation is unavailable.", 404);
  });
}

export function schedulerRead<T, U>(scope: PortalCallScope, value: Pick<SchedulerCallResult<T>, "kind" | "status" | "cleanupSucceeded" | "value">,
  project: (value: T) => U): Response {
  if (value.kind === "http" && value.status === 200 && value.cleanupSucceeded && value.value !== undefined) { return scope.ready(project(value.value)); }
  if (value.status === 401) { return scope.failure("unauthenticated", "Sign in to continue.", 401); }
  if (value.status === 403) { return scope.failure("denied", "Access is unavailable for this Scheduler target.", 403); }
  if (value.status === 404) { return scope.failure("not-found", "The selected Scheduler target is unavailable.", 404); }
  if (value.status === 400 || value.status === 422) { return scope.failure("invalid", "The exact Scheduler selection changed or is invalid.", 400); }
  return scope.failure("unavailable", value.status === 501 ? "This service does not support this Scheduler view." : "The Scheduler read is unavailable.", 503);
}
export function schedulerOnly(query: URLSearchParams, names: readonly string[]): void {
  const seen = new Set<string>();
  for (const name of query.keys()) {
    if (!names.includes(name) || seen.has(name)) { throw new PortalRequestInvalid(); }
    seen.add(name);
  }
}
export function schedulerPage(query: URLSearchParams, names: readonly string[] = []): { pageSize: number; cursor?: string } {
  schedulerOnly(query, [...names, "cursor"]);
  const cursor = query.get("cursor");
  if (cursor !== null && !isCursor(cursor)) { throw new PortalRequestInvalid(); }
  return { pageSize: 25, ...(cursor === null ? {} : { cursor }) };
}
async function schedulerCommand<T>(request: Request, scope: PortalCallScope, schema: SchedulerSchema): Promise<T> {
  try { return await decodeScheduler<T>(schema, await readPortalJson(request, scope.signal, 1048576), "request", {}, scope.signal); }
  catch (error) { if (scope.signal.aborted) { throw error; } throw new PortalRequestInvalid("Supply a complete bounded native Scheduler command."); }
}
function schedulerOperation(scope: PortalCallScope, call: SchedulerCallResult<SchedulerOperationResult>, intent: SchedulerIntent, key: string, lookup = false): Response {
  if (lookup && (call.status === 403 || call.status === 404)) {
    return scope.failure(call.status === 403 ? "denied" : "not-found", "This original Scheduler result is unavailable under current authority.", call.status);
  }
  return call.status === 401 ? scope.failure("unauthenticated", "Sign in to continue.", 401) : scope.ready(projectSchedulerOperation(call, intent, key));
}
