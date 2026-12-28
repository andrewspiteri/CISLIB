"use client";

import { useCallback, useEffect, useId, useRef, useState } from "react";
import Link from "next/link";
import * as Tabs from "@radix-ui/react-tabs";
import type { CapabilityDefinition, SchedulerInputMapping, SchedulerTask, SchedulerTaskPreview, SchedulerTrigger } from "@cislib/management-client";
import { encodeScheduler } from "@cislib/management-client";
import type { PortalApplication, PortalReply } from "../portal-model.ts";
import { featureQuery } from "../portal-catalog.ts";
import { capturePortalContext, portalContextHeader, portalContextKey } from "../portal-context.ts";
import { ProtectedStateOwner } from "../protected-state.ts";
import { schedulerOperationClean, schedulerKey } from "../scheduler-model.ts";
import { clearSchedulerTrigger, schedulerEditorDefinition, seedSchedulerEditor, selectSchedulerJob, selectSchedulerTrigger } from "../scheduler-editor-model.ts";
import type { SchedulerEditorDraft } from "../scheduler-editor-model.ts";
import { schedulerRoute } from "../scheduler-routes.ts";
import type { ListContext } from "./application-detail";
import { useProtectedPortal } from "./protected-context";
import { SchedulerOriginalResults, useSchedulerCommand } from "./scheduler-command";
import { SchedulerConfiguration, SchedulerDefinitionPicker, SchedulerSourcePicker } from "./scheduler-selectors";
import { SchedulerTriggerContext, SchedulerTriggerCreation } from "./scheduler-trigger";
import { Badge, Facts, Fact, ReadNotice, TechnicalDetails, Timestamp, queryUrl, ready, usePortalRead } from "./shared";

interface Baseline { readonly applicationId: string; readonly taskId: string; readonly task?: SchedulerTask; }
interface CombinedPreview { readonly task: SchedulerTaskPreview; readonly calendar?: SchedulerTaskPreview; readonly generation: number; }

export function SchedulerTaskEditor({ application, taskId, create, context }: {
  readonly application: PortalApplication; readonly taskId: string; readonly create: boolean; readonly context: ListContext;
}) {
  const resourceMappingId = useId();
  const app = application.applicationId, base = `/api/portal/applications/${app}/scheduler`;
  const { owner: portal, snapshot: session } = useProtectedPortal();
  const [draftOwner] = useState(() => new ProtectedStateOwner<Baseline>({ context: session.context, receipts: portal.receipts }));
  const [previewOwner] = useState(() => new ProtectedStateOwner<CombinedPreview>({ context: session.context, receipts: portal.receipts }));
  const [revision, refresh] = useState(0), [generation, changeGeneration] = useState(0), [, redraw] = useState(0);
  const [created, markCreated] = useState(!create), [tab, setTab] = useState("trigger"), [jobVisited, visitJob] = useState(false);
  const [sourceApplication, chooseSourceApplication] = useState(app), [creatingTrigger, showTriggerCreation] = useState(false);
  const [reason, setReason] = useState(""), [busy, setBusy] = useState(false), [message, setMessage] = useState<string>();
  const [jobLocal, setJobLocal] = useState(false), [triggerLocal, setTriggerLocal] = useState(false);
  const [jobExpanded, setJobExpanded] = useState(false), [triggerExpanded, setTriggerExpanded] = useState(false);
  const configurationExpanded = jobExpanded || triggerExpanded;
  const contextPaused = configurationExpanded || creatingTrigger;
  const retainedTask = useRef<SchedulerTask | undefined>(undefined), retainedJob = useRef<CapabilityDefinition | undefined>(undefined), retainedTrigger = useRef<SchedulerTrigger | undefined>(undefined);
  const pending = useRef(false), active = useRef(true), seeded = useRef<string | undefined>(undefined);
  const taskState = usePortalRead<SchedulerTask>(created && !contextPaused ? `${base}/tasks/${taskId}` : null, revision);
  const capabilities = usePortalRead<readonly { operationId: string; allowed: boolean }[]>(contextPaused ? null : `${base}/capabilities`, revision);
  if (!contextPaused) { retainedTask.current = ready(taskState); }
  const task = ready(taskState) ?? (contextPaused ? retainedTask.current : undefined);
  const sessionKey = session.context === undefined ? undefined : portalContextKey(session.context);
  useEffect(() => { const a = portal.register(draftOwner), b = portal.register(previewOwner); return () => { a(); b(); }; }, [portal, draftOwner, previewOwner]);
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
  const jobState = usePortalRead<CapabilityDefinition>(contextPaused || form?.job === undefined ? null : queryUrl(`${base}/definition`, featureQuery(form.job)), revision);
  const triggerState = usePortalRead<SchedulerTrigger>(contextPaused || form?.trigger === undefined ? null
    : `/api/portal/applications/${form.trigger.applicationId}/scheduler/triggers/${form.trigger.triggerId}`, revision);
  if (!contextPaused) { retainedJob.current = ready(jobState); retainedTrigger.current = ready(triggerState); }
  const job = ready(jobState) ?? (contextPaused ? retainedJob.current : undefined), trigger = ready(triggerState) ?? (contextPaused ? retainedTrigger.current : undefined);
  const currentPreview = previewOwner.view.snapshot;
  const preview = currentPreview !== undefined && sessionKey !== undefined && portalContextKey(currentPreview.context) === sessionKey
    && currentPreview.value.generation === generation ? currentPreview.value : undefined;
  const operation = useSchedulerCommand({ family: "management.scheduler.task.write", target: { applicationId: app, taskId } });
  const childBlocked = jobLocal || triggerLocal;
  const unsupported = task !== undefined && (!["disabled", "pending", "active", "retired"].includes(task.state)
    || !["constant", "field"].includes(task.definition.resource.kind)
    || task.definition.inputMappings.some(mapping => !["constant", "field", "transform"].includes(mapping.kind)
      || mapping.kind === "transform" && (mapping.transformation?.name !== "cis.scheduler.calendar-local-date" || mapping.transformation.version !== 1))
    || task.definition.executionProfileId !== undefined && task.definition.executionProfileId !== "app-default");
  const fresh = !session.blocked && session.verification === undefined && draftOwner.view.canWrite && !busy && !operation.busy
    && !childBlocked && !contextPaused && !unsupported && (!created || task !== undefined && !taskState.busy && !taskState.stale);
  const changedBaseline = task !== undefined && form?.baselineETag !== task.eTag;
  const reviewedValid = preview?.task.valid === true && (preview.calendar === undefined || preview.calendar.valid);
  const allowed = (name: string) => task?.actions?.some(action => action.operationId === name && action.supported && action.allowed) === true;
  const canCreate = ready(capabilities)?.some(item => item.operationId === "createSchedulerTask" && item.allowed) === true && !capabilities.busy && !capabilities.stale;
  const markJobLocal = useCallback((value: boolean) => setJobLocal(value), []), markTriggerLocal = useCallback((value: boolean) => setTriggerLocal(value), []);
  const markJobExpanded = useCallback((value: boolean) => setJobExpanded(value), []), markTriggerExpanded = useCallback((value: boolean) => setTriggerExpanded(value), []);
  function change(value: SchedulerEditorDraft) {
    if (session.blocked || busy || operation.busy || childBlocked) { return; }
    const raw = JSON.stringify(value);
    if (draftOwner.editDraft(raw).kind !== "changed") { setMessage("The previous Task draft is retained. Keep all isolated drafts within the existing256 KiB limit."); return; }
    previewOwner.selectTarget(undefined); changeGeneration(value => value + 1); redraw(value => value + 1); setMessage(undefined);
  }
  async function previewWhole() {
    if (!fresh || form === undefined || pending.current || changedBaseline) { return; }
    pending.current = true; setBusy(true); setMessage(undefined);
    const capturedGeneration = generation, epoch = portal.getSnapshot().epoch;
    try {
      const definition = schedulerEditorDefinition(form);
      const command = { commandVersion: 1 as const, definition, ...(created ? { taskId } : {}) };
      await encodeScheduler("SchedulerTaskPreviewCommand", command, "request");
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
        const calendar = trigger?.calendar === undefined ? undefined : await call(`${base}/calendar/preview`, { commandVersion: 1,
          calendar: trigger.calendar, fromUtc: new Date().toISOString().replace("Z", "0000Z"), count: 5 });
        return { state: "ready", context: checked.context, value: { task: checked.value,
          ...(calendar === undefined ? {} : { calendar: calendar.value }), generation: capturedGeneration } };
      });
      redraw(value => value + 1);
    } catch (error) { if (active.current) { setMessage(error instanceof Error ? error.message : "Complete the Task and its exact mappings before native preview."); } }
    finally { pending.current = false; if (active.current) { setBusy(false); } }
  }
  async function save() {
    if (!fresh || form === undefined || changedBaseline || !reviewedValid || preview?.task.draftDigest === undefined
      || preview.task.triggerETag === undefined || (created ? !allowed("updateSchedulerTask") : !canCreate)) { return; }
    const body = { commandVersion: 1, taskId, definition: schedulerEditorDefinition(form), reason,
      previewDigest: preview.task.draftDigest, expectedTriggerETag: preview.task.triggerETag };
    const result = await operation.start(created ? `${base}/tasks/${taskId}` : `${base}/tasks`, created ? "PUT" : "POST", body, created ? form.baselineETag : "*");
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
        <label><input type="checkbox" checked={form.enabled} disabled={busy || operation.busy || childBlocked} onChange={event => change({ ...form, enabled: event.target.checked })} />Enabled desired Task</label>
        <div className="detail-grid"><SchedulerSourcePicker applicationId={app} environment={application.environment}
          sourceApplicationId={form.trigger?.applicationId ?? sourceApplication} selected={form.trigger?.triggerId} pinned={trigger}
          changeOwner={value => { chooseSourceApplication(value); change(clearSchedulerTrigger(form)); }}
          change={value => change(selectSchedulerTrigger(form, value))} revision={revision} suspendReads={configurationExpanded || creatingTrigger}
          disabled={busy || operation.busy || childBlocked || configurationExpanded || creatingTrigger} />
          <SchedulerDefinitionPicker applicationId={app} kind="job" selected={form.job} pinned={job}
            change={value => change(selectSchedulerJob(form, value.key))} revision={revision} suspendReads={configurationExpanded || creatingTrigger}
            disabled={busy || operation.busy || childBlocked || configurationExpanded || creatingTrigger} /></div>
        <button type="button" disabled={busy || operation.busy || childBlocked || configurationExpanded} onClick={() => showTriggerCreation(true)}>Create a supported configured trigger</button>
        <label htmlFor={resourceMappingId}>Resource mapping</label><select id={resourceMappingId} value={form.resourceKind} disabled={busy || operation.busy || childBlocked} onChange={event => change({ ...form,
          resourceKind: event.target.value as "constant" | "field", resourceValue: "" })}><option value="constant">Fixed resource</option><option value="field">Exact string event field</option></select>
        <label>{form.resourceKind === "constant" ? "Resource" : "Event field JSON pointer"}<input value={form.resourceValue} disabled={busy || operation.busy || childBlocked}
          maxLength={1024} onChange={event => change({ ...form, resourceValue: event.target.value })} /></label>
        <SchedulerMappings value={form.mappings} change={mappings => change({ ...form, mappings })} disabled={busy || operation.busy || childBlocked} />
        <p>Execution identity is inherited from the actual application workload. Alternate delegation is unsupported.</p>
        {form.retry === undefined ? null : <Facts><Fact label="Current business retry limit">{form.retry.maximumAttempts}</Fact>
          <Fact label="Current initial / maximum delay (ms)">{form.retry.initialDelayMs} / {form.retry.maximumDelayMs}</Fact></Facts>}
        <label><input type="checkbox" checked={form.retry?.enabled === true} disabled={busy || operation.busy || childBlocked} onChange={event => change({ ...form,
          retry: { enabled: event.target.checked, maximumAttempts: 3, initialDelayMs: "5000", maximumDelayMs: "60000" } })} />Automatic business retry (three attempts,5–60 seconds)</label>
      </section>
      {childBlocked ? <p className="notice">Finish or explicitly cancel local Configuration editing before changing selectors or previewing the whole Task. Saved/deployed steps remain separate.</p> : null}
      {configurationExpanded ? <p className="muted">Close Configuration versions before changing the main selectors or opening the other contextual tab. The Task draft is retained.</p> : null}
      <Tabs.Root value={tab} onValueChange={value => { if (contextPaused || childBlocked) { return; } setTab(value); if (value === "job") { visitJob(true); } }}>
        <Tabs.List className="tabs" aria-label="Scheduled task configuration"><Tabs.Trigger value="trigger" disabled={contextPaused || childBlocked}>Trigger</Tabs.Trigger><Tabs.Trigger value="job" disabled={contextPaused || childBlocked}>Job</Tabs.Trigger></Tabs.List>
        <Tabs.Content value="trigger" forceMount hidden={tab !== "trigger"} className="tab-content">
          <ReadNotice state={triggerState} />{trigger === undefined ? <p>Select one actual configured trigger above.</p> : <SchedulerTriggerContext
            key={JSON.stringify([trigger.applicationId, trigger.triggerId])} trigger={trigger} selected={form.triggerConfiguration}
            select={selection => change({ ...form, triggerConfiguration: selection })} refresh={() => refresh(value => value + 1)} revision={revision} onLocalState={markTriggerLocal} onExpanded={markTriggerExpanded} suspended={contextPaused} />}
        </Tabs.Content>
        {jobVisited ? <Tabs.Content value="job" forceMount hidden={tab !== "job"} className="tab-content"><ReadNotice state={jobState} />
          {job === undefined ? <p>Select an exact registered Job above.</p> : <>
            <Facts><Fact label="Registered Job">{job.displayName}</Fact><Fact label="Definition version">{job.key.definitionVersion}</Fact>
              <Fact label="Input contract">{job.inputContract === undefined ? "Not declared" : `${job.inputContract.name} · v${job.inputContract.version}`}</Fact>
              <Fact label="Execution contract">{job.executionSupport === undefined ? "Not declared" : `${job.executionSupport.currentContract.name} · v${job.executionSupport.currentContract.version}`}</Fact>
              <Fact label="Supported starts">{job.executionSupport?.supportedStarts.map(item => `${item.name}/v${item.version}`).join(", ")}</Fact>
              <Fact label="Supported recovery">{job.executionSupport?.supportedRecoveries.map(item => `${item.name}/v${item.version}`).join(", ") || "None declared"}</Fact></Facts>
            <p>Registered contracts describe installed support. Actual compatible workers and native authority still determine entry; release labels grant no permission.</p>
            <SchedulerConfiguration key={schedulerKey(job.key)} applicationId={app} definition={job} selected={form.jobConfiguration}
              change={selection => change({ ...form, jobConfiguration: selection })} title="Persistent Job defaults" revision={revision} onLocalState={markJobLocal} onExpanded={markJobExpanded} suspended={contextPaused} />
          </>}
        </Tabs.Content> : null}
      </Tabs.Root>
      <section className="card"><h3>Whole Scheduled Task preview</h3><p>Preview checks this one Task, its mappings, inherited identity and exact selected settings from either contextual tab.</p>
        <button type="button" disabled={!fresh || changedBaseline} onClick={() => { void previewWhole(); }}>Preview whole Scheduled Task</button>
        {preview === undefined ? <p>No current whole-task preview.</p> : <>
          <Badge tone={preview.task.valid ? "good" : "warning"}>{preview.task.valid ? "Native Task validation passed" : "Task is not ready"}</Badge>
          <p>{preview.task.activationState}</p>{preview.task.issues.length === 0 ? null : <ul>{preview.task.issues.map(issue => <li key={issue.path + issue.code}>{issue.path}: {issue.code}</li>)}</ul>}
          <p>{preview.task.impactFullyDisclosed ? "The native owner reports complete affected-task disclosure." : "Shared affected-task impact is not fully disclosed. Editing this Task does not rewrite its shared source or Job."}</p>
          {preview.task.affectedTasks.map(item => <p key={item.applicationId + item.taskId}>{item.name} · revision {item.revision}</p>)}
          {preview.calendar === undefined ? <p>Source-driven timing: no authoritative calendar instants are supplied for this source. No next time is invented.</p>
            : <><p>Calendar preview uses the native evaluator and selected time zone. It is a separate read, not a combined transaction.</p>
              {preview.calendar.nextOccurrencesUtc.map(value => <p key={value}><Timestamp value={value} /></p>)}
              {preview.calendar.issues.map(issue => <p key={issue.path + issue.code}>{issue.code}</p>)}</>}
          <TechnicalDetails fields={[{ label: "Inherited application", value: preview.task.inheritedExecutionIdentity?.application },
            { label: "Inherited environment", value: preview.task.inheritedExecutionIdentity?.environment }, { label: "Inherited issuer", value: preview.task.inheritedExecutionIdentity?.issuer },
            { label: "Inherited subject", value: preview.task.inheritedExecutionIdentity?.subject }, { label: "Inherited profile", value: preview.task.inheritedExecutionIdentity?.profileId },
            { label: "Preview digest", value: preview.task.draftDigest }, { label: "Source precondition", value: preview.task.triggerETag }]} />
        </>}
      </section>
      <label>Reason / note<input value={reason} maxLength={1024} disabled={busy || operation.busy} onChange={event => setReason(event.target.value)} /></label>
      <div className="metadata-actions"><button className="primary" disabled={!fresh || reason.trim() === "" || changedBaseline || !reviewedValid || (created ? !allowed("updateSchedulerTask") : !canCreate)}
        onClick={() => { void save(); }}>Save Scheduled Task</button>
        {!created ? null : <><button disabled={!fresh || reason.trim() === "" || changedBaseline || draftOwner.view.draft?.dirty || !allowed("changeSchedulerTaskState")} onClick={() => { void state("activate"); }}>Activate desired revision</button>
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
