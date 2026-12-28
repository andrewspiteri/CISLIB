"use client";

import { useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import type { PortalFeatureContract, PortalFeatureDefinition, PortalFeatureKey, PortalFeatureParticipation, PortalPage } from "../portal-model.ts";
import { featureKey, featureQuery, participationLabel } from "../portal-catalog.ts";
import { Badge, Empty, Fact, Facts, Pager, Panel, ReadNotice, TechnicalDetails, Timestamp, queryUrl, ready,
  reportedLabel, usePages, usePortalRead } from "./shared";

/** The approved feature card and existing right panel, backed only by the exact trusted catalog. */
export function TrustedCapabilityGroup({ applicationId, applicationLabel, kind, title, revision, fallbackAvailable = false, children }: {
  readonly applicationId: string; readonly kind: string; readonly title: string; readonly revision: number;
  readonly applicationLabel: string;
  readonly fallbackAvailable?: boolean; readonly children?: ReactNode;
}) {
  const [selected, select] = useState<PortalFeatureDefinition>();
  const origin = useRef<HTMLElement | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const pages = usePages(JSON.stringify([applicationId, "trusted-capabilities", kind]), undefined);
  const base = `/api/portal/applications/${applicationId}`;
  const read = usePortalRead<PortalPage<PortalFeatureDefinition>>(queryUrl(`${base}/capability-definitions`, { kind, cursor: pages.cursor }), revision);
  const value = ready(read);
  useEffect(() => { select(undefined); }, [applicationId, kind, revision, pages.cursor]);
  const status = read.busy ? "Checking" : read.stale ? "Earlier observation" : value !== undefined ? "Trusted catalog"
    : fallbackAvailable ? "Available" : "Unavailable";
  return <section className="card feature-group" aria-label={title}>
    <div className="feature-heading"><h3 ref={heading} tabIndex={-1}>{title}</h3><Badge tone={value !== undefined && !read.stale ? "good" : "warning"}>{status}</Badge></div>
    <ReadNotice state={read} restart={() => { select(undefined); pages.reset(); }} />
    {value === undefined ? null : <>
      <div className="table-frame"><table><thead><tr><th>Name</th><th>Definition version</th><th>Support</th></tr></thead><tbody>
        {value.items.map(item => <tr key={featureKey(item.key)}><td><button className="item-link" disabled={read.busy || read.stale}
          onClick={event => { origin.current = event.currentTarget; select(item); }}>{reportedLabel(item.displayName, "Registered feature")}</button>
          {item.description === undefined ? null : <span className="row-description">{item.description}</span>}</td>
          <td>{item.key.definitionVersion}</td><td>{item.supported ? "Known declaration" : "Unsupported declaration"}</td></tr>)}
      </tbody></table>{value.items.length === 0 ? <Empty title="No trusted definitions on this page">Reported inventory does not create a registered definition.</Empty> : null}</div>
      <Pager pages={pages} nextCursor={value.nextCursor} busy={read.busy} changed={() => select(undefined)} label="Trusted definition page" />
    </>}
    {children}
    <Panel open={selected !== undefined} close={() => select(undefined)} title={selected === undefined ? "Feature details" : reportedLabel(selected.displayName, "Registered feature")}
      eyebrow="Trusted feature definition" subtitle={applicationLabel} origin={origin.current} fallback={heading.current}>
      {selected === undefined ? null : <TrustedFeatureDetails key={featureKey(selected.key)} applicationId={applicationId} target={selected.key} revision={revision} />}
    </Panel>
  </section>;
}

function TrustedFeatureDetails({ applicationId, target, revision }: {
  readonly applicationId: string; readonly target: PortalFeatureKey; readonly revision: number;
}) {
  const base = `/api/portal/applications/${applicationId}`;
  const definition = usePortalRead<PortalFeatureDefinition>(queryUrl(`${base}/capability-definition`, featureQuery(target)), revision);
  const value = ready(definition);
  const pages = usePages(JSON.stringify([applicationId, "feature-participation", featureKey(target)]), undefined);
  const participation = usePortalRead<PortalPage<PortalFeatureParticipation>>(value === undefined ? null : queryUrl(`${base}/capability-participation`, {
    kind: target.kind, executionScope: target.executionScope, definitionId: target.definitionId,
    definitionVersion: target.definitionVersion, cursor: pages.cursor
  }), revision);
  const observations = ready(participation);
  return <><ReadNotice state={definition} />{value === undefined ? null : <>
    {!value.supported ? <p className="notice">This definition contains unsupported metadata. No configuration or execution action is enabled.</p> : null}
    <Facts><Fact label="Name">{value.displayName}</Fact><Fact label="Description" wide>{value.description}</Fact>
      <Fact label="Definition version">{value.key.definitionVersion}</Fact>
      <Fact label="Declared operations" wide>{value.supportedOperations.join(", ")}</Fact>
      <Fact label="Configuration">{value.configuration === undefined ? "No configuration contract declared"
        : `${value.configuration.configurationId} · schema ${value.configuration.schemaVersion}`}</Fact>
      {value.configuration === undefined ? null : <Fact label="Configuration shape">{value.configuration.shapeKind} · {value.configuration.memberCount} members</Fact>}
      <Fact label="Input contract">{contract(value.inputContract)}</Fact><Fact label="Event contract">{contract(value.eventContract)}</Fact>
      <Fact label="Result summary contract">{contract(value.resultSummaryContract)}</Fact>
      <Fact label="Execution contract">{contract(value.executionSupport?.currentContract)}</Fact>
      <Fact label="Supported starts" wide>{value.executionSupport?.supportedStarts.map(contract).join(", ")}</Fact>
      <Fact label="Supported recovery" wide>{value.executionSupport === undefined ? undefined
        : value.executionSupport.supportedRecoveries.length === 0 ? "None declared" : value.executionSupport.supportedRecoveries.map(contract).join(", ")}</Fact>
      <Fact label="Original result contract">{contract(value.executionSupport?.originalResultContract)}</Fact>
      <Fact label="Checkpoint contract">{contract(value.executionSupport?.checkpointContract)}</Fact>
    </Facts>
    <TechnicalDetails fields={[{ label: "Owner application", value: value.key.ownerApplication }, { label: "Kind", value: value.key.kind },
      { label: "Execution scope", value: value.key.executionScope }, { label: "Definition ID", value: value.key.definitionId },
      { label: "Definition version", value: value.key.definitionVersion }, { label: "Category ID", value: value.categoryId },
      { label: "Operation alias", value: value.executionSupport?.operationName }]} />
    <p className="notice">These are trusted description facts. Declared operations and reported availability grant no permission or callback authority.
      Task editing and run history use their separate delivered flows.</p>
    <section aria-label="Versioned participation"><h3>Versioned participation</h3><p>Exact-version reports are independent of the definition page. An empty page does not mean that no instances exist.</p>
      <ReadNotice state={participation} restart={() => pages.reset()} />
      {observations === undefined ? null : <><div className="table-frame"><table><thead><tr><th>Reported availability</th><th>Definition / registration / inventory</th><th>Observed / received</th></tr></thead><tbody>
        {observations.items.map(item => <tr key={JSON.stringify([featureKey(item.key), item.registrationId, item.inventorySequence])}>
          <td>{participationLabel(item.availability)}{item.draining === undefined ? null : <span className="row-subtitle">{item.draining ? "Reported draining" : "Not reported draining"}</span>}</td>
          <td>{participationLabel(item.definitionState)}<span className="row-subtitle">Registration: {participationLabel(item.presence)}</span>
            <span className="row-subtitle">Inventory: {participationLabel(item.observationState)}</span>
            {item.build === undefined ? null : <span className="row-description">Reported app version {item.build.applicationVersion}</span>}
            <TechnicalDetails fields={[{ label: "Registration ID", value: item.registrationId }, { label: "Inventory sequence", value: item.inventorySequence },
              { label: "Reported definition digest", value: item.reportedDefinitionDigest }, { label: "Reported build ID", value: item.build?.buildId },
              { label: "Reported handler ID", value: item.build?.handlerId }, { label: "Reported source revision", value: item.build?.sourceRevision }]} /></td>
          <td><Timestamp value={item.observedAtUtc} /><span className="row-subtitle"><Timestamp value={item.receivedAtUtc} /></span></td>
        </tr>)}
      </tbody></table>{observations.items.length === 0 ? <Empty title="No exact-version participation reports">No matching reports are present on this page. Legacy job inventory supplies no inferred version or compatibility.</Empty> : null}</div>
        <Pager pages={pages} nextCursor={observations.nextCursor} busy={participation.busy} changed={() => {}} label="Participation page" />
      </>}
    </section>
  </>}</>;
}

function contract(value: PortalFeatureContract | undefined): string | undefined {
  return value === undefined ? undefined : `${value.name} · v${value.version}`;
}
