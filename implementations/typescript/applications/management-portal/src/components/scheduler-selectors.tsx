"use client";

import { useEffect, useId, useRef, useState } from "react";
import type { CapabilityDefinition, CapabilityKey, ConfigurationAssignmentMap, Page, SchedulerCalendar, SchedulerSettingsSelection, SchedulerTrigger } from "@cislib/management-client";
import type { PortalApplication } from "../portal-model.ts";
import { featureQuery } from "../portal-catalog.ts";
import { schedulerKey } from "../scheduler-model.ts";
import { portalContextKey } from "../portal-context.ts";
import { useProtectedPortal } from "./protected-context";
import { ConfigurationVersionPage } from "./configuration-version-page";
import { Facts, Fact, Pager, ReadNotice, TechnicalDetails, queryUrl, ready, usePages, usePortalRead } from "./shared";

export function SchedulerDefinitionPicker({ applicationId, kind, selected, change, revision, disabled = false, pinned: selectedDefinition, suspendReads = false }: {
  readonly applicationId: string; readonly kind: "job" | "triggerProvider"; readonly selected?: CapabilityKey | undefined;
  readonly change: (value: CapabilityDefinition) => void; readonly revision: number; readonly disabled?: boolean;
  readonly pinned?: CapabilityDefinition | undefined;
  readonly suspendReads?: boolean;
}) {
  const selectionId = useId();
  const pages = usePages(JSON.stringify([applicationId, kind, "scheduler-definitions"]), undefined);
  const state = usePortalRead<Page<CapabilityDefinition>>(suspendReads ? null : queryUrl(`/api/portal/applications/${applicationId}/scheduler/definitions`, { kind, cursor: pages.cursor }), revision);
  const exact = usePortalRead<CapabilityDefinition>(suspendReads || selected === undefined || selectedDefinition !== undefined ? null : queryUrl(`/api/portal/applications/${applicationId}/scheduler/definition`, featureQuery(selected)), revision);
  const value = ready(state), pinned = selectedDefinition ?? ready(exact);
  const items = [...(value?.items ?? [])];
  if (pinned !== undefined && selected !== undefined && schedulerKey(pinned.key) === schedulerKey(selected)
    && !items.some(item => schedulerKey(item.key) === schedulerKey(pinned.key))) { items.unshift(pinned); }
  return <section><label htmlFor={selectionId}>{kind === "job" ? "Registered Job" : "Registered trigger provider"}</label><select id={selectionId} disabled={disabled || state.busy || state.stale}
    value={selected === undefined ? "" : schedulerKey(selected)} onChange={event => { const found = items.find(item => schedulerKey(item.key) === event.target.value); if (found !== undefined) { change(found); } }}>
    <option value="">Choose a registered definition</option>{items.map(item => <option key={schedulerKey(item.key)} value={schedulerKey(item.key)}>
      {item.displayName} · {item.key.executionScope} · definition {item.key.definitionVersion}</option>)}</select>
    <ReadNotice state={state} restart={pages.reset} />{value === undefined ? null : <Pager pages={pages} nextCursor={value.nextCursor}
      busy={state.busy || disabled} label="Registered definition page" />}
    {selected === undefined || selectedDefinition !== undefined ? null : <ReadNotice state={exact} />}
  </section>;
}

export function SchedulerSourcePicker({ applicationId, environment, sourceApplicationId, selected, changeOwner, change, revision, disabled, pinned, suspendReads = false }: {
  readonly applicationId: string; readonly environment: string; readonly sourceApplicationId: string; readonly selected?: string | undefined;
  readonly changeOwner: (applicationId: string) => void; readonly change: (trigger: SchedulerTrigger) => void;
  readonly revision: number; readonly disabled: boolean;
  readonly pinned?: SchedulerTrigger | undefined;
  readonly suspendReads?: boolean;
}) {
  const ownerId = useId(), triggerId = useId();
  const [search, setSearch] = useState("");
  const apps = usePages(JSON.stringify([environment, search, "scheduler-source-apps"]), undefined);
  const triggers = usePages(JSON.stringify([sourceApplicationId, "scheduler-configured-triggers"]), undefined);
  const appState = usePortalRead<Page<PortalApplication>>(suspendReads ? null : queryUrl("/api/portal/applications", { environment, query: search, cursor: apps.cursor }), revision);
  const state = usePortalRead<Page<SchedulerTrigger>>(suspendReads ? null : queryUrl(`/api/portal/applications/${sourceApplicationId}/scheduler/triggers`, { cursor: triggers.cursor }), revision);
  const values = [...(ready(state)?.items ?? [])];
  if (pinned !== undefined && !values.some(item => item.triggerId === pinned.triggerId)) { values.unshift(pinned); }
  return <section><label>Find a source application<input value={search} maxLength={128} disabled={disabled} onChange={event => setSearch(event.target.value)} /></label>
    <label htmlFor={ownerId}>Source application</label><select id={ownerId} value={sourceApplicationId} disabled={disabled || appState.busy || appState.stale}
      onChange={event => changeOwner(event.target.value)}>
      {!ready(appState)?.items.some(item => item.applicationId === sourceApplicationId) ? <option value={sourceApplicationId}>{sourceApplicationId === applicationId ? "Task application" : "Selected source application"}</option> : null}
      {ready(appState)?.items.map(app => <option key={app.applicationId} value={app.applicationId}>{app.metadata.displayName || app.application} · {app.environment}</option>)}
    </select><ReadNotice state={appState} restart={apps.reset} />{ready(appState) === undefined ? null : <Pager pages={apps}
      nextCursor={ready(appState)?.nextCursor} busy={disabled || appState.busy} label="Source application page" />}
    <label htmlFor={triggerId}>Configured trigger</label><select id={triggerId} value={selected ?? ""} disabled={disabled || state.busy || state.stale} onChange={event => {
      const found = values.find(item => item.triggerId === event.target.value); if (found !== undefined) { change(found); }
    }}><option value="">Choose a configured trigger</option>{values.map(item => <option key={item.triggerId} value={item.triggerId}>{item.definition.name} · {item.state}</option>)}</select>
    <ReadNotice state={state} restart={triggers.reset} />{ready(state) === undefined ? null : <Pager pages={triggers}
      nextCursor={ready(state)?.nextCursor} busy={disabled || state.busy} label="Configured trigger page" />}
  </section>;
}

/** Reuses actual RM08 Save/Deploy/adoption owners. Selecting a map is not an adoption or activation assertion. */
export function SchedulerConfiguration({ applicationId, definition, selected, change, title, revision, onLocalState, onExpanded, suspended = false,
  active = true, onBusyChanged, onConfigurationChanged, onCandidatePayloadChanged, onCalendarCandidateChanged }: {
  readonly applicationId: string; readonly definition: CapabilityDefinition; readonly selected?: SchedulerSettingsSelection | undefined;
  readonly change: (selection: SchedulerSettingsSelection) => void; readonly title: string; readonly revision: number;
  readonly onLocalState?: ((dirtyOrBusy: boolean) => void) | undefined;
  readonly onExpanded?: ((expanded: boolean) => void) | undefined;
  readonly suspended?: boolean;
  readonly active?: boolean;
  readonly onBusyChanged?: ((busy: boolean) => void) | undefined;
  readonly onConfigurationChanged?: (() => void) | undefined;
  readonly onCandidatePayloadChanged?: ((payloadJson: string | undefined) => void) | undefined;
  readonly onCalendarCandidateChanged?: ((calendar: SchedulerCalendar | undefined) => void) | undefined;
}) {
  const releaseId = useId();
  const { snapshot: session } = useProtectedPortal();
  const [open, setOpen] = useState(false), [localRevision, refresh] = useState(0), [release, choose] = useState("");
  const [admittedScope, admitScope] = useState<string>();
  const [localBlocked, setLocalBlocked] = useState(false);
  useEffect(() => { onLocalState?.(localBlocked); }, [onLocalState, localBlocked]);
  useEffect(() => () => onLocalState?.(false), [onLocalState]);
  useEffect(() => { onExpanded?.(open); }, [onExpanded, open]);
  useEffect(() => () => onExpanded?.(false), [onExpanded]);
  const contract = definition.configurationContract;
  const callbacks = useRef({ onConfigurationChanged, onCandidatePayloadChanged, onCalendarCandidateChanged });
  callbacks.current = { onConfigurationChanged, onCandidatePayloadChanged, onCalendarCandidateChanged };
  const definitionScope = JSON.stringify([applicationId, definition.key, contract?.configurationId, contract?.schemaVersion,
    session.context === undefined ? null : portalContextKey(session.context)]);
  useEffect(() => () => { callbacks.current.onCandidatePayloadChanged?.(undefined); callbacks.current.onCalendarCandidateChanged?.(undefined); }, [definitionScope]);
  const mapState = usePortalRead<ConfigurationAssignmentMap>(!active || open || suspended || contract === undefined ? null : queryUrl(`/api/portal/applications/${applicationId}/configurations/${encodeURIComponent(contract.configurationId)}/assignments`,
    { schemaVersion: contract.schemaVersion }), revision + localRevision);
  const incoming = ready(mapState), map = incoming !== undefined && incoming.applicationId === applicationId
    && incoming.configurationId === contract?.configurationId && incoming.schemaVersion === contract.schemaVersion ? incoming : undefined;
  const initialReleaseId = selected?.releaseId ?? (!mapState.busy && !mapState.stale ? map?.defaultReleaseId : undefined);
  const currentMap = !mapState.busy && !mapState.stale ? map : undefined;
  useEffect(() => {
    if (active && !session.blocked && session.context !== undefined && (initialReleaseId !== undefined || currentMap !== undefined)) { admitScope(definitionScope); }
  }, [active, session.blocked, session.context, initialReleaseId, currentMap, definitionScope]);
  const releases = [...new Set([...(map?.defaultReleaseId === undefined ? [] : [map.defaultReleaseId]), ...(map?.overrides.map(item => item.releaseId) ?? [])])];
  return <section className="card"><h3>{title}</h3><p>Persistent settings use the existing Configuration Save and Deploy flow. Invocation mappings are separate.</p>
    {contract === undefined ? <p className="notice">This definition supplies no editable Configuration contract.</p> : <>
      <Facts><Fact label="Configuration">{contract.configurationId}</Fact><Fact label="Schema">{contract.schemaVersion}</Fact>
        <Fact label="Task selection">{selected === undefined ? "Not selected" : "An exact deployed release and generation are retained"}</Fact></Facts>
      <ReadNotice state={mapState} />
      <label htmlFor={releaseId}>Deployed settings</label><select id={releaseId} value={releases.includes(release) ? release : ""} disabled={mapState.busy || mapState.stale || map === undefined}
        onChange={event => choose(event.target.value)}><option value="">Choose an actual deployed selection</option>{releases.map((id, index) => <option key={id} value={id}>
          {map?.defaultReleaseId === id ? "Default deployment" : `Targeted deployment ${index + 1}`}</option>)}</select>
      <button type="button" disabled={map === undefined || map.generation === undefined || !releases.includes(release) || mapState.busy || mapState.stale}
        onClick={() => { if (map?.generation !== undefined && releases.includes(release)) { change({ applicationId, configurationId: contract.configurationId,
          schemaVersion: contract.schemaVersion, releaseId: release, assignmentGeneration: map.generation }); } }}>Use selected deployed settings</button>
      <button type="button" onClick={() => refresh(value => value + 1)}>Refresh Configuration status</button>
      <button type="button" disabled={localBlocked || suspended && !open} aria-expanded={open} onClick={() => { onExpanded?.(!open); setOpen(value => !value); }}>{open ? "Close Configuration versions" : "Save / Deploy Configuration"}</button>
      <p className="muted">A selected deployment still requires the actual owner’s adoption. Whole-task preview checks the inherited workload and exact settings; it can refuse a different targeted release.</p>
      <TechnicalDetails fields={[{ label: "Selected release", value: selected?.releaseId }, { label: "Selected assignment generation", value: selected?.assignmentGeneration },
        { label: "Current assignment generation", value: map?.generation }]} />
      {!open && admittedScope !== definitionScope || session.blocked ? null : <ConfigurationVersionPage key={definitionScope}
        applicationId={applicationId} configurationId={contract.configurationId} schemaVersion={contract.schemaVersion} context={{}}
        {...(initialReleaseId === undefined ? {} : { initialReleaseId })}
        embedded ownerForm={!open} active={active} fields={contract.shape} form={definition.form} onLocalState={setLocalBlocked} onBusyChanged={onBusyChanged}
        onConfigurationChanged={onConfigurationChanged} onCandidatePayloadChanged={onCandidatePayloadChanged} onCalendarCandidateChanged={onCalendarCandidateChanged} />}
    </>}
  </section>;
}
