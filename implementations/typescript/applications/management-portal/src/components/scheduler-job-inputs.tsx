"use client";

import { useEffect, useId, useRef, useState } from "react";
import type { ReactNode } from "react";
import type { ConfigurationShape } from "@cislib/management-client";
import type { SchedulerEditorDraft } from "../scheduler-editor-model.ts";
import { normalizeSchedulerRetry, readFriendlyMappings, removeFriendlyMapping, setFriendlyMappingConstant } from "../scheduler-job-input-model.ts";
import type { FriendlySchedulerInput } from "../scheduler-job-input-model.ts";

/** Task invocation arguments only. Persistent Job settings retain their existing Configuration owner. */
export function SchedulerJobInputs({ value, change, inputShape, disabled, advancedMappings, advancedExecution, onPendingChanged }: {
  readonly value: SchedulerEditorDraft;
  readonly change: (value: SchedulerEditorDraft) => void;
  readonly inputShape?: ConfigurationShape | undefined;
  readonly disabled: boolean;
  readonly advancedMappings?: ReactNode;
  readonly advancedExecution?: ReactNode;
  readonly onPendingChanged?: ((pending: boolean) => void) | undefined;
}) {
  const id = useId();
  const pending = useRef(new Set<string>());
  const pendingCallback = useRef(onPendingChanged);
  pendingCallback.current = onPendingChanged;
  useEffect(() => () => { pending.current.clear(); pendingCallback.current?.(false); }, []);
  const inputs = readFriendlyMappings(inputShape, value.mappings);
  function pendingChanged(path: string, active: boolean): void {
    if (active) { pending.current.add(path); } else { pending.current.delete(path); }
    pendingCallback.current?.(pending.current.size > 0);
  }
  function apply(targetPath: string, rawJson: string): string {
    const mappings = setFriendlyMappingConstant(inputShape, value.mappings, targetPath, rawJson);
    if (mappings !== value.mappings) { change({ ...value, mappings }); }
    return mappings.find(mapping => mapping.targetPath === targetPath)!.constantJson!;
  }
  function omit(targetPath: string): void {
    const mappings = removeFriendlyMapping(inputShape, value.mappings, targetPath);
    if (mappings !== value.mappings) { change({ ...value, mappings }); }
    pendingChanged(targetPath, false);
  }
  return <section data-scheduler-job-inputs>
    {value.resourceKind === "constant" ? <label htmlFor={`${id}-work-target`}>Work target<input id={`${id}-work-target`} value={value.resourceValue}
      maxLength={512} disabled={disabled} onChange={event => change({ ...value, resourceValue: event.target.value })} /></label>
      : <div><label>Work target</label><p>Taken from event field <code>{value.resourceValue || "Not selected"}</code>. Change its mapping in Advanced execution.</p></div>}
    <p className="muted">Runs for this Job and work target share the same execution lock. Choose the actual business item or partition; no target is inferred.</p>
    {inputs.fields.map(field => <SchedulerJobInputField key={field.targetPath} field={field} id={`${id}-argument-${encodeURIComponent(field.targetPath)}`}
      disabled={disabled} apply={raw => apply(field.targetPath, raw)} omit={() => omit(field.targetPath)}
      pendingChanged={active => pendingChanged(field.targetPath, active)} />)}
    {inputShape === undefined ? <p className="notice">The Job's invocation contract is unavailable. Existing input mappings are retained.</p>
      : inputs.hasAdditionalFields ? <p className="muted">Additional or complex arguments remain in Advanced execution.</p> : null}
    <details><summary>Advanced execution{inputs.advancedCount === 0 ? "" : ` · ${inputs.advancedCount} advanced mapping${inputs.advancedCount === 1 ? "" : "s"}`}</summary>
      <label htmlFor={`${id}-resource-mapping`}>Resource mapping</label><select id={`${id}-resource-mapping`} disabled={disabled} value={value.resourceKind}
        onChange={event => change({ ...value, resourceKind: event.target.value as "constant" | "field", resourceValue: "" })}>
        <option value="constant">Fixed work target</option><option value="field">Exact string event field</option></select>
      {value.resourceKind !== "field" ? null : <label>Event field JSON pointer<input disabled={disabled} maxLength={1024} value={value.resourceValue}
        onChange={event => change({ ...value, resourceValue: event.target.value })} /></label>}
      {advancedMappings}
      <label><input type="checkbox" checked={value.retry?.enabled === true} disabled={disabled}
        onChange={event => change({ ...value, retry: normalizeSchedulerRetry(event.target.checked, value.retry) })} />Automatic business retry</label>
      <p className="muted">{value.retry?.enabled === true ? `Up to ${value.retry.maximumAttempts} total business attempts, including the first.` : "Off — one business attempt."}
        {" "}Retry requires a known safe noncommit. An unknown outcome needs recovery of the original operation.</p>
      {value.retry?.enabled !== true ? null : <p>Initial delay {value.retry.initialDelayMs} ms; maximum delay {value.retry.maximumDelayMs} ms.</p>}
      {advancedExecution}
    </details>
  </section>;
}

function SchedulerJobInputField({ field, id, disabled, apply, omit, pendingChanged }: {
  readonly field: FriendlySchedulerInput;
  readonly id: string;
  readonly disabled: boolean;
  readonly apply: (rawJson: string) => string;
  readonly omit: () => void;
  readonly pendingChanged: (pending: boolean) => void;
}) {
  const [error, setError] = useState<string>();
  const explicitNull = field.rawJson?.trim() === "null";
  function patch(raw: string): void {
    try { apply(raw); setError(undefined); }
    catch { setError("This value cannot be applied safely. Use its declared type or retain the exact mapping in Advanced execution."); }
  }
  return <section className="configuration-field"><label htmlFor={id}>{field.label}</label>
    {field.state === "advanced" ? <p className="notice">{field.message}</p>
      : field.shape.kind === "number" || field.shape.kind === "integer" ? <SchedulerNumericArgument id={id} label={field.label}
        rawJson={field.rawJson} disabled={disabled || explicitNull} apply={apply} pendingChanged={pendingChanged} />
        : field.shape.kind === "boolean" || field.shape.allowedValues !== undefined ? <select id={id} disabled={disabled}
          value={field.state === "unset" ? "@unset" : explicitNull ? "@null" : field.shape.kind === "boolean" ? field.text : JSON.stringify(field.text)}
          onChange={event => { if (event.target.value === "@unset") { omit(); } else { patch(event.target.value === "@null" ? "null" : event.target.value); } }}>
          <option value="@unset">Choose a value</option>
          {field.shape.kind === "boolean" ? <><option value="true">True</option><option value="false">False</option></>
            : field.shape.allowedValues!.map(option => <option key={option} value={JSON.stringify(option)}>{option}</option>)}
          {field.shape.nullable ? <option value="@null">Explicit null</option> : null}</select>
          : <input id={id} value={explicitNull ? "" : field.text ?? ""} disabled={disabled || explicitNull} maxLength={65536}
            placeholder={field.state === "unset" ? `Enter ${field.label}` : undefined} onChange={event => patch(JSON.stringify(event.target.value))} />}
    <p className="muted">{field.state === "advanced" ? "The original mapping is retained." : explicitNull ? "Explicit null for each run."
      : field.state === "unset" ? "Required invocation argument — not supplied yet." : "Passed to this Job for each run."}</p>
    {field.state === "advanced" ? null : <div className="configuration-field-actions">
      {field.shape.nullable ? <button type="button" disabled={disabled || explicitNull} onClick={() => patch("null")}>Use explicit null</button> : null}
      <button type="button" disabled={disabled || field.state === "unset"} onClick={() => { omit(); setError(undefined); }}>Clear argument</button>
    </div>}
    {error === undefined ? null : <p className="validation" role="alert">{error}</p>}
  </section>;
}

function SchedulerNumericArgument({ id, label, rawJson, disabled, apply, pendingChanged }: {
  readonly id: string;
  readonly label: string;
  readonly rawJson: string | undefined;
  readonly disabled: boolean;
  readonly apply: (rawJson: string) => string;
  readonly pendingChanged: (pending: boolean) => void;
}) {
  const source = rawJson?.trim() === "null" ? "" : rawJson ?? "";
  const [text, setText] = useState(source);
  const [error, setError] = useState<string>();
  const pendingCallback = useRef(pendingChanged);
  pendingCallback.current = pendingChanged;
  useEffect(() => { setText(source); setError(undefined); pendingCallback.current(false); }, [source]);
  useEffect(() => () => pendingCallback.current(false), []);
  return <><div className="configuration-number"><input id={id} type="text" inputMode="decimal" value={text} maxLength={1024} disabled={disabled}
    aria-invalid={error !== undefined} onChange={event => { setText(event.target.value); setError(undefined); pendingChanged(event.target.value !== source); }} />
    <button type="button" disabled={disabled || text === ""} onClick={() => {
      try { setText(apply(text)); setError(undefined); pendingChanged(false); }
      catch { setError("Enter a valid number in the declared numeric type. Its exact digits are retained."); }
    }}>Apply {label}</button></div>{error === undefined ? null : <p className="validation" role="alert">{error}</p>}</>;
}
