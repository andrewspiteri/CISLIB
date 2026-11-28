"use client";

import Link from "next/link";
import { useRef, useState } from "react";
import type { PortalApplication, PortalInventory } from "../portal-model.ts";
import { applicationRoute, instanceInventoryRoute } from "../portal-routes.ts";
import type { ListContext } from "./application-detail";
import { JobFacts, ReportFacts, categoryName, jobKey, jobLink, jobRows } from "./application-detail";
import { Badge, Empty, Panel, ReadNotice, Shell, TechnicalDetails, isUnauthenticated, ready, reportedLabel, usePortalRead } from "./shared";

export function InstanceInventory({ applicationId, registrationId, reportSequence, cursor, context }: {
  readonly applicationId: string; readonly registrationId: string; readonly reportSequence?: string | undefined;
  readonly cursor?: string | undefined; readonly context: ListContext;
}) {
  const [revision, refresh] = useState(0), [selectedKey, select] = useState<string>();
  const origin = useRef<HTMLElement | null>(null), heading = useRef<HTMLHeadingElement>(null);
  const base = `/api/portal/applications/${applicationId}`;
  const applicationState = usePortalRead<PortalApplication>(base, revision);
  const inventoryState = usePortalRead<PortalInventory>(ready(applicationState) === undefined ? null
    : `${base}/instances/${registrationId}/inventory`, revision);
  const blocked = isUnauthenticated(applicationState, inventoryState);
  const application = blocked ? undefined : ready(applicationState), current = blocked ? undefined : ready(inventoryState);
  const replaced = current !== undefined && reportSequence !== undefined && current.inventory.sequence !== reportSequence;
  const report = application === undefined || replaced || current?.registrationId !== registrationId ? undefined : current;
  const rows = report === undefined ? [] : jobRows(report), selected = rows.find(item => jobKey(item) === selectedKey);
  const applicationName = application?.metadata.displayName || application?.application;
  return <Shell signedIn={!blocked}>
    <Link className="back-link" href={applicationRoute({ applicationId, applicationName, tab: "instances", cursor, context })}>← Back to Instances</Link>
    <div className="page-heading"><div><div className="eyebrow">{applicationName ?? "Application"} · Instance diagnostics</div>
      <h1 ref={heading} tabIndex={-1}>Instance-reported job inventory</h1>
      <p>This is one instance's retained report. Reported modes and observations do not configure Scheduled Tasks.</p></div>
      <button disabled={applicationState.busy || inventoryState.busy} onClick={() => { select(undefined); refresh(value => value + 1); }}>Refresh</button></div>
    <ReadNotice state={blocked && inventoryState.reply?.state === "unauthenticated" ? inventoryState : applicationState} />
    {application === undefined ? null : <ReadNotice state={inventoryState} />}
    <TechnicalDetails fields={[{ label: "Registration ID", value: registrationId }, { label: "Selected report sequence", value: reportSequence }]} />
    {!replaced ? null : <Empty title="Selected report is no longer current">The instance replaced this report. Its newer observations do not replace the selected report's provenance.
      <Link href={instanceInventoryRoute({ applicationId, applicationName, registrationId, cursor, context })}>View the current instance report</Link></Empty>}
    {report === undefined ? null : <section aria-label="Instance-reported job inventory">
      <ReportFacts report={report} compact />
      <div className="table-frame"><table><thead><tr><th>Job</th><th>Resource / mode</th><th>Reported state</th><th>Last outcome</th></tr></thead>
        <tbody>{rows.map(item => <tr key={jobKey(item)}><td><button className="item-link" disabled={inventoryState.busy || inventoryState.stale}
          onClick={event => { origin.current = event.currentTarget; select(jobKey(item)); }}>{reportedLabel(item.job.displayName, "Reported job")}</button>
          <span className="row-description">{categoryName(report, item.job)}</span></td>
          <td>{item.observation === undefined ? "Not reported" : <>{reportedLabel(item.observation.resourceId, "Reported resource")}<span className="row-subtitle">{item.observation.mode}</span></>}</td>
          <td><Badge>{item.observation?.state ?? "Not reported"}</Badge></td><td>{item.observation?.lastOutcome ?? "Not reported"}</td></tr>)}</tbody></table>
        {rows.length !== 0 ? null : <Empty title="No jobs in this report">This instance reported an empty job inventory.</Empty>}</div>
    </section>}
    <Panel open={selected !== undefined} close={() => select(undefined)} title={selected === undefined ? "Reported job" : reportedLabel(selected.job.displayName, "Reported job")}
      eyebrow="Instance-reported job" subtitle={applicationName ?? "Application"} origin={origin.current} fallback={heading.current}
      footer={selected === undefined ? undefined : <Link className="button primary" href={jobLink(applicationId, selected, cursor, context, undefined, applicationName)}>View full details</Link>}>
      {selected === undefined ? null : <><JobFacts {...selected} /><ReportFacts report={selected.report} /></>}
    </Panel>
  </Shell>;
}
