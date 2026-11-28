"use client";

import Link from "next/link";
import * as Tabs from "@radix-ui/react-tabs";
import { useState } from "react";
import type { PortalApplication, PortalInventory } from "../portal-model";
import { instanceInventoryRoute } from "../portal-routes.ts";
import { JobDefinitionFacts, JobObservationFacts, ReportFacts, categoryName, jobRows } from "./application-detail";
import type { ListContext } from "./application-detail";
import { Badge, Empty, Fact, Facts, ReadNotice, Shell, TechnicalDetails, isUnauthenticated, ready, reportedLabel, usePortalRead } from "./shared";
import { SchedulerRunHistory } from "./scheduler-history";
import { schedulerRoute } from "../scheduler-routes.ts";
import type { ReportedJobSelection } from "../page-input.ts";

export type JobTarget = ReportedJobSelection;
export function JobDetail({ applicationId, target, context }: { applicationId: string; target: JobTarget; context: ListContext }) {
  const [revision, refresh] = useState(0);
  const [tab, setTab] = useState("overview");
  const directHistory = target.view === "history" && target.registration === undefined && target.report === undefined
    && target.scope !== undefined && target.job !== undefined;
  const base = `/api/portal/applications/${applicationId}`;
  const applicationState = usePortalRead<PortalApplication>(base, revision);
  const reportState = usePortalRead<PortalInventory>(ready(applicationState) === undefined || directHistory || target.registration === undefined ? null
    : `${base}/instances/${target.registration}/inventory`, revision);
  const blocked = isUnauthenticated(applicationState, reportState);
  const application = blocked ? undefined : ready(applicationState);
  const current = ready(reportState);
  const report = application === undefined || current?.registrationId !== target.registration || current?.inventory.sequence !== target.report ? undefined : current;
  const selected = report === undefined ? undefined : jobRows(report).find(item => item.job.executionScope === target.scope && item.job.jobId === target.job
    && item.observation?.resourceId === target.resource && item.observation?.mode === target.mode);
  const back = target.registration === undefined ? schedulerRoute({ applicationId, context }) : instanceInventoryRoute({ applicationId,
    registrationId: target.registration, report: target.report, cursor: target.instanceCursor, context });
  if (directHistory) {
    return <Shell signedIn={!blocked}><Link className="back-link" href={back}>← Back to Scheduled Tasks</Link>
      <div className="page-heading"><div><div className="eyebrow">{application === undefined ? "Application" : `${application.metadata.displayName || application.application} / ${application.environment}`}</div>
        <h1>Job run history</h1></div></div><ReadNotice state={applicationState} />
      {application === undefined ? null : <><TechnicalDetails fields={[{ label: "Application ID", value: applicationId },
        { label: "Execution scope", value: target.scope }, { label: "Job ID", value: target.job }]} />
        <SchedulerRunHistory applicationId={applicationId} job={{ executionScope: target.scope!, jobId: target.job! }}
          {...(target.resource === undefined ? {} : { resourceId: target.resource })} /></>}
    </Shell>;
  }
  return <Shell signedIn={!blocked}><Link className="back-link job-back-link" href={back}>← Back to instance inventory</Link>
    <div className="page-heading job-heading"><div><div className="eyebrow">{application !== undefined ? `${application.metadata.displayName || application.application} / ${application.environment}` : "Application details"}</div>
      <h1>{selected === undefined ? "Instance-reported job" : reportedLabel(selected.job.displayName, "Reported job")}</h1>
      {selected !== undefined ? <p>{categoryName(selected.report, selected.job)} <Badge>Instance-reported job</Badge></p> : null}
      {application === undefined ? null : <TechnicalDetails fields={[{ label: "Application ID", value: application.applicationId }, { label: "Application identity", value: application.application }]} />}</div><button onClick={() => refresh(value => value + 1)} disabled={applicationState.busy || reportState.busy}>Refresh</button></div>
    <ReadNotice state={blocked && reportState.reply?.state === "unauthenticated" ? reportState : applicationState} />{application !== undefined ? <ReadNotice state={reportState} /> : null}
    {application !== undefined && ready(reportState) !== undefined && selected === undefined ? <Empty title="Selected report or job unavailable">The exact registration, report, job and resource observation are no longer current. Return to this instance and deliberately select its current report.</Empty> : null}
    {target.view !== "task" && target.view !== "event" ? null : <p className="notice">This retained link identifies an instance-reported job. The report contains no Scheduled Task or source Event association. Use Scheduled Tasks or recorded Job run history for those records.</p>}
    {selected !== undefined ? <Tabs.Root value={tab} onValueChange={setTab}><Tabs.List className="tabs job-tabs" aria-label="Job details"><Tabs.Trigger value="overview">Overview</Tabs.Trigger><Tabs.Trigger value="history">Run history</Tabs.Trigger><Tabs.Trigger value="configuration">Reported configuration</Tabs.Trigger></Tabs.List>
      <Tabs.Content className="tab-content job-overview" value="overview"><div className="detail-grid"><section className="card"><h2>Job definition</h2><JobDefinitionFacts {...selected} /></section><section className="card"><h2>Selected resource observation</h2><JobObservationFacts {...selected} />
        {selected.observation?.observedOwner !== undefined ? <><h3>Observed owner</h3><Facts><Fact label="Application">{reportedLabel(selected.observation.observedOwner.ownerApplication, "Reported owner application")}</Fact><Fact label="Generation">{selected.observation.observedOwner.generation}</Fact></Facts>
          <TechnicalDetails fields={[{ label: "Observed owner instance ID", value: selected.observation.observedOwner.instanceId }]} /><p className="muted">An observed owner is historical report context, not a current lease or permission.</p></> : null}</section></div>
        <section className="card selected-report"><ReportFacts report={selected.report} compact /></section>
        <Related applicationId={applicationId} context={context} /></Tabs.Content>
      <Tabs.Content className="tab-content" value="history"><SchedulerRunHistory applicationId={applicationId}
        job={{ executionScope: selected.job.executionScope, jobId: selected.job.jobId }}
        {...(target.resource === undefined ? {} : { resourceId: target.resource })} />
        <p className="muted">History is read independently across recorded tasks and definition versions for this exact application and job. The selected inventory report supplies no Task or Event association.</p></Tabs.Content>
      <Tabs.Content className="tab-content" value="configuration"><section className="card"><h2>Reported local configuration</h2><Facts><Fact label="Enabled">{selected.job.effectiveConfiguration === undefined ? undefined : selected.job.effectiveConfiguration.enabled ? "Yes" : "No"}</Fact><Fact label="Local revision">{selected.job.effectiveConfiguration?.revision}</Fact></Facts><p className="notice">These are reported local facts. Schedule expressions, configuration bindings and values are not reported by this contract.</p></section></Tabs.Content>
    </Tabs.Root> : null}
  </Shell>;
}
function Related({ applicationId, context }: { applicationId: string; context: ListContext }) {
  return <section className="card related"><h2>Related scheduler views</h2><p>This inventory supplies no Task or Event association. Select an actual Task or follow a recorded run's source event.</p>
    <div className="inline-links"><Link href={schedulerRoute({ applicationId, context })}>Scheduled Tasks →</Link></div></section>;
}
