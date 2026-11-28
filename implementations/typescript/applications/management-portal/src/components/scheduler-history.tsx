"use client";

import Link from "next/link";
import { useId, useRef, useState } from "react";
import type { Page, SchedulerActor, SchedulerCapturedSettings, SchedulerEvent, SchedulerExecutionIdentity,
  SchedulerRun, WorkerBuildReference } from "@cislib/management-client";
import type { HistoryAttempt, HistoryRunDetail } from "../scheduler-history-model.ts";
import { historyAge, historyLabel, jobHistoryRoute } from "../scheduler-history-model.ts";
import { schedulerRoute } from "../scheduler-routes.ts";
import { useProtectedPortal } from "./protected-context";
import { SchedulerOriginalResults, useSchedulerCommand } from "./scheduler-command";
import { Badge, Empty, Fact, Facts, Pager, Panel, ReadNotice, TechnicalDetails, Timestamp, queryUrl, ready, usePages, usePortalRead } from "./shared";

interface EventSelection { readonly triggerApplicationId: string; readonly triggerId: string; readonly eventId: string; }
interface HistoryScopeProps {
  readonly applicationId: string;
  readonly taskId?: string;
  readonly job?: { readonly executionScope: string; readonly jobId: string };
  readonly resourceId?: string;
}
type Selection = { readonly kind: "run"; readonly runId: string }
  | { readonly kind: "event"; readonly event: EventSelection; readonly backRunId?: string };

/** The existing protected owner clears records, filters and selected detail on every session epoch. */
export function SchedulerRunHistory(props: HistoryScopeProps) {
  const { snapshot } = useProtectedPortal();
  return snapshot.blocked ? <p className="notice" role="status">Refresh this protected view to continue.</p>
    : <HistoryScope key={JSON.stringify([snapshot.epoch, props])} {...props} />;
}

function HistoryScope({ applicationId, taskId, job, resourceId }: HistoryScopeProps) {
  const stateId = useId();
  const [filters, setFilters] = useState<Record<string, string>>({});
  const [revision, refresh] = useState(0);
  const [selected, select] = useState<Selection>();
  const origin = useRef<HTMLElement | null>(null), heading = useRef<HTMLHeadingElement>(null);
  const scope = taskId !== undefined ? { taskId } : job === undefined ? {} : { executionScope: job.executionScope, jobId: job.jobId };
  const pages = usePages(JSON.stringify([applicationId, scope, resourceId, filters]), undefined);
  const base = `/api/portal/applications/${applicationId}/scheduler`;
  const read = usePortalRead<Page<SchedulerRun>>(taskId === undefined && job === undefined ? null
    : queryUrl(`${base}/runs`, { ...scope, ...(resourceId === undefined ? {} : { resourceId }), ...filters, cursor: pages.cursor }), revision);
  const value = ready(read);
  function openRun(runId: string, button?: HTMLElement) {
    if (button !== undefined) { origin.current = button; }
    select({ kind: "run", runId });
  }
  return <section className="card scheduler-history" aria-label={taskId === undefined ? "Job run history" : "Task run history"}>
    <div className="section-heading"><div><h2 ref={heading} tabIndex={-1}>{taskId === undefined ? "Job run history" : "Task run history"}</h2>
      <p>Each row is one logical run. Its attempts do not create additional completed business runs.</p></div>
      <button type="button" disabled={read.busy} onClick={() => { select(undefined); refresh(number => number + 1); }}>Refresh history</button></div>
    {taskId === undefined && job === undefined ? <Empty title="Select an exact task or job">A reported observation does not establish a Task or Event association.</Empty> : <>
      <form className="metadata-editor" aria-label="History filters" onSubmit={event => {
        event.preventDefault();
        const data = new FormData(event.currentTarget), next: Record<string, string> = {};
        for (const field of ["state", "resourceId", "applicationVersion", "buildId", "fromUtc", "untilUtc", "executionContractName", "executionContractVersion"]) {
          if (field === "resourceId" && resourceId !== undefined) { continue; }
          const item = data.get(field);
          if (typeof item === "string" && item !== "") { next[field] = item; }
        }
        select(undefined); pages.reset(); setFilters(next);
      }}>
        <div><label htmlFor={stateId}>Run state</label><select id={stateId} name="state" defaultValue=""><option value="">All recorded states</option>
          {["pending", "admitted", "running", "retryPending", "succeeded", "failed", "cancelled", "outcomeUnknown"].map(item => <option key={item} value={item}>{historyLabel(item)}</option>)}</select></div>
        {resourceId === undefined ? <label>Resource<input name="resourceId" maxLength={256} /></label> : null}
        <label>Any attempt's reported application version<input name="applicationVersion" maxLength={256} /></label>
        <details><summary>More history filters</summary>
          <label>Any attempt's reported build ID<input name="buildId" maxLength={256} /></label>
          <label>Created from UTC<input name="fromUtc" placeholder="2026-11-28T00:00:00.0000000Z" maxLength={28} /></label>
          <label>Created through UTC<input name="untilUtc" placeholder="2026-11-29T00:00:00.0000000Z" maxLength={28} /></label>
          <label>Captured execution contract<input name="executionContractName" maxLength={128} /></label>
          <label>Execution contract version<input name="executionContractVersion" inputMode="numeric" maxLength={10} /></label>
        </details><button type="submit" disabled={read.busy}>Apply history filters</button>
      </form>
      <ReadNotice state={read} restart={() => { select(undefined); pages.reset(); }} />
      {value === undefined ? null : <><RunTable runs={value.items} disabled={read.busy || read.stale === true} openRun={openRun} />
        <Pager pages={pages} nextCursor={value.nextCursor} busy={read.busy} changed={() => select(undefined)} label="Logical run page" /></>}
    </>}
    <HistoryPanel applicationId={applicationId} selected={selected} select={select} origin={origin.current} fallback={heading.current}
      changed={() => refresh(number => number + 1)} />
  </section>;
}

function RunTable({ runs, disabled, openRun }: { readonly runs: readonly SchedulerRun[]; readonly disabled: boolean;
  readonly openRun: (id: string, button?: HTMLElement) => void }) {
  return <div className="table-frame"><table><thead><tr><th>Created / scheduled</th><th>Resource</th><th>Logical outcome</th><th>Attempts</th><th>Details</th></tr></thead><tbody>
    {runs.map(run => <tr key={run.runId} data-run-id={run.runId}><td><Timestamp value={run.createdAtUtc} />
      {run.scheduledAtUtc === undefined ? null : <span className="row-subtitle">Scheduled <Timestamp value={run.scheduledAtUtc} /></span>}</td>
      <td>{run.resourceId}<span className="row-subtitle">Job {run.job.definitionId} · definition v{run.job.definitionVersion}</span></td>
      <td><Badge>{historyLabel(run.state)}</Badge>{run.businessOutcome === undefined ? null : <span className="row-subtitle">Business: {historyLabel(run.businessOutcome)}</span>}
        {run.waitingReason === undefined && run.workerWaitingReason === undefined ? null : <span className="row-subtitle">{historyLabel(run.waitingReason ?? run.workerWaitingReason)}</span>}
        {run.cancellationRequested ? <span className="row-subtitle">Cancellation requested</span> : null}</td>
      <td>{run.attemptCount}</td><td><button type="button" disabled={disabled} onClick={event => openRun(run.runId, event.currentTarget)}>View run</button>
        <Link href={schedulerRoute({ applicationId: run.applicationId, taskId: run.taskId })}>Scheduled Task</Link></td></tr>)}
  </tbody></table>{runs.length === 0 ? <Empty title="No logical runs on this page">Only the current authorized scope is shown. An empty page does not establish an overall execution count.</Empty> : null}</div>;
}

function HistoryPanel({ applicationId, selected, select, origin, fallback, changed }: { readonly applicationId: string;
  readonly selected: Selection | undefined; readonly select: (value: Selection | undefined) => void;
  readonly origin: HTMLElement | null; readonly fallback: HTMLElement | null; readonly changed: () => void }) {
  return <Panel open={selected !== undefined} close={() => select(undefined)} title={selected?.kind === "event" ? "Source event details" : "Run details"}
    eyebrow="Recorded scheduler history" subtitle="Original execution facts and separate recovery observations" origin={origin} fallback={fallback}>
    {selected === undefined ? null : selected.kind === "run" ? <RunDetails key={selected.runId} applicationId={applicationId} runId={selected.runId}
      changed={changed} event={event => select({ kind: "event", event, backRunId: selected.runId })} /> : <>
      {selected.backRunId === undefined ? null : <button type="button" onClick={() => select({ kind: "run", runId: selected.backRunId! })}>Back to run</button>}
      <EventDetails applicationId={applicationId} target={selected.event} openRun={id => select({ kind: "run", runId: id })} />
    </>}
  </Panel>;
}

function RunDetails({ applicationId, runId, changed, event }: { readonly applicationId: string; readonly runId: string;
  readonly changed: () => void; readonly event: (value: EventSelection) => void }) {
  const [revision, refresh] = useState(0), [reason, setReason] = useState("");
  const base = `/api/portal/applications/${applicationId}/scheduler/runs/${runId}`;
  const read = usePortalRead<HistoryRunDetail>(base, revision), detail = ready(read), run = detail?.run;
  const operation = useSchedulerCommand({ family: "management.scheduler.run.write", target: { applicationId, runId } });
  const action = run?.actions?.find(item => item.operationId === "cancelSchedulerRun");
  return <><ReadNotice state={read} /><SchedulerOriginalResults operation={operation} />{run === undefined || detail === undefined ? null : <>
    <Facts><Fact label="Run state">{historyLabel(run.state)}</Fact><Fact label="Business outcome">{historyLabel(run.businessOutcome)}</Fact>
      <Fact label="Resource">{run.resourceId}</Fact><Fact label="Task revision">{run.taskRevision}</Fact>
      <Fact label="Job">{run.job.definitionId}</Fact><Fact label="Job definition version">{run.job.definitionVersion}</Fact>
      <Fact label="Created"><Timestamp value={run.createdAtUtc} /></Fact><Fact label="Intended schedule"><Timestamp value={run.scheduledAtUtc} /></Fact>
      <Fact label="Completed observation"><Timestamp value={run.completedAtUtc} /></Fact>
      <Fact label="Cancellation">{run.cancellationRequested === undefined ? "Not reported"
        : run.cancellationRequested ? "Requested; does not establish code stopped" : "Not requested"}</Fact>
      <Fact label="Waiting reason">{historyLabel(run.waitingReason)}</Fact><Fact label="Worker observation">{historyLabel(run.workerWaitingReason)}</Fact>
      <Fact label="Worker observation age">{historyAge(run.workerWaitingReceivedAtUtc)}</Fact></Facts>
    <TechnicalDetails fields={[{ label: "Run ID", value: run.runId }, { label: "Application ID", value: run.applicationId },
      { label: "Task ID", value: run.taskId }, { label: "Job owner application", value: run.job.ownerApplication },
      { label: "Execution scope", value: run.job.executionScope }, { label: "Event ID", value: run.eventId },
      { label: "Trigger application ID", value: run.trigger.applicationId }, { label: "Trigger ID", value: run.trigger.triggerId },
      { label: "Correlation ID", value: run.correlationId }, { label: "Causation ID", value: run.causationId },
      { label: "Observed worker registration", value: run.workerWaitingRegistrationId }]} />
    <div className="inline-links"><Link href={schedulerRoute({ applicationId, taskId: run.taskId, view: "history" })}>Task history</Link>
      <Link href={jobHistoryRoute(applicationId, run.job.executionScope, run.job.definitionId)}>Job history</Link>
      <button type="button" disabled={read.busy || read.stale} onClick={() => event({ triggerApplicationId: run.trigger.applicationId, triggerId: run.trigger.triggerId, eventId: run.eventId })}>View source event</button></div>
    <h3>Original effect producer</h3><p>{historyLabel(detail.originalEffectProvenance?.state ?? "unknown")}. A later resolver does not replace the original producer.</p>
    {detail.originalEffectProvenance?.state !== "established" ? null : <>
      {detail.originalEffectProvenance.build === undefined ? null : <BuildFacts value={detail.originalEffectProvenance.build} />}
      {detail.originalEffectProvenance.executor === undefined ? null : <ExecutorFacts value={detail.originalEffectProvenance.executor} />}
      <TechnicalDetails fields={[{ label: "Original effect attempt ID", value: detail.originalEffectProvenance.attemptId }]} /></>}
    <h3>Captured execution</h3><p>{historyLabel(detail.capturedContentAccess)}. Current configuration and desired versions do not replace captured facts.</p>
    {detail.capsule === undefined ? null : <><ActorFacts title="Configured actor" value={detail.capsule.configuredBy} />
      <ActorFacts title="Event producer" value={detail.capsule.producer} /><ActorFacts title="Optional requester" value={detail.capsule.requestedBy} />
      <h4>Captured executor</h4><ExecutorFacts value={detail.capsule.executionIdentity} />
      <Facts><Fact label="Execution contract">{detail.capsule.executionContract.name} · v{detail.capsule.executionContract.version}</Fact>
        <Fact label="Original result contract">{detail.capsule.originalResultContract === undefined ? "Not declared" : `${detail.capsule.originalResultContract.name} · v${detail.capsule.originalResultContract.version}`}</Fact></Facts>
      <TechnicalDetails fields={[{ label: "Original operation", value: detail.capsule.originalOperation.operationName },
        { label: "Original operation scope", value: detail.capsule.originalOperation.requestedScope }, { label: "Original operation key", value: detail.capsule.originalOperation.key }]} />
      <CapturedValues title="Captured job configuration" value={detail.capsule.jobSettings} />
      {detail.capsule.triggerSettings === undefined ? null : <CapturedValues title="Captured trigger configuration" value={detail.capsule.triggerSettings} />}
      <details><summary>Captured input envelope</summary><pre className="configuration-json-readonly">{detail.capsule.inputEnvelopeJson}</pre></details></>}
    <Attempts applicationId={applicationId} runId={runId} revision={revision} />
    <section aria-label="Run cancellation"><h3>Cancellation</h3><p>A request does not establish that an entered callback stopped or that its effects rolled back.</p>
      {action === undefined ? <p>Current cancellation eligibility is not reported.</p> : <>
        <label>Cancellation reason<input value={reason} maxLength={512} onChange={event => setReason(event.target.value)} /></label>
        <button type="button" disabled={!action.supported || !action.allowed || read.busy || read.stale || operation.busy || reason.trim() === ""}
          onClick={() => { void operation.start(`${base}/cancellation`, "POST", { commandVersion: 1, intent: "cancel", reason }).then(() => { refresh(value => value + 1); changed(); }); }}>Request cancellation</button>
        {!action.allowed ? <p className="muted">Cancellation is unavailable for this current native state or authority.</p> : null}</>}
    </section>
  </>}</>;
}

function Attempts({ applicationId, runId, revision }: { readonly applicationId: string; readonly runId: string; readonly revision: number }) {
  const pages = usePages(JSON.stringify([applicationId, runId, "attempts"]), undefined);
  const read = usePortalRead<Page<HistoryAttempt>>(queryUrl(`/api/portal/applications/${applicationId}/scheduler/runs/${runId}/attempts`, { cursor: pages.cursor }), revision);
  const value = ready(read);
  return <section aria-label="Run attempts"><h3>Attempts</h3><p>Attempt observations are historical. Missing or old progress is not proof of current ownership or termination.</p>
    <ReadNotice state={read} restart={() => pages.reset()} />{value === undefined ? null : <>
      {value.items.map(attempt => <details className="configuration-publication" key={attempt.attemptId} data-attempt-id={attempt.attemptId}>
        <summary>Attempt {attempt.number} · {historyLabel(attempt.role)} · {historyLabel(attempt.state)} · reported v{attempt.build.applicationVersion}</summary>
        <BuildFacts value={attempt.build} /><ExecutorFacts value={attempt.executor} />
        <Facts><Fact label="Business completion">{historyLabel(attempt.businessCompletion)}</Fact><Fact label="Business outcome">{historyLabel(attempt.businessOutcome)}</Fact>
          <Fact label="Callback entry">{attempt.callbackEntered === undefined ? "Not reported" : attempt.callbackEntered ? "Confirmed entered" : "Confirmed not entered"}</Fact>
          <Fact label="Callback settlement">{attempt.callbackSettled === undefined ? "Not reported" : attempt.callbackSettled ? "Confirmed settled" : "Not confirmed settled"}</Fact>
          <Fact label="Cleanup success">{attempt.cleanupSucceeded === undefined ? "Not reported" : attempt.cleanupSucceeded ? "Successful" : "Not successful"}</Fact>
          <Fact label="Admission kind">{historyLabel(attempt.admissionKind)}</Fact><Fact label="Known duration">{attempt.durationMs === undefined ? "Not reported" : `${attempt.durationMs} ms`}</Fact>
          <Fact label="Admitted"><Timestamp value={attempt.admittedAtUtc} /></Fact><Fact label="Entered"><Timestamp value={attempt.enteredAtUtc} /></Fact>
          <Fact label="Observed"><Timestamp value={attempt.observedAtUtc} /></Fact><Fact label="Received"><Timestamp value={attempt.receivedAtUtc} /></Fact>
          <Fact label="Settled observation"><Timestamp value={attempt.settledAtUtc} /></Fact><Fact label="Observation age">{historyAge(attempt.receivedAtUtc)}</Fact>
          <Fact label="Progress completed">{attempt.progress?.completed ?? "Unknown"}</Fact><Fact label="Progress total">{attempt.progress?.total ?? "Unknown"}</Fact>
          <Fact label="Progress observation" wide>{attempt.progress?.message ?? "Not reported"}</Fact></Facts>
        {attempt.admissionKind === "terminalReconciliation" ? <p className="notice">This resolver records an original result and grants no business callback entry.</p> : null}
        <TechnicalDetails fields={[{ label: "Attempt ID", value: attempt.attemptId }, { label: "Registration ID", value: attempt.registrationId },
          { label: "Reported instance ID", value: attempt.reportedInstanceId }, { label: "Effective policy", value: attempt.effectivePolicy },
          { label: "Acquisition ID", value: attempt.acquisitionId }, { label: "Accepted report sequence", value: attempt.sequence }]} />
        {attempt.summaryJson === undefined ? null : <details><summary>Recorded result summary</summary><pre className="configuration-json-readonly">{attempt.summaryJson}</pre></details>}
      </details>)}
      {value.items.length === 0 ? <Empty title="No attempt details on this page">The logical run remains a single run regardless of how many attempts are retained.</Empty> : null}
      <Pager pages={pages} nextCursor={value.nextCursor} busy={read.busy} label="Attempt page" />
    </>}
  </section>;
}

function EventDetails({ applicationId, target, openRun }: { readonly applicationId: string; readonly target: EventSelection; readonly openRun: (id: string) => void }) {
  const [revision, refresh] = useState(0);
  const base = `/api/portal/applications/${applicationId}/scheduler/events/${target.triggerApplicationId}/${target.triggerId}/${target.eventId}`;
  const read = usePortalRead<SchedulerEvent>(base, revision), value = ready(read);
  const pages = usePages(JSON.stringify([applicationId, target, "event-runs"]), undefined);
  const runs = usePortalRead<Page<SchedulerRun>>(queryUrl(`${base}/runs`, { cursor: pages.cursor }), revision), related = ready(runs);
  return <section aria-label="Source event"><button type="button" disabled={read.busy || runs.busy} onClick={() => refresh(number => number + 1)}>Refresh event</button>
    <ReadNotice state={read} />{value === undefined ? null : <><Facts><Fact label="Occurred"><Timestamp value={value.occurredAtUtc} /></Fact>
      <Fact label="Received"><Timestamp value={value.receivedAtUtc} /></Fact><Fact label="Scheduled"><Timestamp value={value.scheduledAtUtc} /></Fact>
      <Fact label="Payload access">{historyLabel(value.payloadAccess)}</Fact><Fact label="Event contract">{value.contract.name} · v{value.contract.version}</Fact></Facts>
      <ActorFacts title="Event producer" value={value.producer} />
      <TechnicalDetails fields={[{ label: "Source application ID", value: value.applicationId }, { label: "Trigger ID", value: value.triggerId },
        { label: "Event ID", value: value.eventId }, { label: "Correlation ID", value: value.correlationId }, { label: "Causation ID", value: value.causationId }]} />
      {value.payloadJson === undefined ? null : <details><summary>Captured event payload</summary><pre className="configuration-json-readonly">{value.payloadJson}</pre></details>}
      {value.sourceSettings === undefined ? null : <CapturedValues title="Captured source configuration" value={value.sourceSettings} />}
    </>}
    <h3>Related runs in this application</h3><ReadNotice state={runs} restart={() => pages.reset()} />{related === undefined ? null : <>
      <RunTable runs={related.items} disabled={runs.busy || runs.stale === true} openRun={openRun} />
      <Pager pages={pages} nextCursor={related.nextCursor} busy={runs.busy} label="Event run page" /></>}
  </section>;
}

export function SchedulerEventDetails({ applicationId, triggerApplicationId, triggerId, eventId }: { readonly applicationId: string } & EventSelection) {
  const { snapshot } = useProtectedPortal();
  return snapshot.blocked ? <p className="notice">Refresh this protected view to continue.</p>
    : <EventScope key={JSON.stringify([snapshot.epoch, applicationId, triggerApplicationId, triggerId, eventId])} applicationId={applicationId}
      target={{ triggerApplicationId, triggerId, eventId }} />;
}
function EventScope({ applicationId, target }: { readonly applicationId: string; readonly target: EventSelection }) {
  const [selection, select] = useState<Selection>();
  const heading = useRef<HTMLHeadingElement>(null);
  return <section className="card"><h2 ref={heading} tabIndex={-1}>Source event details</h2><EventDetails applicationId={applicationId} target={target} openRun={runId => select({ kind: "run", runId })} />
    <HistoryPanel applicationId={applicationId} selected={selection} select={select} origin={null} fallback={heading.current} changed={() => {}} /></section>;
}
function BuildFacts({ value }: { readonly value: WorkerBuildReference }) {
  return <><Facts><Fact label="Reported application version">{value.applicationVersion}</Fact></Facts><TechnicalDetails fields={[
    { label: "Reported immutable build ID", value: value.buildId }, { label: "Reported handler ID", value: value.handlerId }, { label: "Reported source revision", value: value.sourceRevision }]} /></>;
}
function ExecutorFacts({ value }: { readonly value: SchedulerExecutionIdentity }) {
  return <><Facts><Fact label="Executor application">{value.application}</Fact><Fact label="Executor environment">{value.environment}</Fact>
    <Fact label="Execution profile">{value.profileId}</Fact></Facts><TechnicalDetails fields={[{ label: "Native issuer", value: value.issuer },
    { label: "Native subject", value: value.subject }, { label: "Captured workload binding", value: value.bindingId }]} /></>;
}
function ActorFacts({ title, value }: { readonly title: string; readonly value: SchedulerActor | undefined }) {
  return <section><h4>{title}</h4>{value === undefined ? <p>Not reported</p> : <><Facts><Fact label="Actor kind">{value.kind}</Fact>
    <Fact label="Display name">{value.displayName}</Fact><Fact label="Application">{value.application}</Fact><Fact label="Environment">{value.environment}</Fact></Facts>
    <TechnicalDetails fields={[{ label: `${title} issuer`, value: value.issuer }, { label: `${title} subject`, value: value.subject }]} /></>}</section>;
}
function CapturedValues({ title, value }: { readonly title: string; readonly value: SchedulerCapturedSettings }) {
  return <section><h4>{title}</h4><Facts><Fact label="Configuration">{value.selection.configurationId}</Fact><Fact label="Captured schema">{value.selection.schemaVersion}</Fact>
    <Fact label="Captured assignment generation">{value.selection.assignmentGeneration}</Fact></Facts>
    <TechnicalDetails fields={[{ label: "Configuration application ID", value: value.selection.applicationId }, { label: "Release ID", value: value.selection.releaseId }, { label: "Content SHA-256", value: value.sha256 }]} />
    <details><summary>{title} values</summary><pre className="configuration-json-readonly">{value.payloadJson}</pre></details></section>;
}
