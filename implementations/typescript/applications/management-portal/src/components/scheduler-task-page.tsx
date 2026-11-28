"use client";

import Link from "next/link";
import * as Tabs from "@radix-ui/react-tabs";
import { useRef, useState } from "react";
import type { ReactNode } from "react";
import type { Page, SchedulerTask } from "@cislib/management-client";
import type { PortalApplication } from "../portal-model.ts";
import { schedulerRoute } from "../scheduler-routes.ts";
import { applicationRoute } from "../portal-routes.ts";
import type { ListContext } from "./application-detail";
import { SchedulerTaskEditor } from "./scheduler-task-editor";
import { ApplicationNavigation } from "./application-navigation";
import { useProtectedPortal } from "./protected-context";
import { Badge, Empty, Facts, Fact, Pager, Panel, ReadNotice, Shell, TechnicalDetails, queryUrl, ready, usePages, usePortalRead } from "./shared";

interface ScheduledTasksProps {
  readonly applicationId: string; readonly taskId?: string; readonly create?: boolean; readonly context: ListContext; readonly history?: ReactNode;
}
export function ScheduledTasksPage(props: ScheduledTasksProps) {
  const { snapshot } = useProtectedPortal();
  return snapshot.blocked ? <p className="notice" role="status">Refresh this protected view to continue.</p>
    : <ScheduledTasksScope key={JSON.stringify([snapshot.epoch, props.applicationId, props.taskId, props.create])} {...props} />;
}
function ScheduledTasksScope({ applicationId, taskId, create = false, context, history }: ScheduledTasksProps) {
  const { snapshot: session } = useProtectedPortal();
  const [revision, refresh] = useState(0), [selectedId, choose] = useState<string>();
  const origin = useRef<HTMLElement | null>(null), heading = useRef<HTMLHeadingElement>(null);
  const retainedApplication = useRef<{ epoch: number; value: PortalApplication } | undefined>(undefined);
  const applicationState = usePortalRead<PortalApplication>(`/api/portal/applications/${applicationId}`, revision);
  const receivedApplication = ready(applicationState);
  if (retainedApplication.current !== undefined
    && (retainedApplication.current.epoch !== session.epoch || retainedApplication.current.value.applicationId !== applicationId)) {
    retainedApplication.current = undefined;
  }
  if (receivedApplication !== undefined) {
    retainedApplication.current = receivedApplication.applicationId === applicationId ? { epoch: session.epoch, value: receivedApplication } : undefined;
  } else if (applicationState.reply !== undefined && applicationState.reply.state !== "unavailable") {
    retainedApplication.current = undefined;
  }
  // A same-application refresh must not remove the private Task/Configuration
  // owners. Authority loss clears them; a transient read only blocks new writes.
  const application = retainedApplication.current?.value, pages = usePages(JSON.stringify([applicationId, "scheduled-tasks"]), undefined);
  const applicationReadBlocked = applicationState.busy || applicationState.stale === true
    || receivedApplication?.applicationId !== applicationId || session.blocked || session.verification !== undefined;
  const list = usePortalRead<Page<SchedulerTask>>(taskId !== undefined || application === undefined ? null
    : queryUrl(`/api/portal/applications/${applicationId}/scheduler/tasks`, { cursor: pages.cursor }), revision);
  const capabilities = usePortalRead<readonly { operationId: string; allowed: boolean }[]>(taskId !== undefined || application === undefined ? null
    : `/api/portal/applications/${applicationId}/scheduler/capabilities`, revision);
  const value = ready(list);
  const selected = value?.items.find(task => task.taskId === selectedId);
  const allowedCreate = ready(capabilities)?.some(item => item.operationId === "createSchedulerTask" && item.allowed) === true
    && !capabilities.busy && !capabilities.stale && !applicationReadBlocked;
  return <Shell wide signedIn={applicationState.reply?.state !== "unauthenticated"}>
    <Link className="back-link" href={taskId === undefined ? applicationRoute({ applicationId, applicationName: application?.application, tab: "instances", context })
      : schedulerRoute({ applicationId, applicationName: application?.application, context })}>{taskId === undefined ? "← Application Instances" : "← Scheduled Tasks"}</Link>
    <div className="page-heading"><div><div className="eyebrow">{application === undefined ? "Application" : `${application.metadata.displayName || application.application} · ${application.environment}`}</div>
      <h1 ref={heading} tabIndex={-1}>{taskId === undefined ? "Scheduled Tasks" : history === undefined ? "Scheduled Task" : "Task run history"}</h1></div>
      <button onClick={() => { choose(undefined); refresh(value => value + 1); }}>Refresh</button></div>
    <ReadNotice state={applicationState} />
    {application === undefined ? null : <Tabs.Root value="scheduled-tasks" activationMode="manual"><ApplicationNavigation applicationId={applicationId}
      applicationName={application.metadata.displayName || application.application} context={context} /></Tabs.Root>}
    {application === undefined ? null : taskId !== undefined ? history ?? <SchedulerTaskEditor key={JSON.stringify([applicationId, taskId, create])}
      application={application} taskId={taskId} create={create} context={context} externalRevision={revision} applicationReadBlocked={applicationReadBlocked} /> : <>
      <p>Actual configured Tasks are independent of reported Job inventory. Desired and active revisions remain separate.</p>
      <ReadNotice state={list} restart={pages.reset} /><ReadNotice state={capabilities} />
      <button className="primary" disabled={!allowedCreate} onClick={() => window.location.assign(schedulerRoute({ applicationId,
        applicationName: application.application, taskId: crypto.randomUUID(), create: true, context }))}>New Scheduled Task</button>
      {value === undefined ? null : <><div className="table-frame"><table><thead><tr><th>Scheduled Task</th><th>State</th><th>Desired / active revision</th></tr></thead><tbody>
        {value.items.map(task => <tr key={task.taskId}><td><button className="item-link" disabled={list.busy || list.stale} onClick={event => {
          origin.current = event.currentTarget; choose(task.taskId);
        }}>{task.definition.name}</button></td><td><Badge>{task.state}</Badge></td><td>{task.desiredRevision} / {task.activeRevision ?? "No active revision"}</td></tr>)}
      </tbody></table>{value.items.length !== 0 ? null : <Empty title="No Scheduled Tasks on this page">No authorized configured Tasks were returned. Reported Jobs do not create Tasks.</Empty>}</div>
        <Pager pages={pages} nextCursor={value.nextCursor} busy={list.busy} changed={() => choose(undefined)} label="Scheduled Task page" /></>}
      <Panel open={selected !== undefined} close={() => choose(undefined)} title={selected?.definition.name ?? "Scheduled Task"} eyebrow="Configured Task"
        subtitle={`${application.metadata.displayName || application.application} · ${application.environment}`} origin={origin.current} fallback={heading.current}
        footer={selected === undefined ? undefined : <Link className="button primary" href={schedulerRoute({ applicationId, applicationName: application.application, taskId: selected.taskId, context })}>View full details</Link>}>
        {selected === undefined ? null : <><Facts><Fact label="State">{selected.state}</Fact><Fact label="Desired revision">{selected.desiredRevision}</Fact>
          <Fact label="Active revision">{selected.activeRevision ?? "No active revision"}</Fact><Fact label="Waiting reason">{selected.waitingReason}</Fact></Facts>
          <TechnicalDetails fields={[{ label: "Task ID", value: selected.taskId }, { label: "Job definition ID", value: selected.definition.job.definitionId },
            { label: "Job definition version", value: selected.definition.job.definitionVersion }, { label: "Configured trigger ID", value: selected.definition.trigger.triggerId }]} />
          <Link href={schedulerRoute({ applicationId, applicationName: application.application, taskId: selected.taskId, view: "history", context })}>View run history</Link></>}
      </Panel>
    </>}
  </Shell>;
}
