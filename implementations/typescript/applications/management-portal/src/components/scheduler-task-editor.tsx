"use client";

import { useCallback, useEffect, useId, useRef, useState } from "react";
import Link from "next/link";
import * as Tabs from "@radix-ui/react-tabs";
import type { CapabilityDefinition, SchedulerCalendar, SchedulerInputMapping, SchedulerTask, SchedulerTaskPreview, SchedulerTrigger } from "@cislib/management-client";
import { encodeScheduler } from "@cislib/management-client";
import type { PortalApplication, PortalReply } from "../portal-model.ts";
import { featureQuery } from "../portal-catalog.ts";
import { capturePortalContext, portalContextHeader, portalContextKey } from "../portal-context.ts";
import { ProtectedStateOwner } from "../protected-state.ts";
import { schedulerOperationClean, schedulerKey } from "../scheduler-model.ts";
import { clearSchedulerTrigger, schedulerEditorDefinition, seedSchedulerEditor, selectSchedulerJob, selectSchedulerTrigger } from "../scheduler-editor-model.ts";
import type { SchedulerEditorDraft } from "../scheduler-editor-model.ts";
import { currentSchedulerPreview, schedulerMappingIssues, schedulerOccurrenceLabel, schedulerPreviewCommand, schedulerTriggerDraftKey } from "../scheduler-preview-model.ts";
import type { SchedulerPreviewCandidate } from "../scheduler-preview-model.ts";
import { schedulerRoute } from "../scheduler-routes.ts";
import type { ListContext } from "./application-detail";
import { useProtectedPortal } from "./protected-context";
import { useProtectedRegistration } from "./protected-registration";
import { SchedulerOriginalResults, useSchedulerCommand } from "./scheduler-command";
import { SchedulerConfiguration, SchedulerDefinitionPicker, SchedulerSourcePicker } from "./scheduler-selectors";
import { SchedulerTriggerContext, SchedulerTriggerCreation } from "./scheduler-trigger";
import { Badge, Facts, Fact, ReadNotice, TechnicalDetails, Timestamp, queryUrl, ready, usePortalRead } from "./shared";

interface Baseline { readonly applicationId: string; readonly taskId: string; readonly task?: SchedulerTask; }
interface CombinedPreview {
  readonly task: SchedulerTaskPreview;
  readonly calendar?: SchedulerTaskPreview;
  readonly calendarDefinition?: SchedulerCalendar;
  readonly hasCandidates: boolean;
  readonly generation: number;
}

export function SchedulerTaskEditor({ application, taskId, create, context, externalRevision = 0, applicationReadBlocked = false }: {
  readonly application: PortalApplication; readonly taskId: string; readonly create: boolean; readonly context: ListContext;
  readonly externalRevision?: number;
  readonly applicationReadBlocked?: boolean;
}) {
  const resourceMappingId = useId();
  const app = application.applicationId, base = `/api/portal/applications/${app}/scheduler`;
  const { owner: portal, snapshot: session } = useProtectedPortal();
  const [draftOwner] = useState(() => new ProtectedStateOwner<Baseline>({ context: session.context, receipts: portal.receipts }));
  const [previewOwner] = useState(() => new ProtectedStateOwner<CombinedPreview>({ context: session.context, receipts: portal.receipts }));
  const { ensureRegistered: ensurePreviewRegistered, retireIfEmpty: retirePreviewIfEmpty } = useProtectedRegistration(previewOwner, { deferIdleRegistration: true });
  const [revision, refresh] = useState(0), [generation, changeGeneration] = useState(0), [, redraw] = useState(0);
  const readRevision = revision + externalRevision;
  const [created, markCreated] = useState(!create), [tab, setTab] = useState("trigger"), [jobVisited, visitJob] = useState(false);
  const [sourceApplication, chooseSourceApplication] = useState(app), [creatingTrigger, showTriggerCreation] = useState(false);
  const [reason, setReason] = useState(""), [busy, setBusy] = useState(false), [message, setMessage] = useState<string>();
  const [jobLocal, setJobLocal] = useState(false), [triggerLocal, setTriggerLocal] = useState(false);
  const [jobBusy, setJobBusy] = useState(false), [triggerBusy, setTriggerBusy] = useState(false);
  const [jobExpanded, setJobExpanded] = useState(false), [triggerExpanded, setTriggerExpanded] = useState(false);
  const configurationExpanded = jobExpanded || triggerExpanded;
  const contextPaused = configurationExpanded || creatingTrigger || jobLocal || triggerLocal;
  const retainedTask = useRef<SchedulerTask | undefined>(undefined), retainedJob = useRef<CapabilityDefinition | undefined>(undefined), retainedTrigger = useRef<SchedulerTrigger | undefined>(undefined);
  const retainedContext = useRef<string | undefined>(undefined);
  const pending = useRef(false), active = useRef(true), seeded = useRef<string | undefined>(undefined);
  // Borrow only the current private form owner's exact strings; they are never persisted in command receipts.
  const candidateSettings = useRef<{ job?: SchedulerPreviewCandidate; trigger?: SchedulerPreviewCandidate }>({});
  const candidateCalendar = useRef<{ key: string; value: SchedulerCalendar } | undefined>(undefined);
  const selectedKeys = useRef<{ job?: string; trigger?: string }>({});
  const sessionKey = session.context === undefined ? undefined : portalContextKey(session.context);
  if (retainedContext.current !== sessionKey || session.blocked) {
    retainedTask.current = undefined; retainedJob.current = undefined; retainedTrigger.current = undefined;
    retainedContext.current = sessionKey;
  }
  const taskState = usePortalRead<SchedulerTask>(created && !contextPaused ? `${base}/tasks/${taskId}` : null, readRevision);
  const capabilities = usePortalRead<readonly { operationId: string; allowed: boolean }[]>(created || contextPaused ? null : `${base}/capabilities`, readRevision);
  const incomingTask = ready(taskState);
  if (incomingTask !== undefined) { retainedTask.current = incomingTask.applicationId === app && incomingTask.taskId === taskId ? incomingTask : undefined; }
  else if (taskState.reply !== undefined && taskState.reply.state !== "unavailable") { retainedTask.current = undefined; }
  const task = retainedTask.current?.applicationId === app && retainedTask.current.taskId === taskId ? retainedTask.current : undefined;
  useEffect(() => portal.register(draftOwner), [portal, draftOwner]);
  useEffect(() => { active.current = true; return () => { active.current = false; }; }, []);
  useEffect(() => { setReason(""); seeded.current = undefined; }, [sessionKey]);
  useEffect(() => {
    if (session.context === undefined || session.blocked || created && (taskState.busy || task === undefined)) {
      if (session.blocked || created && taskState.reply !== undefined && !["ready", "unavailable"].includes(taskState.reply.state)) { draftOwner.permissionLost(); redraw(value => value + 1); }
      return;
    }
    const identity = JSON.stringify([app, taskId, sessionKey]);
    const captured = session.context;
    draftOwner.setContext(captured); draftOwner.selectTarget({ requestKey: `${base}/tasks/${taskId}#editor`, applicationId: app, environment: application.environment });
    if (taskState.stale) { draftOwner.transientUnavailable(); return; }
    void draftOwner.request(async () => ({ state: "ready", context: captured, value: { applicationId: app, taskId, ...(task === undefined ? {} : { task }) } })).then(() => {
      if (!active.current) { return; }
      if (seeded.current !== identity || draftOwner.view.draft === undefined) {
        draftOwner.startDraft(JSON.stringify(seedSchedulerEditor(task))); seeded.current = identity;
      }
      redraw(value => value + 1);
    });
  }, [app, taskId, created, task, taskState.busy, taskState.stale, taskState.reply, sessionKey, session.blocked, draftOwner]);
  let draft: SchedulerEditorDraft | undefined;
  try { if (!session.blocked && draftOwner.view.snapshot !== undefined && draftOwner.view.draft !== undefined) { draft = JSON.parse(draftOwner.view.draft.text) as SchedulerEditorDraft; } }
  catch { /* An unavailable private draft never becomes an empty executable Task. */ }
  const form = draft;
  const jobKey = form?.job === undefined ? undefined : schedulerKey(form.job);
  const triggerKey = schedulerTriggerDraftKey(form?.trigger);
  selectedKeys.current = { ...(jobKey === undefined ? {} : { job: jobKey }), ...(triggerKey === undefined ? {} : { trigger: triggerKey }) };
  useEffect(() => {
    for (const kind of ["job", "trigger"] as const) {
      if (session.blocked || candidateSettings.current[kind]?.key !== selectedKeys.current[kind]) { delete candidateSettings.current[kind]; }
    }
    if (session.blocked || candidateCalendar.current?.key !== triggerKey) { candidateCalendar.current = undefined; }
    return () => { candidateSettings.current = {}; candidateCalendar.current = undefined; };
  }, [jobKey, triggerKey, sessionKey, session.blocked]);
  const jobState = usePortalRead<CapabilityDefinition>(contextPaused || form?.job === undefined ? null : queryUrl(`${base}/definition`, featureQuery(form.job)), readRevision);
  const triggerState = usePortalRead<SchedulerTrigger>(contextPaused || form?.trigger === undefined ? null
    : `/api/portal/applications/${form.trigger.applicationId}/scheduler/triggers/${form.trigger.triggerId}`, readRevision);
  const incomingJob = ready(jobState), incomingTrigger = ready(triggerState);
  if (incomingJob !== undefined) { retainedJob.current = incomingJob; }
  else if (jobState.reply !== undefined && jobState.reply.state !== "unavailable") { retainedJob.current = undefined; }
  if (incomingTrigger !== undefined) { retainedTrigger.current = incomingTrigger; }
  else if (triggerState.reply !== undefined && triggerState.reply.state !== "unavailable") { retainedTrigger.current = undefined; }
  // Revalidation must not retire a same-scope private editor between publication and release.
  const job = retainedJob.current !== undefined && jobKey === schedulerKey(retainedJob.current.key) ? retainedJob.current : undefined;
  const trigger = retainedTrigger.current !== undefined && triggerKey === schedulerTriggerDraftKey(retainedTrigger.current) ? retainedTrigger.current : undefined;
  const sourceReadDenied = [taskState.reply?.state, jobState.reply?.state, triggerState.reply?.state]
    .some(state => state !== undefined && state !== "ready" && state !== "unavailable");
  const currentPreview = currentSchedulerPreview(previewOwner.view);
  const preview = !sourceReadDenied && currentPreview !== undefined && sessionKey !== undefined && portalContextKey(currentPreview.context) === sessionKey
    && currentPreview.value.generation === generation ? currentPreview.value : undefined;
  const operation = useSchedulerCommand({ family: "management.scheduler.task.write", target: { applicationId: app, taskId } }, { deferIdleRegistration: true });
  const childBlocked = jobLocal || triggerLocal;
  const childBusy = jobBusy || triggerBusy;
  const unsupported = task !== undefined && (!["disabled", "pending", "active", "retired"].includes(task.state)
    || !["constant", "field"].includes(task.definition.resource.kind)
    || task.definition.inputMappings.some(mapping => !["constant", "field", "transform"].includes(mapping.kind)
      || mapping.kind === "transform" && (mapping.transformation?.name !== "cis.scheduler.calendar-local-date" || mapping.transformation.version !== 1))
    || task.definition.executionProfileId !== undefined && task.definition.executionProfileId !== "app-default");
  const fresh = !session.blocked && !applicationReadBlocked && session.verification === undefined && draftOwner.view.canWrite && !busy && !operation.busy
    && !childBlocked && !childBusy && !contextPaused && !unsupported && (!created || task !== undefined && !taskState.busy && !taskState.stale && taskState.reply?.state === "ready");
  const changedBaseline = task !== undefined && form?.baselineETag !== task.eTag;
  const reviewedValid = preview?.task.valid === true && (preview.calendar === undefined || preview.calendar.valid);
  const definitionsCurrent = job !== undefined && trigger !== undefined && !jobState.busy && !jobState.stale && !triggerState.busy && !triggerState.stale
    && jobState.reply?.state === "ready" && triggerState.reply?.state === "ready";
  const reviewedForSave = reviewedValid && definitionsCurrent && preview?.hasCandidates === false && preview.task.activationState !== "candidatePending";
  const candidateReady = (!jobLocal || jobKey !== undefined && candidateSettings.current.job?.key === jobKey)
    && (!triggerLocal || triggerKey !== undefined && candidateSettings.current.trigger?.key === triggerKey);
  const freshPreview = !session.blocked && !applicationReadBlocked && session.verification === undefined && draftOwner.view.canWrite && !busy && !operation.busy
    && !creatingTrigger && !childBusy && !unsupported && candidateReady && job !== undefined && trigger !== undefined
    && (!created || task !== undefined && (contextPaused || !taskState.busy && !taskState.stale && taskState.reply?.state === "ready"));
  const mappingIssues = schedulerMappingIssues(preview?.task);
  const allowed = (name: string) => task?.actions?.some(action => action.operationId === name && action.supported && action.allowed) === true;
  const canCreate = ready(capabilities)?.some(item => item.operationId === "createSchedulerTask" && item.allowed) === true && !capabilities.busy && !capabilities.stale;
  const invalidatePreview = useCallback(() => {
    previewOwner.selectTarget(undefined);
    retirePreviewIfEmpty();
    changeGeneration(value => value + 1);
  }, [previewOwner, retirePreviewIfEmpty]);
  useEffect(() => {
    if (previewOwner.view.snapshot !== undefined || pending.current) { invalidatePreview(); }
  }, [readRevision, previewOwner, invalidatePreview]);
  useEffect(() => {
    if (sourceReadDenied && (previewOwner.view.snapshot !== undefined || pending.current)) {
      invalidatePreview();
    }
  }, [sourceReadDenied, previewOwner, invalidatePreview]);
  const markJobLocal = useCallback((value: boolean) => { setJobLocal(value); if (value) { invalidatePreview(); } }, [invalidatePreview]);
  const markTriggerLocal = useCallback((value: boolean) => { setTriggerLocal(value); if (value) { invalidatePreview(); } }, [invalidatePreview]);
  const markJobExpanded = useCallback((value: boolean) => setJobExpanded(value), []), markTriggerExpanded = useCallback((value: boolean) => setTriggerExpanded(value), []);
  const markJobBusy = useCallback((value: boolean) => setJobBusy(value), []), markTriggerBusy = useCallback((value: boolean) => setTriggerBusy(value), []);
  const configurationChanged = useCallback(() => { invalidatePreview(); refresh(value => value + 1); }, [invalidatePreview]);
  const candidateChanged = useCallback((kind: "job" | "trigger", key: string | undefined, payloadJson: string | undefined) => {
    if (key === undefined || selectedKeys.current[kind] !== key) { return; }
    const previous = candidateSettings.current[kind];
    if (payloadJson === undefined) {
      if (previous?.key !== key) { return; }
      delete candidateSettings.current[kind];
    } else {
      if (previous?.key === key && previous.payloadJson === payloadJson) { return; }
      candidateSettings.current[kind] = { key, payloadJson };
    }
    invalidatePreview();
  }, [invalidatePreview]);
  const jobCandidateChanged = useCallback((payloadJson: string | undefined) => candidateChanged("job", jobKey, payloadJson), [candidateChanged, jobKey]);
  const triggerCandidateChanged = useCallback((payloadJson: string | undefined) => candidateChanged("trigger", triggerKey, payloadJson), [candidateChanged, triggerKey]);
  const calendarCandidateChanged = useCallback((value: SchedulerCalendar | undefined) => {
    if (triggerKey === undefined || selectedKeys.current.trigger !== triggerKey) { return; }
    candidateCalendar.current = value === undefined ? undefined : { key: triggerKey, value };
  }, [triggerKey]);
  function change(value: SchedulerEditorDraft) {
    if (session.blocked || busy || operation.busy || childBlocked) { return; }
    const raw = JSON.stringify(value);
    if (draftOwner.editDraft(raw).kind !== "changed") { setMessage("The previous Task draft is retained. Keep all isolated drafts within the existing256 KiB limit."); return; }
    invalidatePreview(); redraw(value => value + 1); setMessage(undefined);
  }
  async function previewWhole() {
    if (!freshPreview || form === undefined || pending.current || changedBaseline) { return; }
    pending.current = true; setBusy(true); setMessage(undefined);
    const capturedGeneration = generation, epoch = portal.getSnapshot().epoch;
    try {
      const command = schedulerPreviewCommand(form, created ? taskId : undefined, candidateSettings.current);
      const calendarDefinition = candidateCalendar.current !== undefined && candidateCalendar.current.key === triggerKey
        ? candidateCalendar.current.value : trigger?.calendar;
      await encodeScheduler("SchedulerTaskPreviewCommand", command, "request");
      const current = portal.getSnapshot();
      if (!active.current || current.blocked || current.context === undefined || current.epoch !== epoch
        || portalContextKey(current.context) !== sessionKey) { return; }
      ensurePreviewRegistered();
      previewOwner.selectTarget({ requestKey: `${base}/tasks/preview#${taskId}/${capturedGeneration}`, applicationId: app });
      await previewOwner.request(async ticket => {
        if (ticket.context === undefined) { return { state: "unauthenticated" }; }
        async function call(path: string, body: object): Promise<{ value: SchedulerTaskPreview; context: NonNullable<ReturnType<typeof capturePortalContext>> }> {
          const response = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json", [portalContextHeader]: portalContextKey(ticket.context!) },
            body: JSON.stringify(body), credentials: "same-origin", cache: "no-store", redirect: "error", signal: ticket.signal });
          const reply = await response.json() as PortalReply<SchedulerTaskPreview>;
          if (reply.state === "unauthenticated") { if (portal.getSnapshot().epoch === epoch) { portal.signOut(); } throw new Error("Sign in required."); }
          if (reply.context !== undefined && !portal.observe(reply.context, epoch, previewOwner).accepted) { throw new Error("The protected session changed."); }
          const context = capturePortalContext(reply.context);
          if (reply.state !== "ready" || context === undefined) { throw new Error(reply.state === "ready" ? "Preview context is unavailable." : reply.message); }
          return { value: reply.value, context };
        }
        const checked = await call(`${base}/tasks/preview`, command);
        if (trigger !== undefined && checked.value.triggerETag !== trigger.eTag) { throw new Error("The shared source changed. Refresh and review it before previewing again."); }
        if (created && checked.value.taskETag !== form.baselineETag) { throw new Error("The Task changed. Refresh and review its current revision before another preview."); }
        const calendar = calendarDefinition === undefined ? undefined : await call(`${base}/calendar/preview`, { commandVersion: 1,
          calendar: calendarDefinition, fromUtc: new Date().toISOString().replace("Z", "0000Z"), count: 5 });
        return { state: "ready", context: checked.context, value: { task: checked.value,
          ...(calendar === undefined ? {} : { calendar: calendar.value, calendarDefinition }),
          hasCandidates: command.candidateJobPayloadJson !== undefined || command.candidateTriggerPayloadJson !== undefined,
          generation: capturedGeneration } };
      });
      redraw(value => value + 1);
    } catch (error) { if (active.current) { setMessage(error instanceof Error ? error.message : "Complete the Task and its exact mappings before native preview."); } }
    finally { pending.current = false; retirePreviewIfEmpty(); if (active.current) { setBusy(false); } }
  }
  async function save() {
    if (!fresh || form === undefined || changedBaseline || !reviewedForSave || preview?.task.draftDigest === undefined
      || preview.task.triggerETag === undefined || (created ? !allowed("updateSchedulerTask") : !canCreate)) { return; }
    const body = { commandVersion: 1, taskId, definition: schedulerEditorDefinition(form), reason,
      previewDigest: preview.task.draftDigest, expectedTriggerETag: preview.task.triggerETag };
    const precondition = created ? form.baselineETag : "*";
    invalidatePreview();
    const result = await operation.start(created ? `${base}/tasks/${taskId}` : `${base}/tasks`, created ? "PUT" : "POST", body, precondition);
    if (schedulerOperationClean(result)) { draftOwner.discardDraft(); markCreated(true); seeded.current = undefined; previewOwner.selectTarget(undefined); refresh(value => value + 1); setMessage("Desired Task revision saved. The old active revision remains authoritative until a separate activation succeeds."); }
    else { setMessage("The Task step is not fully confirmed. Its original key and your draft are retained."); }
  }
  async function state(intent: string) {
    if (!fresh || !allowed("changeSchedulerTaskState") || task === undefined || changedBaseline || draftOwner.view.draft?.dirty) { return; }
    const result = await operation.start(`${base}/tasks/${taskId}/state`, "POST", { commandVersion: 1, intent, reason }, task.eTag);
    if (schedulerOperationClean(result)) { draftOwner.discardDraft(); seeded.current = undefined; refresh(value => value + 1); }
  }
  async function manual() {
    if (!fresh || !allowed("runSchedulerTaskNow") || task === undefined || draftOwner.view.draft?.dirty) { return; }
    const result = await operation.start(`${base}/tasks/${taskId}/runs`, "POST", { commandVersion: 1, eventId: crypto.randomUUID(), reason }, task.eTag);
    if (schedulerOperationClean(result)) { setMessage("The manual request was admitted. Run outcome and physical settlement are separate history facts."); refresh(value => value + 1); }
  }
  if (unsupported && task !== undefined) {
    return <section className="card"><Badge tone="warning">Unsupported Task metadata</Badge><h2>{task.definition.name}</h2>
      <p>This retained definition is inspectable. Its unsupported resource, mapping, state or execution profile cannot be rewritten through this editor.</p>
      <pre>{JSON.stringify(task.definition, null, 2)}</pre><SchedulerOriginalResults operation={operation} /></section>;
  }
  return <>
    {created ? <ReadNotice state={taskState} /> : <p className="notice">New Task draft. No executable handler or active revision is created by choosing a Job.</p>}
    {message === undefined ? null : <p className="notice" role="status">{message}</p>}
    {form === undefined ? null : <>
      <div className="section-heading"><div><h2>{created ? task?.definition.name ?? "Scheduled Task" : "New Scheduled Task"}</h2>
        <p>{application.metadata.displayName || application.application} · {application.environment}</p></div>
        <div><button type="button" disabled={busy || operation.busy || childBlocked} onClick={() => refresh(value => value + 1)}>Refresh Task context</button>
          {created ? <Link className="button" href={schedulerRoute({ applicationId: app, applicationName: application.application, taskId, view: "history", context })}>View run history</Link> : null}</div></div>
      {task === undefined ? null : <Facts><Fact label="Current state">{task.state}</Fact><Fact label="Desired revision">{task.desiredRevision}</Fact>
        <Fact label="Active revision">{task.activeRevision ?? "No active revision"}</Fact><Fact label="Waiting reason">{task.waitingReason}</Fact></Facts>}
      {changedBaseline ? <section className="notice"><strong>Another operator changed this Task. Your draft is retained.</strong>
        <details><summary>Compare the current authorized definition</summary><pre>{JSON.stringify(task?.definition, null, 2)}</pre></details>
        <button disabled={childBlocked || busy} onClick={() => { if (task !== undefined) { change({ ...form, baselineETag: task.eTag }); } }}>Use current revision as reviewed baseline</button></section> : null}
      {!created || !draftOwner.view.draft?.dirty ? null : <button type="button" disabled={!fresh || task === undefined}
        onClick={() => { if (task !== undefined && window.confirm("Discard local Task edits and use the current authorized definition? Original result references remain retained.")) {
          draftOwner.discardDraft(); draftOwner.startDraft(JSON.stringify(seedSchedulerEditor(task))); previewOwner.selectTarget(undefined);
          changeGeneration(value => value + 1); redraw(value => value + 1);
        } }}>Discard local Task edits</button>}
      <section className="card" aria-label="Scheduled Task settings"><h3>Scheduled Task settings</h3><label>Task name<input value={form.name} maxLength={256} disabled={busy || operation.busy || childBlocked} onChange={event => change({ ...form, name: event.target.value })} /></label>
        <label><input type="checkbox" checked={form.enabled} disabled={busy || operation.busy || childBlocked} onChange={event => change({ ...form, enabled: event.target.checked })} />Task enabled</label>
        <div className="detail-grid"><SchedulerSourcePicker applicationId={app} environment={application.environment}
          sourceApplicationId={form.trigger?.applicationId ?? sourceApplication} selected={form.trigger?.triggerId} pinned={trigger}
          changeOwner={value => { chooseSourceApplication(value); change(clearSchedulerTrigger(form)); }}
          change={value => change(selectSchedulerTrigger(form, value))} revision={readRevision} suspendReads={contextPaused}
          disabled={busy || operation.busy || childBlocked || configurationExpanded || creatingTrigger} />
          <SchedulerDefinitionPicker applicationId={app} kind="job" selected={form.job} pinned={job}
            change={value => change(selectSchedulerJob(form, value.key))} revision={readRevision} suspendReads={contextPaused}
            disabled={busy || operation.busy || childBlocked || configurationExpanded || creatingTrigger} /></div>
        <button type="button" disabled={busy || operation.busy || childBlocked || configurationExpanded} onClick={() => showTriggerCreation(true)}>Create a supported configured trigger</button>
        <details className="task-input-mapping"><summary>Job input mapping · {form.mappings.length} mappings · {mappingIssues.length > 0
          ? `${mappingIssues.length} validation issue${mappingIssues.length === 1 ? "" : "s"}` : preview === undefined ? "Needs preview" : preview.task.valid ? "Validated" : "Needs validation"}</summary>
        {mappingIssues.length === 0 ? null : <ul className="validation" role="status">{mappingIssues.map(issue => <li key={issue.path + issue.code}>{issue.message}</li>)}</ul>}
        <label htmlFor={resourceMappingId}>Resource mapping</label><select id={resourceMappingId} value={form.resourceKind} disabled={busy || operation.busy || childBlocked} onChange={event => change({ ...form,
          resourceKind: event.target.value as "constant" | "field", resourceValue: "" })}><option value="constant">Fixed resource</option><option value="field">Exact string event field</option></select>
        <label>{form.resourceKind === "constant" ? "Resource" : "Event field JSON pointer"}<input value={form.resourceValue} disabled={busy || operation.busy || childBlocked}
          maxLength={1024} onChange={event => change({ ...form, resourceValue: event.target.value })} /></label>
        <SchedulerMappings value={form.mappings} change={mappings => change({ ...form, mappings })} disabled={busy || operation.busy || childBlocked} />
        </details>
        <details><summary>Execution settings</summary>
        <p>Execution identity is inherited from the actual application workload. Alternate delegation is unsupported.</p>
        {form.retry === undefined ? null : <Facts><Fact label="Current business retry limit">{form.retry.maximumAttempts}</Fact>
          <Fact label="Current initial / maximum delay (ms)">{form.retry.initialDelayMs} / {form.retry.maximumDelayMs}</Fact></Facts>}
        <label><input type="checkbox" checked={form.retry?.enabled === true} disabled={busy || operation.busy || childBlocked} onChange={event => change({ ...form,
          retry: { enabled: event.target.checked, maximumAttempts: form.retry?.maximumAttempts ?? 3, initialDelayMs: form.retry?.initialDelayMs ?? "5000", maximumDelayMs: form.retry?.maximumDelayMs ?? "60000" } })} />Automatic business retry</label>
        </details>
      </section>
      {childBlocked ? <p className="notice">Local Configuration edits can be previewed with this Task. Save and deploy their versions separately before saving or activating the Task. Finish those edits before changing a selection.</p> : null}
      {configurationExpanded ? <p className="muted">Configuration versions are open. The Task draft and the other tab's settings are retained.</p> : null}
      <Tabs.Root value={tab} onValueChange={value => { if (creatingTrigger || busy || operation.busy || childBusy) { return; } setTab(value); if (value === "job") { visitJob(true); } }}>
        <Tabs.List className="tabs" aria-label="Scheduled task configuration"><Tabs.Trigger value="trigger" disabled={creatingTrigger || busy || operation.busy || childBusy}>Trigger</Tabs.Trigger><Tabs.Trigger value="job" disabled={creatingTrigger || busy || operation.busy || childBusy}>Job</Tabs.Trigger></Tabs.List>
        <Tabs.Content value="trigger" forceMount hidden={tab !== "trigger"} className="tab-content">
          <ReadNotice state={triggerState} />{trigger === undefined ? <p>Select one actual configured trigger above.</p> : <SchedulerTriggerContext
            key={JSON.stringify([trigger.applicationId, trigger.triggerId])} trigger={trigger} selected={form.triggerConfiguration}
            select={selection => change({ ...form, triggerConfiguration: selection })} refresh={() => refresh(value => value + 1)} revision={readRevision} onLocalState={markTriggerLocal} onExpanded={markTriggerExpanded}
            active={tab === "trigger" && !creatingTrigger} onBusyChanged={markTriggerBusy}
            current={!contextPaused && !triggerState.busy && !triggerState.stale && incomingTrigger === trigger}
            onConfigurationChanged={configurationChanged} onCandidatePayloadChanged={triggerCandidateChanged} onCalendarCandidateChanged={calendarCandidateChanged} suspended={configurationExpanded || creatingTrigger} />}
        </Tabs.Content>
        {jobVisited ? <Tabs.Content value="job" forceMount hidden={tab !== "job"} className="tab-content"><ReadNotice state={jobState} />
          {job === undefined ? <p>Select an exact registered Job above.</p> : <>
            <Facts><Fact label="Registered Job">{job.displayName}</Fact><Fact label="Owner">{job.key.ownerApplication}</Fact><Fact label="Definition version">{job.key.definitionVersion}</Fact>
              <Fact label="Input contract">{job.inputContract === undefined ? "Not declared" : `${job.inputContract.name} · v${job.inputContract.version}`}</Fact>
              <Fact label="Execution contract">{job.executionSupport === undefined ? "Not declared" : `${job.executionSupport.currentContract.name} · v${job.executionSupport.currentContract.version}`}</Fact></Facts>
            <SchedulerConfiguration key={schedulerKey(job.key)} applicationId={app} definition={job} selected={form.jobConfiguration}
              change={selection => change({ ...form, jobConfiguration: selection })} title="Job settings" revision={readRevision} onLocalState={markJobLocal} onExpanded={markJobExpanded}
              active={tab === "job" && !creatingTrigger} onBusyChanged={markJobBusy}
              onConfigurationChanged={configurationChanged} onCandidatePayloadChanged={jobCandidateChanged} suspended={configurationExpanded || creatingTrigger} />
          </>}
        </Tabs.Content> : null}
      </Tabs.Root>
      <section className="card"><h3>Whole Scheduled Task preview</h3><p>Preview checks this one Task, its mappings, inherited identity and exact selected settings from either contextual tab.</p>
        <button type="button" className="primary" disabled={!freshPreview || changedBaseline} onClick={() => { void previewWhole(); }}>Preview task</button>
        {preview === undefined ? <p>No current whole-task preview.</p> : <>
          <Badge tone={preview.task.valid ? "good" : "warning"}>{preview.task.valid ? "Native Task validation passed" : "Task is not ready"}</Badge>
          <p>{preview.task.activationState}</p>{mappingIssues.length === 0 ? null : <p className="validation" role="status">{mappingIssues.length} input mapping issue{mappingIssues.length === 1 ? "" : "s"}. Open Job input mapping above to review them.</p>}
          {preview.task.issues.filter(issue => !mappingIssues.includes(issue)).length === 0 ? null : <details><summary>Other validation issues · {preview.task.issues.length - mappingIssues.length}</summary>
            <ul>{preview.task.issues.filter(issue => !mappingIssues.includes(issue)).map(issue => <li key={issue.path + issue.code}>{issue.message}</li>)}</ul></details>}
          {!preview.hasCandidates ? null : <p className="notice">Preview includes unpublished local Configuration. It has not saved or deployed Configuration, saved a Task, created a run or activated anything.</p>}
          <p>{preview.task.impactFullyDisclosed ? "The native owner reports complete affected-task disclosure." : "Shared affected-task impact is not fully disclosed. Editing this Task does not rewrite its shared source or Job."}</p>
          {preview.task.affectedTasks.map(item => <p key={item.applicationId + item.taskId}>{item.name} · revision {item.revision}</p>)}
          {preview.calendar === undefined ? <p>Source-driven timing: no authoritative calendar instants are supplied for this source. No next time is invented.</p>
            : <><p>Upcoming occurrences · {preview.calendarDefinition?.timeZoneId ?? "UTC"}</p>
              {preview.calendar.nextOccurrencesUtc.map(value => <p key={value}>{preview.calendarDefinition === undefined ? null : <strong>{schedulerOccurrenceLabel(value, preview.calendarDefinition)}</strong>} <span className="muted">(<Timestamp value={value} />)</span></p>)}
              {preview.calendar.issues.map(issue => <p key={issue.path + issue.code}>{issue.code}</p>)}</>}
          <TechnicalDetails fields={[{ label: "Inherited application", value: preview.task.inheritedExecutionIdentity?.application },
            { label: "Inherited environment", value: preview.task.inheritedExecutionIdentity?.environment }, { label: "Inherited issuer", value: preview.task.inheritedExecutionIdentity?.issuer },
            { label: "Inherited subject", value: preview.task.inheritedExecutionIdentity?.subject }, { label: "Inherited profile", value: preview.task.inheritedExecutionIdentity?.profileId },
            { label: "Preview digest", value: preview.task.draftDigest }, { label: "Source precondition", value: preview.task.triggerETag }]} />
        </>}
      </section>
      <label>Reason / note<input value={reason} maxLength={1024} disabled={busy || operation.busy} onChange={event => setReason(event.target.value)} /></label>
      <div className="metadata-actions"><button disabled={!fresh || reason.trim() === "" || changedBaseline || !reviewedForSave || (created ? !allowed("updateSchedulerTask") : !canCreate)}
        onClick={() => { void save(); }}>Save task</button>
        {!created ? null : <><button disabled={!fresh || reason.trim() === "" || changedBaseline || draftOwner.view.draft?.dirty || !allowed("changeSchedulerTaskState")} onClick={() => { void state("activate"); }}>Activate</button>
          {["enable", "disable", "retire"].map(intent => <button key={intent} disabled={!fresh || reason.trim() === "" || changedBaseline || draftOwner.view.draft?.dirty || !allowed("changeSchedulerTaskState")}
            onClick={() => { void state(intent); }}>{intent[0]!.toUpperCase() + intent.slice(1)} Task</button>)}
          <button disabled={!fresh || reason.trim() === "" || !allowed("runSchedulerTaskNow") || draftOwner.view.draft?.dirty} onClick={() => { void manual(); }}>Run now</button></>}
      </div><SchedulerOriginalResults operation={operation} recovered={value => {
        if (schedulerOperationClean(value)) {
          if (["taskCreated", "taskUpdated"].includes(value!.original!.result!.kind)) { markCreated(true); }
          refresh(value => value + 1); setMessage("The original step is confirmed. Your local Task draft is retained; compare it with the refreshed current revision before another change.");
        }
      }} />
      <TechnicalDetails fields={[{ label: "Task ID", value: taskId }, { label: "Desired Task ETag", value: task?.eTag },
        { label: "Selected Job ID", value: form.job?.definitionId }, { label: "Selected Job scope", value: form.job?.executionScope },
        { label: "Selected source application ID", value: form.trigger?.applicationId }, { label: "Selected trigger ID", value: form.trigger?.triggerId }]} />
      <SchedulerTriggerCreation open={creatingTrigger} applicationId={form.trigger?.applicationId ?? sourceApplication} close={() => showTriggerCreation(false)}
        created={triggerId => { const cleared = clearSchedulerTrigger(form); change({ ...cleared,
          trigger: { applicationId: form.trigger?.applicationId ?? sourceApplication, triggerId }, mappings: [] }); showTriggerCreation(false); refresh(value => value + 1); }} />
    </>}
  </>;
}

function SchedulerMappings({ value, change, disabled }: { readonly value: readonly SchedulerInputMapping[]; readonly change: (value: readonly SchedulerInputMapping[]) => void; readonly disabled: boolean }) {
  const mappingTypeId = useId();
  function update(index: number, mapping: SchedulerInputMapping) { change(value.map((item, position) => position === index ? mapping : item)); }
  return <section className="metadata-editor"><h3>Invocation input mappings</h3><p>These values are invocation input, not persistent settings. The native preview checks required fields, exact types, overlaps and complete input size.</p>
    {value.map((item, index) => <fieldset key={index} disabled={disabled}><legend>Mapping {index + 1}</legend>
      <label>Target JSON pointer<input value={item.targetPath} maxLength={1024} onChange={event => update(index, { ...item, targetPath: event.target.value })} /></label>
      <label htmlFor={`${mappingTypeId}-${index}`}>Mapping type</label><select id={`${mappingTypeId}-${index}`} value={item.kind} onChange={event => update(index, { targetPath: item.targetPath, kind: event.target.value,
        ...(event.target.value === "constant" ? { constantJson: "null" } : event.target.value === "transform" ? { sourcePath: "", transformation: { name: "cis.scheduler.calendar-local-date", version: 1 }, parametersJson: '{"timeZoneId":"UTC"}' } : { sourcePath: "" }) })}>
        <option value="constant">Exact JSON constant</option><option value="field">Event field</option><option value="transform">Calendar local date v1</option></select>
      {item.kind === "constant" ? <><label htmlFor={`${mappingTypeId}-constant-${index}`}>Exact constant JSON</label><textarea id={`${mappingTypeId}-constant-${index}`}
        value={item.constantJson ?? ""} maxLength={65536} onChange={event => update(index, { ...item, constantJson: event.target.value })} /></>
        : <label>Event field JSON pointer<input value={item.sourcePath ?? ""} maxLength={1024} onChange={event => update(index, { ...item, sourcePath: event.target.value })} /></label>}
      {item.kind !== "transform" ? null : <label>Closed time zone parameters JSON<input value={item.parametersJson ?? ""} maxLength={1024} onChange={event => update(index, { ...item, parametersJson: event.target.value })} /></label>}
      <button type="button" onClick={() => change(value.filter((_, position) => position !== index))}>Remove mapping {index + 1}</button>
    </fieldset>)}
    <button type="button" disabled={disabled || value.length >= 64} onClick={() => change([...value, { targetPath: "", kind: "constant", constantJson: "null" }])}>Add input mapping</button>
  </section>;
}
