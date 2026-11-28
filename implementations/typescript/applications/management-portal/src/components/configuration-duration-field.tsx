"use client";

import { useEffect, useRef, useState } from "react";
import { configurationDurationText, configurationDurationToken } from "../configuration-form.ts";
import type { ConfigurationField } from "../configuration-draft.ts";

export function ConfigurationDurationField({ id, label, field, unit, disabled, apply, pendingChanged }: {
  readonly id: string; readonly label: string; readonly field: ConfigurationField; readonly unit: string; readonly disabled: boolean;
  readonly apply: (token: string) => boolean; readonly pendingChanged: (pending: boolean) => void;
}) {
  let tokenText = "", supported = true;
  try { tokenText = configurationDurationText(field); } catch { supported = false; }
  const [text, setText] = useState(tokenText), [error, setError] = useState<string>();
  const pending = useRef(pendingChanged);
  pending.current = pendingChanged;
  useEffect(() => { setText(tokenText); setError(undefined); pending.current(false); }, [tokenText]);
  useEffect(() => () => pending.current(false), []);
  if (!supported) { return <p className="notice" role="status">This duration token does not match its registered source type. The exact JSON draft is retained.</p>; }
  return <><div className="configuration-number"><input id={id} type="text" inputMode="decimal" value={text}
    disabled={disabled} maxLength={1024} aria-invalid={error !== undefined} aria-describedby={`${id}-unit`}
    onChange={event => { setText(event.target.value); setError(undefined); pending.current(event.target.value !== tokenText); }} />
    <span id={`${id}-unit`}>{unit}</span><button type="button" disabled={disabled || text === ""} onClick={() => {
      try { if (apply(configurationDurationToken(field.shape.kind, text))) { pending.current(false); } setError(undefined); }
      catch { setError(`Enter a JSON number in ${unit}. Its exact digits and declared source unit are retained.`); }
    }}>Apply {label}</button></div>{error === undefined ? null : <p className="validation" role="alert">{error}</p>}</>;
}
