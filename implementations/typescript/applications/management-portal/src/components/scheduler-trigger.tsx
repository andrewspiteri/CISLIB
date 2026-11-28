"use client";

import { useEffect, useRef, useState } from "react";
import type { CapabilityDefinition, SchedulerSettingsSelection, SchedulerTrigger } from "@cislib/management-client";
import { featureQuery } from "../portal-catalog.ts";
import { schedulerOperationClean } from "../scheduler-model.ts";
import { capturePortalContext, portalContextKey } from "../portal-context.ts";
import { ProtectedStateOwner } from "../protected-state.ts";
import { useProtectedPortal } from "./protected-context";
import { SchedulerConfiguration, SchedulerDefinitionPicker } from "./scheduler-selectors";
import { SchedulerOriginalResults, useSchedulerCommand } from "./scheduler-command";
import { Facts, Fact, Panel, ReadNotice, TechnicalDetails, queryUrl, ready, usePortalRead } from "./shared";

export function SchedulerTriggerContext({ trigger, selected, select, refresh, revision, onLocalState, onExpanded, suspended = false }: {
  readonly trigger: SchedulerTrigger; readonly selected?: SchedulerSettingsSelection | undefined;
  readonly select: (selection: SchedulerSettingsSelection) => void; readonly refresh: () => void; readonly revision: number;
  readonly onLocalState: (blocked: boolean) => void;
  readonly onExpanded?: ((expanded: boolean) => void) | undefined;
  readonly suspended?: boolean;
}) {
  const [selection, choose] = useState<SchedulerSettingsSelection>(), [reason, setReason] = useState("");
  const [configurationBusy, setConfigurationBusy] = useState(false);
  const definition = usePortalRead<CapabilityDefinition>(suspended ? null : queryUrl(`/api/portal/applications/${trigger.applicationId}/scheduler/definition`, featureQuery(trigger.definition.provider)), revision);
  const retainedProvider = useRef<CapabilityDefinition | undefined>(undefined);
  if (!suspended) { retainedProvider.current = ready(definition); }
  const provider = ready(definition) ?? (suspended ? retainedProvider.current : undefined), base = `/api/portal/applications/${trigger.applicationId}/scheduler/triggers/${trigger.triggerId}`;
  const operation = useSchedulerCommand({ family: "management.scheduler.trigger.write", target: { applicationId: trigger.applicationId, triggerId: trigger.triggerId } });
  const blocked = configurationBusy || operation.busy || suspended;
  const localBlocked = configurationBusy || operation.busy;
  useEffect(() => { onLocalState(localBlocked); return () => onLocalState(false); }, [onLocalState, localBlocked]);
  const allowed = (name: string) => trigger.actions?.some(item => item.operationId === name && item.supported && item.allowed) === true;
  async function revise() {
    if (blocked || selection === undefined || !allowed("updateSchedulerTrigger")) { return; }
    const result = await operation.start(base, "PUT", { commandVersion: 1, triggerId: trigger.triggerId,
      definition: { name: trigger.definition.name, provider: trigger.definition.provider, configuration: selection, enabled: trigger.definition.enabled ?? false }, reason }, trigger.eTag);
    if (schedulerOperationClean(result)) { choose(undefined); refresh(); }
  }
  async function state(intent: string) {
    if (blocked || !allowed("changeSchedulerTriggerState")) { return; }
    const result = await operation.start(base + "/state", "POST", { commandVersion: 1, intent, reason }, trigger.eTag);
    if (schedulerOperationClean(result)) { refresh(); }
  }
  return <><Facts><Fact label="Configured trigger">{trigger.definition.name}</Fact><Fact label="Source state">{trigger.state}</Fact>
    <Fact label="Source revision">{trigger.revision}</Fact><Fact label="Provider">{provider?.displayName}</Fact></Facts>
    <p className="notice">This configured source may be shared by other Tasks. Revising or disabling it affects that shared source; changing this Task alone never rewrites it.</p>
    <ReadNotice state={definition} />
    {provider === undefined ? null : <SchedulerConfiguration applicationId={trigger.applicationId} definition={provider} selected={selection ?? trigger.definition.configuration}
      change={choose} title="Persistent shared trigger settings" revision={revision} onLocalState={setConfigurationBusy} onExpanded={onExpanded} suspended={suspended} />}
    <label>Shared source reason<input value={reason} maxLength={1024} disabled={blocked} onChange={event => setReason(event.target.value)} /></label>
    <button disabled={blocked || reason.trim() === "" || selection === undefined || !allowed("updateSchedulerTrigger")} onClick={() => { void revise(); }}>Revise shared configured trigger</button>
    {["enable", "disable", "retire"].map(intent => <button key={intent} disabled={blocked || reason.trim() === "" || !allowed("changeSchedulerTriggerState")}
      onClick={() => { void state(intent); }}>{intent[0]!.toUpperCase() + intent.slice(1)} shared trigger</button>)}
    <p>Source revision, actual owner adoption and enablement are separate steps. Native preview explains pending or unsupported settings without replacing the Task’s old active revision.</p>
    <button disabled={blocked || trigger.definition.configuration === undefined} onClick={() => { if (trigger.definition.configuration !== undefined) { select(trigger.definition.configuration); } }}>Use this source’s current settings in Task</button>
    <TechnicalDetails fields={[{ label: "Configured trigger ID", value: trigger.triggerId }, { label: "Source application ID", value: trigger.applicationId },
      { label: "Provider definition ID", value: trigger.definition.provider.definitionId }, { label: "Provider definition version", value: trigger.definition.provider.definitionVersion },
      { label: "Task-selected source release", value: selected?.releaseId }, { label: "Current source release", value: trigger.definition.configuration?.releaseId }]} />
    <SchedulerOriginalResults operation={operation} recovered={value => { if (schedulerOperationClean(value)) { refresh(); } }} />
  </>;
}

export function SchedulerTriggerCreation({ open, applicationId, close, created }: {
  readonly open: boolean; readonly applicationId: string; readonly close: () => void; readonly created: (triggerId: string) => void;
}) {
  return !open ? null : <CreateSource key={applicationId} applicationId={applicationId} close={close} created={created} />;
}
function CreateSource({ applicationId, close, created }: { readonly applicationId: string; readonly close: () => void; readonly created: (triggerId: string) => void }) {
  const { owner: portal, snapshot: session } = useProtectedPortal();
  const [draftOwner] = useState(() => new ProtectedStateOwner<{ readonly applicationId: string }>({ context: session.context, receipts: portal.receipts }));
  const [triggerId] = useState(() => crypto.randomUUID()), [provider, chooseProvider] = useState<CapabilityDefinition>();
  const [selection, chooseSelection] = useState<SchedulerSettingsSelection>(), [name, setName] = useState(""), [reason, setReason] = useState("");
  const [configurationBusy, setConfigurationBusy] = useState(false);
  const [configurationExpanded, setConfigurationExpanded] = useState(false);
  const title = useRef<HTMLHeadingElement>(null);
  const capabilities = usePortalRead<readonly { operationId: string; allowed: boolean }[]>(`/api/portal/applications/${applicationId}/scheduler/capabilities`);
  const operation = useSchedulerCommand({ family: "management.scheduler.trigger.write", target: { applicationId, triggerId } });
  const selectedDefinition = usePortalRead<CapabilityDefinition>(configurationExpanded || provider === undefined ? null
    : queryUrl(`/api/portal/applications/${applicationId}/scheduler/definition`, featureQuery(provider.key)));
  useEffect(() => portal.register(draftOwner), [portal, draftOwner]);
  const currentContext = capabilities.reply?.state === "ready" ? capturePortalContext(capabilities.reply.context) : undefined;
  useEffect(() => {
    if (currentContext === undefined || session.context === undefined || session.blocked
      || portalContextKey(currentContext) !== portalContextKey(session.context)) { draftOwner.permissionLost(); return; }
    draftOwner.setContext(currentContext); draftOwner.selectTarget({ requestKey: `/api/portal/applications/${applicationId}/scheduler/triggers/${triggerId}#new`, applicationId });
    void draftOwner.request(async () => ({ state: "ready", context: currentContext, value: { applicationId } }));
  }, [applicationId, triggerId, currentContext, session.context, session.blocked, draftOwner]);
  useEffect(() => {
    if (selectedDefinition.reply !== undefined && ["denied", "not-found", "unauthenticated"].includes(selectedDefinition.reply.state)) {
      chooseProvider(undefined); chooseSelection(undefined);
    }
  }, [selectedDefinition.reply]);
  const supported = provider?.supportedOperations.includes("createConfigured") === true;
  const allowed = ready(capabilities)?.some(item => item.operationId === "createSchedulerTrigger" && item.allowed) === true;
  const dirty = name.length > 0 || reason.length > 0 || configurationBusy;
  useEffect(() => { draftOwner.setIntentDirty(dirty); }, [draftOwner, dirty]);
  function leave() {
    if (operation.busy || configurationBusy || dirty && !window.confirm("Discard this local configured-trigger draft? Original operation references remain retained.")) { return; }
    close();
  }
  async function submit() {
    if (provider === undefined || ready(selectedDefinition) === undefined || !supported || !allowed || operation.busy || configurationBusy
      || session.blocked || provider.configurationContract !== undefined && selection === undefined) { return; }
    const result = await operation.start(`/api/portal/applications/${applicationId}/scheduler/triggers`, "POST", {
      commandVersion: 1, triggerId, definition: { name, provider: provider.key, ...(selection === undefined ? {} : { configuration: selection }), enabled: false }, reason }, "*");
    if (schedulerOperationClean(result)) { created(triggerId); }
  }
  return <Panel open close={leave} title="Create configured trigger" eyebrow="Shared source" subtitle="The source remains disabled until explicitly enabled after native validation and adoption."
    origin={null} fallback={title.current} wide>
    <h3 ref={title}>Named source</h3><label>Trigger name<input value={name} maxLength={256} disabled={operation.busy || configurationBusy} onChange={event => setName(event.target.value)} /></label>
    <SchedulerDefinitionPicker applicationId={applicationId} kind="triggerProvider" selected={provider?.key} pinned={provider}
      change={value => { chooseProvider(value); chooseSelection(undefined); }} revision={0} suspendReads={configurationExpanded} disabled={operation.busy || configurationBusy || configurationExpanded} />
    {provider === undefined ? null : <><p>{supported ? "This provider declares configured-source creation." : "This provider does not support creating another configured source."}</p>
      <ReadNotice state={selectedDefinition} /><SchedulerConfiguration applicationId={applicationId} definition={provider} selected={selection} change={chooseSelection}
        title="Provider Configuration" revision={0} onLocalState={setConfigurationBusy} onExpanded={setConfigurationExpanded} /></>}
    <ReadNotice state={capabilities} /><label>Reason<input value={reason} maxLength={1024} disabled={operation.busy || configurationBusy} onChange={event => setReason(event.target.value)} /></label>
    <button className="primary" disabled={!supported || !allowed || operation.busy || configurationBusy || name.trim() === "" || reason.trim() === ""}
      onClick={() => { void submit(); }}>Create disabled configured trigger</button>
    <SchedulerOriginalResults operation={operation} recovered={value => {
      if (schedulerOperationClean(value) && value?.original?.result?.kind === "triggerCreated") { created(triggerId); }
    }} />
  </Panel>;
}
