"use client";

import { useEffect, useId, useMemo, useRef, useState } from "react";
import type { CapabilityDefinition, CapabilityKey, ConfigurationAssignmentMap, Page, SchedulerCalendar, SchedulerSettingsSelection, SchedulerTrigger, SchedulerTriggerProviderChoice } from "@cislib/management-client";
import { featureQuery } from "../portal-catalog.ts";
import { schedulerKey, schedulerProviderChoiceKey, schedulerTriggerChoiceSupported, schedulerTriggerKey } from "../scheduler-model.ts";
import { portalContextKey } from "../portal-context.ts";
import { useProtectedPortal } from "./protected-context";
import { ConfigurationVersionPage } from "./configuration-version-page";
import { SearchableCombobox } from "./searchable-combobox";
import { Facts, Fact, ReadNotice, TechnicalDetails, queryUrl, ready, usePortalRead } from "./shared";

export interface SchedulerTriggerTypeReference { readonly applicationId: string; readonly provider: CapabilityKey; }

/** One current protected read owner accumulates at most 500 authorized public choice records. */
function useSchedulerChoices<T>(url: string, filters: Record<string, string>, identity: string, revision: number,
  suspended: boolean, key: (item: T) => string) {
  const { snapshot: session } = useProtectedPortal();
  const [position, move] = useState<{ scope: string; cursor?: string }>({ scope: "" });
  const [retry, retryRead] = useState(0);
  const sessionKey = session.context === undefined ? undefined : portalContextKey(session.context);
  const scope = JSON.stringify([identity, revision, retry, session.epoch, sessionKey]);
  const cursor = position.scope === scope ? position.cursor : undefined;
  const state = usePortalRead<Page<T>>(suspended ? null : queryUrl(url, { ...filters, cursor }), revision + retry);
  const cache = useRef<{ scope: string; items: readonly T[]; page: Page<T>; limited: boolean; nextCursor?: string } | undefined>(undefined);
  const refused = session.blocked || state.reply !== undefined && ["unauthenticated", "denied", "not-found", "invalid"].includes(state.reply.state);
  if (cache.current?.scope !== scope || refused || sessionKey === undefined) { cache.current = undefined; }
  const page = ready(state);
  if (!suspended && !refused && sessionKey !== undefined && !state.busy && !state.stale && page !== undefined && cache.current?.page !== page) {
    const items = cursor === undefined ? [] : [...(cache.current?.items ?? [])];
    const positions = new Map<string, number>(items.map((item, index) => [key(item), index] as const));
    let limited = false;
    for (const item of page.items) {
      const previous = positions.get(key(item));
      if (previous !== undefined) { items[previous] = item; }
      else if (items.length < 500) { positions.set(key(item), items.length); items.push(item); }
      else { limited = true; }
    }
    cache.current = { scope, items, page, limited, ...(page.nextCursor === undefined ? {} : { nextCursor: page.nextCursor }) };
  }
  const current = cache.current?.scope === scope ? cache.current : undefined;
  return { state, scope, items: current?.items ?? [], nextCursor: current?.nextCursor,
    atLimit: (current?.items.length ?? 0) >= 500, limited: current?.limited === true, denied: refused,
    stale: state.stale === true || state.reply?.state === "unavailable",
    restart: () => { cache.current = undefined; move({ scope }); retryRead(value => value + 1); },
    loadMore: () => {
      if (!suspended && !refused && !state.busy && !state.stale && current?.nextCursor !== undefined && current.items.length < 500) {
        move({ scope, cursor: current.nextCursor });
      }
    } };
}

function ChoiceLimit({ reached, more }: { readonly reached: boolean; readonly more: boolean }) {
  return reached && more ? <p className="muted" role="status">The 500 loaded-choice limit is reached. Additional choices are not included in this search.</p> : null;
}

export function SchedulerDefinitionPicker({ applicationId, kind, selected, change, revision, disabled = false, pinned: selectedDefinition, suspendReads = false, onClear }: {
  readonly applicationId: string; readonly kind: "job" | "triggerProvider"; readonly selected?: CapabilityKey | undefined;
  readonly change: (value: CapabilityDefinition) => void; readonly revision: number; readonly disabled?: boolean;
  readonly pinned?: CapabilityDefinition | undefined;
  readonly suspendReads?: boolean;
  readonly onClear?: (() => void) | undefined;
}) {
  const pages = useSchedulerChoices<CapabilityDefinition>(`/api/portal/applications/${applicationId}/scheduler/definitions`, { kind },
    JSON.stringify([applicationId, kind, "scheduler-definitions"]), revision, suspendReads, item => schedulerKey(item.key));
  const exact = usePortalRead<CapabilityDefinition>(suspendReads || selected === undefined || selectedDefinition !== undefined ? null : queryUrl(`/api/portal/applications/${applicationId}/scheduler/definition`, featureQuery(selected)), revision);
  const incoming = selectedDefinition ?? ready(exact);
  const pinned = incoming !== undefined && selected !== undefined && schedulerKey(incoming.key) === schedulerKey(selected) ? incoming : undefined;
  const items = [...pages.items];
  if (pinned !== undefined && !items.some(item => schedulerKey(item.key) === schedulerKey(pinned.key))) { items.unshift(pinned); }
  const option = (item: CapabilityDefinition) => ({ key: schedulerKey(item.key), label: item.displayName,
    description: `${item.key.ownerApplication} · ${item.key.executionScope} · definition ${item.key.definitionVersion}`, disabled: item.key.kind !== kind });
  return <section><SearchableCombobox label={kind === "job" ? "Job" : "Trigger type"} scopeKey={pages.scope}
    options={pages.items.map(option)} selectedKey={selected === undefined ? undefined : schedulerKey(selected)}
    pinnedOption={pinned === undefined ? undefined : option(pinned)} disabled={disabled || suspendReads} loading={pages.state.busy}
    stale={pages.stale} denied={pages.denied} hasMore={pages.nextCursor !== undefined} onLoadMore={pages.loadMore} clearable={onClear !== undefined}
    onSelectionChange={key => { if (key === undefined) { onClear?.(); return; } const found = items.find(item => schedulerKey(item.key) === key); if (found !== undefined && found.key.kind === kind) { change(found); } }} />
    <ReadNotice state={pages.state} restart={pages.restart} /><ChoiceLimit reached={pages.atLimit} more={pages.nextCursor !== undefined || pages.limited} />
    {selected === undefined || selectedDefinition !== undefined ? null : <ReadNotice state={exact} />}
  </section>;
}

export function SchedulerSourcePicker({ applicationId, selected, change, revision, disabled, pinned, suspendReads = false, provider, onClear }: {
  readonly applicationId: string; readonly selected?: Pick<SchedulerTrigger, "applicationId" | "triggerId"> | undefined;
  readonly change: (trigger: SchedulerTrigger) => void;
  readonly revision: number; readonly disabled: boolean;
  readonly pinned?: SchedulerTrigger | undefined;
  readonly suspendReads?: boolean;
  readonly provider?: SchedulerTriggerTypeReference | undefined;
  readonly onClear?: (() => void) | undefined;
}) {
  const pages = useSchedulerChoices<SchedulerTrigger>(`/api/portal/applications/${applicationId}/scheduler/available-triggers`, {},
    JSON.stringify([applicationId, provider?.applicationId, provider === undefined ? undefined : schedulerKey(provider.provider), "scheduler-available-triggers"]), revision, suspendReads, schedulerTriggerKey);
  const matchesProvider = (item: SchedulerTrigger) => provider === undefined || item.applicationId === provider.applicationId
    && schedulerKey(item.definition.provider) === schedulerKey(provider.provider);
  const values = pages.items.filter(matchesProvider);
  if (pinned !== undefined && selected !== undefined && schedulerTriggerKey(pinned) === schedulerTriggerKey(selected)
    && matchesProvider(pinned) && !values.some(item => schedulerTriggerKey(item) === schedulerTriggerKey(pinned))) { values.unshift(pinned); }
  const option = (item: SchedulerTrigger) => ({ key: schedulerTriggerKey(item), label: item.definition.name,
    description: `${item.definition.provider.ownerApplication} · ${item.state}${schedulerTriggerChoiceSupported(item) ? "" : " · Unsupported provider kind"}`,
    disabled: !schedulerTriggerChoiceSupported(item) });
  const pinnedValue = values.find(item => selected !== undefined && schedulerTriggerKey(item) === schedulerTriggerKey(selected));
  return <section><SearchableCombobox label="Published trigger" scopeKey={pages.scope} options={values.map(option)}
    selectedKey={selected === undefined ? undefined : schedulerTriggerKey(selected)} pinnedOption={pinnedValue === undefined ? undefined : option(pinnedValue)}
    disabled={disabled || suspendReads} loading={pages.state.busy} stale={pages.stale} denied={pages.denied}
    hasMore={pages.nextCursor !== undefined && !pages.atLimit} onLoadMore={pages.loadMore} clearable={onClear !== undefined}
    onSelectionChange={key => { if (key === undefined) { onClear?.(); return; } const found = values.find(item => schedulerTriggerKey(item) === key);
      if (found !== undefined && schedulerTriggerChoiceSupported(found)) { change(found); } }} />
    <ReadNotice state={pages.state} restart={pages.restart} /><ChoiceLimit reached={pages.atLimit} more={pages.nextCursor !== undefined || pages.limited} />
  </section>;
}

export function SchedulerTriggerProviderPicker({ applicationId, selected, reference, change, disabled, suspendReads = false, revision = 0, onClear, onResolved }: {
  readonly applicationId: string; readonly selected?: SchedulerTriggerProviderChoice | undefined;
  readonly change: (choice: SchedulerTriggerProviderChoice) => void; readonly disabled: boolean; readonly suspendReads?: boolean;
  readonly reference?: SchedulerTriggerTypeReference | undefined;
  readonly revision?: number | undefined;
  readonly onClear?: (() => void) | undefined;
  readonly onResolved?: ((choice: SchedulerTriggerProviderChoice) => void) | undefined;
}) {
  const pages = useSchedulerChoices<SchedulerTriggerProviderChoice>(`/api/portal/applications/${applicationId}/scheduler/available-trigger-providers`, {},
    JSON.stringify([applicationId, "scheduler-available-trigger-providers"]), revision, suspendReads, schedulerProviderChoiceKey);
  const selectedKey = reference === undefined ? selected === undefined ? undefined : schedulerProviderChoiceKey(selected)
    : JSON.stringify([reference.applicationId, schedulerKey(reference.provider)]);
  const supplied = selected !== undefined && schedulerProviderChoiceKey(selected) === selectedKey ? selected
    : pages.items.find(item => schedulerProviderChoiceKey(item) === selectedKey);
  const exact = usePortalRead<CapabilityDefinition>(suspendReads || reference === undefined || supplied !== undefined ? null
    : queryUrl(`/api/portal/applications/${reference.applicationId}/scheduler/definition`, featureQuery(reference.provider)), revision);
  const incoming = ready(exact);
  const publisher = reference?.applicationId, providerKey = reference === undefined ? undefined : schedulerKey(reference.provider);
  const resolved = useMemo(() => publisher !== undefined && incoming !== undefined && schedulerKey(incoming.key) === providerKey
    ? { applicationId: publisher, definition: incoming } : undefined, [publisher, providerKey, incoming]);
  const pinned = supplied ?? resolved;
  const items = [...pages.items];
  if (pinned !== undefined && !items.some(item => schedulerProviderChoiceKey(item) === schedulerProviderChoiceKey(pinned))) { items.unshift(pinned); }
  const matched = items.find(item => schedulerProviderChoiceKey(item) === selectedKey);
  const callback = useRef(onResolved); callback.current = onResolved;
  useEffect(() => {
    if (!suspendReads && !pages.denied && !pages.stale && !pages.state.busy && matched !== undefined) { callback.current?.(matched); }
  }, [suspendReads, pages.scope, pages.denied, pages.stale, pages.state.busy, matched]);
  const option = (item: SchedulerTriggerProviderChoice) => ({ key: schedulerProviderChoiceKey(item), label: item.definition.displayName,
    description: `${item.definition.key.ownerApplication} · ${item.definition.key.executionScope} · definition ${item.definition.key.definitionVersion}`,
    disabled: item.definition.key.kind !== "triggerProvider" });
  return <section><SearchableCombobox label="Trigger type" scopeKey={pages.scope} options={pages.items.map(option)} selectedKey={selectedKey}
    pinnedOption={matched === undefined ? undefined : option(matched)} disabled={disabled || suspendReads} loading={pages.state.busy || exact.busy}
    stale={pages.stale || exact.stale === true} denied={pages.denied || exact.reply !== undefined && ["denied", "not-found", "unauthenticated"].includes(exact.reply.state)}
    hasMore={pages.nextCursor !== undefined} onLoadMore={pages.loadMore} clearable={onClear !== undefined}
    onSelectionChange={key => { if (key === undefined) { onClear?.(); return; } const found = items.find(item => schedulerProviderChoiceKey(item) === key);
      if (found !== undefined && found.definition.key.kind === "triggerProvider") { change(found); } }} />
    <ReadNotice state={pages.state} restart={pages.restart} /><ChoiceLimit reached={pages.atLimit} more={pages.nextCursor !== undefined || pages.limited} />
    {reference === undefined || supplied !== undefined ? null : <ReadNotice state={exact} />}
  </section>;
}

/** Reuses actual RM08 Save/Deploy/adoption owners. Selecting a map is not an adoption or activation assertion. */
export function SchedulerConfiguration({ applicationId, definition, selected, change, title, revision, onLocalState, onExpanded, suspended = false,
  active = true, compact = false, onBusyChanged, onConfigurationChanged, onCandidatePayloadChanged, onCalendarCandidateChanged }: {
  readonly applicationId: string; readonly definition: CapabilityDefinition; readonly selected?: SchedulerSettingsSelection | undefined;
  readonly change: (selection: SchedulerSettingsSelection) => void; readonly title: string; readonly revision: number;
  readonly onLocalState?: ((dirtyOrBusy: boolean) => void) | undefined;
  readonly onExpanded?: ((expanded: boolean) => void) | undefined;
  readonly suspended?: boolean;
  readonly active?: boolean;
  readonly compact?: boolean;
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
  return <section className={compact ? "scheduler-configuration-compact" : "card"}><h3>{title}</h3>{compact ? null : <p>Persistent settings use the existing Configuration Save and Deploy flow. Invocation mappings are separate.</p>}
    {contract === undefined ? <p className="notice">This definition supplies no editable Configuration contract.</p> : <>
      {compact ? null : <Facts><Fact label="Configuration">{contract.configurationId}</Fact><Fact label="Schema">{contract.schemaVersion}</Fact>
        <Fact label="Task selection">{selected === undefined ? "Not selected" : "An exact deployed release and generation are retained"}</Fact></Facts>}
      <ReadNotice state={mapState} />
      <label htmlFor={releaseId}>Deployed settings</label><select id={releaseId} value={releases.includes(release) ? release : ""} disabled={mapState.busy || mapState.stale || map === undefined}
        onChange={event => choose(event.target.value)}><option value="">Choose an actual deployed selection</option>{releases.map((id, index) => <option key={id} value={id}>
          {map?.defaultReleaseId === id ? "Default deployment" : `Targeted deployment ${index + 1}`}</option>)}</select>
      <button type="button" disabled={map === undefined || map.generation === undefined || !releases.includes(release) || mapState.busy || mapState.stale}
        onClick={() => { if (map?.generation !== undefined && releases.includes(release)) { change({ applicationId, configurationId: contract.configurationId,
          schemaVersion: contract.schemaVersion, releaseId: release, assignmentGeneration: map.generation }); } }}>Use selected deployed settings</button>
      <button type="button" onClick={() => refresh(value => value + 1)}>Refresh Configuration status</button>
      <button type="button" disabled={localBlocked || suspended && !open} aria-expanded={open} onClick={() => { onExpanded?.(!open); setOpen(value => !value); }}>{open ? "Close Configuration versions" : "Save / Deploy Configuration"}</button>
      {compact ? null : <p className="muted">A selected deployment still requires the actual owner’s adoption. Whole-task preview checks the inherited workload and exact settings; it can refuse a different targeted release.</p>}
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
