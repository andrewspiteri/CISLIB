"use client";

import { useEffect, useId, useRef, useState } from "react";
import type { ConfigurationShape, FormDescription, SchedulerCalendar, SchedulerTaskPreview } from "@cislib/management-client";
import type { PortalReply } from "../portal-model.ts";
import { calendarCandidate, calendarConfigurationValue, calendarLocalTimeToken, configurationPointer, selectCalendarForm,
  selectCalendarMissedPolicy, supportedCalendarForms } from "../configuration-form.ts";
import type { PresentedConfigurationField } from "../configuration-form.ts";
import { configurationFields, omitConfigurationValue, setConfigurationValue } from "../configuration-draft.ts";
import { capturePortalContext, portalContextHeader, portalContextKey } from "../portal-context.ts";
import { ProtectedStateOwner } from "../protected-state.ts";
import { currentSchedulerPreview, schedulerCalendarPreviewBody } from "../scheduler-preview-model.ts";
import { useProtectedPortal } from "./protected-context";
import { ConfigurationDurationField } from "./configuration-duration-field";
import { useProtectedRegistration } from "./protected-registration";
import { SearchableCombobox } from "./searchable-combobox";

const weekdayLabels = [[1, "Monday"], [2, "Tuesday"], [3, "Wednesday"], [4, "Thursday"], [5, "Friday"], [6, "Saturday"], [0, "Sunday"]] as const;
const calendarTimeZones = [...new Set(["UTC", ...Intl.supportedValuesOf("timeZone")])].map(zone => ({ key: zone, label: zone }));

/** The fixed delivered calendar component edits only declared source members and previews through the existing native evaluator. */
export function ConfigurationCalendarField({ applicationId, rootShape, field, description, raw, disabled, change, pendingChanged, onCalendarCandidateChanged }: {
  readonly applicationId?: string | undefined; readonly rootShape: ConfigurationShape; readonly field: PresentedConfigurationField; readonly description?: FormDescription | undefined;
  readonly raw: string; readonly disabled: boolean; readonly change: (raw: string) => void;
  readonly pendingChanged: (path: string, pending: boolean) => void; readonly onCalendarCandidateChanged?: ((calendar: SchedulerCalendar | undefined) => void) | undefined;
}) {
  const controlId = useId();
  const formId = `${controlId}-calendar-form`, missedPolicyId = `${controlId}-calendar-missed-policy`, failurePolicyId = `${controlId}-calendar-failure-policy`;
  const { owner: portal, snapshot: session } = useProtectedPortal();
  const [owner] = useState(() => new ProtectedStateOwner<SchedulerTaskPreview>({ context: session.context, receipts: portal.receipts }));
  const { ensureRegistered, retireIfEmpty } = useProtectedRegistration(owner, { deferIdleRegistration: true });
  const [busy, setBusy] = useState(false), [message, setMessage] = useState<string>();
  const [pendingControls, setPendingControls] = useState<ReadonlySet<string>>(() => new Set());
  const [result, setResult] = useState<{ readonly key: string; readonly zone: string; readonly value: SchedulerTaskPreview }>();
  const active = useRef(true), serial = useRef(0), changed = useRef(onCalendarCandidateChanged);
  changed.current = onCalendarCandidateChanged;
  const value = calendarConfigurationValue(rootShape, raw, field.path);
  const candidate = calendarCandidate(rootShape, raw, field.path, description);
  const candidateKey = JSON.stringify([applicationId, session.context === undefined ? null : portalContextKey(session.context), candidate]);
  const currentKey = useRef(candidateKey);
  currentKey.current = candidateKey;
  useEffect(() => { active.current = true; return () => { active.current = false; changed.current?.(undefined); }; }, []);
  useEffect(() => {
    owner.selectTarget(undefined); retireIfEmpty();
    changed.current?.(session.blocked || pendingControls.size !== 0 ? undefined : candidate);
  }, [candidateKey, session.blocked, pendingControls.size, owner, retireIfEmpty]);
  const members = new Map(field.shape.members?.map(member => [member.name, member.shape]));
  const supported = supportedCalendarForms(field.shape);
  const declaredPolicies = members.get("missedRunPolicy")?.allowedValues;
  const policies = ["skip", "runLatestOnce", "catchUpBounded"].filter(policy => (declaredPolicies === undefined || declaredPolicies.includes(policy))
    && (policy !== "catchUpBounded" || members.has("maximumCatchUp") && members.has("catchUpWindowMs")));
  const selected = typeof value?.form === "string" ? value.form : "";
  const selectedSupported = supported.includes(selected);
  const blocked = disabled || busy || value === undefined;
  const hint = (name: string) => description?.fields.find(item => item.path === configurationPointer([...field.path, name]));
  const label = (name: string, fallback: string) => hint(name)?.label ?? fallback;
  const readOnly = (name: string) => blocked || hint(name)?.readOnly === true;
  const declaredReadOnly = (names: readonly string[]) => names.some(name => hint(name)?.readOnly === true);
  function fieldNote(name: string) {
    const declared = hint(name);
    return declared?.description === undefined && declared?.readOnly !== true ? null : <>
      {declared?.description === undefined ? null : <p>{declared.description}</p>}
      {declared?.readOnly !== true ? null : <p className="muted">Read-only registered field.</p>}</>;
  }
  function update(make: () => string): boolean {
    try { change(make()); setMessage(undefined); return true; }
    catch { setMessage("The previous exact source draft is retained. Complete its containing object and stay within the existing draft byte limit."); return false; }
  }
  function set(name: string, token: string): boolean { return update(() => setConfigurationValue(raw, [...field.path, name], token)); }
  function markPending(path: string, pending: boolean) {
    setPendingControls(current => {
      if (current.has(path) === pending) { return current; }
      const next = new Set(current);
      if (pending) { next.add(path); } else { next.delete(path); }
      return next;
    });
    pendingChanged(path, pending);
  }
  async function preview() {
    const context = portal.getSnapshot().context;
    if (busy || pendingControls.size !== 0 || candidate === undefined || applicationId === undefined || session.blocked || context === undefined) { return; }
    const key = candidateKey, epoch = portal.getSnapshot().epoch;
    setBusy(true); setMessage(undefined); setResult(undefined);
    try {
      const requestBody = await schedulerCalendarPreviewBody(candidate, new Date().toISOString().replace("Z", "0000Z"));
      const current = portal.getSnapshot();
      if (!active.current || currentKey.current !== key || current.blocked || current.context === undefined || current.epoch !== epoch
        || portalContextKey(current.context) !== portalContextKey(context)) { return; }
      ensureRegistered();
      owner.setContext(current.context); owner.selectTarget({ requestKey: `/calendar-preview/${++serial.current}`, applicationId });
      await owner.request(async ticket => {
        if (ticket.context === undefined) { return { state: "unauthenticated" }; }
        const response = await fetch(`/api/portal/applications/${applicationId}/scheduler/calendar/preview`, { method: "POST", signal: ticket.signal,
          credentials: "same-origin", cache: "no-store", redirect: "error", headers: { "Content-Type": "application/json", [portalContextHeader]: portalContextKey(ticket.context) },
          body: requestBody });
        const body = await response.json() as PortalReply<SchedulerTaskPreview>;
        if (body.state === "unauthenticated") { if (portal.getSnapshot().epoch === epoch) { portal.signOut(); } return { state: "unauthenticated" }; }
        if (body.context !== undefined && !portal.observe(body.context, epoch, owner).accepted) { return { state: "unavailable" }; }
        const actual = capturePortalContext(body.context);
        return body.state === "ready" && actual !== undefined ? { state: "ready", context: actual, value: body.value }
          : { state: body.state === "ready" ? "unavailable" : body.state, ...(actual === undefined ? {} : { context: actual }) };
      });
      const observed = currentSchedulerPreview(owner.view);
      if (active.current && currentKey.current === key && observed !== undefined) {
        setResult({ key, zone: candidate.timeZoneId ?? "UTC", value: observed.value });
      } else if (active.current && currentKey.current === key) {
        setMessage("The native calendar preview is unavailable for this current source and caller.");
      }
    } catch { if (active.current && currentKey.current === key) { setMessage("Complete the supported calendar fields and use an available IANA time zone. Native preview could not validate this candidate."); } }
    finally { retireIfEmpty(); if (active.current) { setBusy(false); } }
  }
  function duration(name: string, fallback: string) {
    const shape = members.get(name);
    if (shape === undefined) { return null; }
    const path = [...field.path, name], id = controlId + "-configuration-calendar-" + encodeURIComponent(configurationPointer(path));
    const sourceField = configurationFields(rootShape, raw).fields.find(item => configurationPointer(item.path) === configurationPointer(path));
    if (sourceField === undefined) { return <p key={name} className="notice">This duration is beyond the supported form bounds. Its exact source is retained.</p>; }
    return <div key={name}><label htmlFor={id}>{label(name, fallback)}</label><ConfigurationDurationField id={id} label={label(name, fallback)}
      field={sourceField}
      unit={hint(name)?.unit ?? "milliseconds"} disabled={readOnly(name)} apply={token => set(name, token)}
      pendingChanged={pending => markPending(configurationPointer(path), pending)} />
      {fieldNote(name)}</div>;
  }
  const currentPreview = currentSchedulerPreview(owner.view);
  const shown = result !== undefined && result.key === candidateKey && currentPreview?.value === result.value && !session.blocked && !busy && pendingControls.size === 0 ? result : undefined;
  return <fieldset className="configuration-calendar"><legend>{field.label}</legend>
    {supported.length === 0 ? <p className="notice" role="status">This registered calendar schema has no supported schedule form.</p> : <>
      {value === undefined ? <button type="button" disabled={disabled} onClick={() => update(() => setConfigurationValue(raw, field.path, "{}"))}>Use explicit calendar settings</button> : null}
      {selected === "" || selectedSupported ? null : <p className="notice" role="status">This source uses a schedule form unsupported by its registered schema. The exact draft is retained.</p>}
      <label htmlFor={formId}>{label("form", "Schedule type")}</label><select id={formId} value={selectedSupported ? selected : ""} disabled={blocked || declaredReadOnly(["form", "delayMs", "initialDelayMs", "localTime", "timeZoneId", "weekdays", "maximumCatchUp", "catchUpWindowMs", "runImmediately", "failurePolicy"])} onChange={event => {
        if (event.target.value !== "") { update(() => selectCalendarForm(raw, field.path, event.target.value, field.shape)); }
      }}>
        <option value="">Choose a schedule type</option>{supported.map(form => <option key={form} value={form}>{form === "fixedDelay" ? "FixedDelay" : form === "weekly" ? "Weekly" : "Daily"}</option>)}</select>{fieldNote("form")}
      {!selectedSupported || selected !== "daily" && selected !== "weekly" ? null : <>
        <CalendarLocalTime value={typeof value?.localTime === "string" ? value.localTime : ""} disabled={readOnly("localTime")} label={label("localTime", "Local execution time")}
          apply={token => set("localTime", token)} pendingChanged={pending => markPending(configurationPointer([...field.path, "localTime"]), pending)} />{fieldNote("localTime")}
        <SearchableCombobox label={label("timeZoneId", "Time zone")} options={calendarTimeZones}
          selectedKey={typeof value?.timeZoneId === "string" ? value.timeZoneId : undefined}
          pinnedOption={typeof value?.timeZoneId === "string" && value.timeZoneId !== "" ? { key: value.timeZoneId, label: value.timeZoneId } : undefined}
          scopeKey={JSON.stringify([applicationId, session.context === undefined ? null : portalContextKey(session.context), field.path])}
          disabled={readOnly("timeZoneId")} denied={session.blocked}
          onSelectionChange={zone => { set("timeZoneId", JSON.stringify(zone ?? "")); }} />{fieldNote("timeZoneId")}
        <p className="muted">Choose an explicit IANA time zone. The native calendar evaluator validates its availability and daylight-saving rules.</p>
        {selected !== "weekly" ? null : <fieldset><legend>{label("weekdays", "Weekdays")}</legend><div style={{ display: "flex", flexWrap: "wrap", gap: 12 }}>{weekdayLabels.map(([day, name]) => <label key={day}>
          <input type="checkbox" style={{ width: "auto", minHeight: 0, marginRight: 8 }} disabled={readOnly("weekdays")} checked={Array.isArray(value?.weekdays) && value.weekdays.includes(day)} onChange={event => {
            const previous = Array.isArray(value?.weekdays) ? value.weekdays.filter(item => Number.isInteger(item) && item >= 0 && item <= 6) as number[] : [];
            set("weekdays", JSON.stringify(event.target.checked ? [...previous, day] : previous.filter(item => item !== day)));
          }} />{name}</label>)}</div>{fieldNote("weekdays")}</fieldset>}
      </>}
      {!selectedSupported || selected !== "fixedDelay" ? null : <>{duration("delayMs", "Delay after completion")}{duration("initialDelayMs", "Initial delay")}
        <p className="muted">FixedDelay waits for the established completion of its associated task. Later occurrences cannot be predicted as a fixed period.</p>
        {members.has("runImmediately") ? <label><input type="checkbox" style={{ width: "auto", minHeight: 0, marginRight: 8 }} disabled={readOnly("runImmediately") || hint("initialDelayMs")?.readOnly === true} checked={value?.runImmediately === true}
          onChange={event => update(() => { let next = setConfigurationValue(raw, [...field.path, "runImmediately"], JSON.stringify(event.target.checked));
            if (event.target.checked && members.has("initialDelayMs")) { next = setConfigurationValue(next, [...field.path, "initialDelayMs"], '"0"'); }
            else if (value?.initialDelayMs === "0") { next = omitConfigurationValue(next, [...field.path, "initialDelayMs"]); }
            return next; })} />{label("runImmediately", "Run immediately on activation")}</label> : null}{fieldNote("runImmediately")}
        {members.has("failurePolicy") ? <><label htmlFor={failurePolicyId}>{label("failurePolicy", "After a known failure")}</label><select id={failurePolicyId} value={typeof value?.failurePolicy === "string" ? value.failurePolicy : "pause"}
          disabled={readOnly("failurePolicy")} onChange={event => set("failurePolicy", JSON.stringify(event.target.value))}><option value="pause">Pause until explicitly resumed</option><option value="continue">Continue</option></select></> : null}{fieldNote("failurePolicy")}
      </>}
      <label htmlFor={missedPolicyId}>{label("missedRunPolicy", "Missed-event policy")}</label><select id={missedPolicyId} value={typeof value?.missedRunPolicy === "string" ? value.missedRunPolicy : ""}
        disabled={readOnly("missedRunPolicy") || declaredReadOnly(["maximumCatchUp", "catchUpWindowMs"]) || selected === "fixedDelay" || !selectedSupported} onChange={event => {
          if (event.target.value !== "") { update(() => selectCalendarMissedPolicy(raw, field.path, event.target.value, field.shape)); }
        }}>
        <option value="">Choose a policy</option>{policies.map(policy => <option key={policy} value={policy}>{policy === "skip" ? "Skip missed occurrences" : policy === "runLatestOnce" ? "Run the latest once" : "Bounded catch-up"}</option>)}</select>{fieldNote("missedRunPolicy")}
      {value?.missedRunPolicy !== "catchUpBounded" || selected === "fixedDelay" ? null : <>
        <label>{label("maximumCatchUp", "Maximum catch-up occurrences")}<input type="number" min={1} max={10000} step={1} disabled={readOnly("maximumCatchUp")}
          value={typeof value.maximumCatchUp === "number" ? value.maximumCatchUp : ""} onChange={event => {
            if (/^[1-9][0-9]{0,3}$|^10000$/u.test(event.target.value)) { set("maximumCatchUp", event.target.value); }
          }} /></label>{fieldNote("maximumCatchUp")}{duration("catchUpWindowMs", "Catch-up window")}</>}
      <button type="button" disabled={busy || pendingControls.size !== 0 || candidate === undefined || applicationId === undefined || session.blocked} onClick={() => { void preview(); }}>Preview calendar occurrences</button>
      <p className="muted">This candidate preview neither saves nor deploys Configuration and does not create events, runs or activate the Scheduled Task.</p>
      {message === undefined ? null : <p className="notice" role="status">{message}</p>}
      {shown === undefined ? null : <section aria-label="Calendar occurrence preview"><p>Time zone: <strong>{shown.zone}</strong></p>
        {shown.value.issues.map(issue => <p className="validation" key={issue.path + issue.code}>{issue.path}: {issue.code}</p>)}
        {shown.value.nextOccurrencesUtc.map(instant => <p key={instant}><time dateTime={instant}>{localOccurrence(instant, shown.zone)}</time> <span className="muted">({instant} UTC)</span></p>)}</section>}
    </>}
  </fieldset>;
}
function localOccurrence(value: string, zone: string): string {
  try { return new Intl.DateTimeFormat(undefined, { dateStyle: "full", timeStyle: "long", timeZone: zone }).format(new Date(value)); }
  catch { return value; }
}
function CalendarLocalTime({ value, disabled, label, apply, pendingChanged }: {
  readonly value: string; readonly disabled: boolean; readonly label: string; readonly apply: (token: string) => boolean; readonly pendingChanged: (pending: boolean) => void;
}) {
  const [text, setText] = useState(value), [error, setError] = useState<string>();
  const pending = useRef(pendingChanged);
  pending.current = pendingChanged;
  useEffect(() => { setText(value); setError(undefined); pending.current(false); }, [value]);
  useEffect(() => () => pending.current(false), []);
  return <div><label>{label}<input value={text} disabled={disabled} placeholder="09:00" maxLength={16} aria-invalid={error !== undefined}
    onChange={event => { setText(event.target.value); setError(undefined); pending.current(event.target.value !== value); }} /></label>
    <button type="button" disabled={disabled || text === ""} onClick={() => { try { if (apply(calendarLocalTimeToken(text))) { pending.current(false); } setError(undefined); }
      catch (failure) { setError(failure instanceof Error ? failure.message : "Enter a supported local time."); } }}>Apply local time</button>
    {error === undefined ? null : <p className="validation" role="alert">{error}</p>}</div>;
}
