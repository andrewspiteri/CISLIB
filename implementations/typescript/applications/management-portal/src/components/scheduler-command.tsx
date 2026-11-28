"use client";

import { useEffect, useRef, useState } from "react";
import type { CommandReceipt } from "../command-receipts.ts";
import type { SchedulerIntent, SchedulerOperationObservation } from "../scheduler-model.ts";
import { mergeSchedulerOperation, schedulerObject, schedulerOperationClean, schedulerOperationResolved } from "../scheduler-model.ts";
import { capturePortalContext, portalContextHeader, portalContextKey } from "../portal-context.ts";
import type { PortalReply } from "../portal-model.ts";
import { ProtectedStateOwner } from "../protected-state.ts";
import { TechnicalDetails } from "./shared";
import { useProtectedPortal } from "./protected-context";
import { useProtectedRegistration } from "./protected-registration";

export function useSchedulerCommand(intent: SchedulerIntent, { deferIdleRegistration = false, active = true }: {
  readonly deferIdleRegistration?: boolean; readonly active?: boolean;
} = {}) {
  const { owner: portal, snapshot: session } = useProtectedPortal();
  const [owner] = useState(() => new ProtectedStateOwner<SchedulerOperationObservation>({ context: session.context, receipts: portal.receipts }));
  const [busy, setBusy] = useState(false), [message, setMessage] = useState<string>(), [, redraw] = useState(0);
  const pending = useRef(false), known = useRef(new Map<string, SchedulerOperationObservation>());
  const identity = JSON.stringify(intent), sessionKey = session.context === undefined ? undefined : portalContextKey(session.context);
  const registration = useProtectedRegistration(owner, { deferIdleRegistration });
  const activeNow = useRef(active);
  activeNow.current = active;
  useEffect(() => { owner.selectTarget(undefined); known.current.clear(); }, [owner, identity, sessionKey]);
  const loaded = portal.receipts.load();
  const receipts = loaded.kind === "ready" ? loaded.receipts.filter(item => item.family === intent.family
    && JSON.stringify(item.target) === JSON.stringify(intent.target)) : [];
  const value = owner.view.snapshot, observation = value !== undefined && sessionKey !== undefined && !session.blocked
    && portalContextKey(value.context) === sessionKey ? value.value : undefined;
  const base = `/api/portal/applications/${intent.target.applicationId}/scheduler/${intent.family === "management.scheduler.task.write"
    ? "tasks" : intent.family === "management.scheduler.trigger.write" ? "triggers" : "runs"}/${schedulerObject(intent)}`;
  async function exchange(receipt: CommandReceipt, path: string, init: RequestInit, signal?: AbortSignal) {
    registration.ensureRegistered();
    const epoch = portal.getSnapshot().epoch;
    const target = { requestKey: path + (init.method === "GET" ? "#lookup" : "#submit"), applicationId: intent.target.applicationId };
    owner.selectTarget(target);
    await owner.request(async ticket => {
      if (ticket.context === undefined) { return { state: "unauthenticated" }; }
      try {
        const response = await fetch(path, { ...init, credentials: "same-origin", cache: "no-store", redirect: "error",
          headers: { ...Object.fromEntries(new Headers(init.headers)), [portalContextHeader]: portalContextKey(ticket.context) },
          signal: signal === undefined ? ticket.signal : AbortSignal.any([signal, ticket.signal]) });
        const reply = await response.json() as PortalReply<SchedulerOperationObservation>;
        if (reply.state === "unauthenticated") { if (portal.getSnapshot().epoch === epoch) { portal.signOut(); } return { state: "unauthenticated" }; }
        if (reply.context !== undefined && !portal.observe(reply.context, epoch, owner).accepted) { return { state: "unavailable" }; }
        const context = capturePortalContext(reply.context);
        if (reply.state !== "ready") {
          if (init.method === "GET" && ["denied", "not-found", "unauthenticated"].includes(reply.state)) { known.current.delete(receipt.key); }
          return { state: reply.state, ...(context === undefined ? {} : { context }) };
        }
        if (context === undefined || reply.value.family !== receipt.family || reply.value.key !== receipt.key
          || JSON.stringify(reply.value.target) !== JSON.stringify(intent.target)) { return { state: "unavailable" }; }
        if (ticket.signal.aborted || owner.view.target?.requestKey !== target.requestKey) { return { state: "unavailable" }; }
        const combined = mergeSchedulerOperation(known.current.get(receipt.key), reply.value);
        known.current.set(receipt.key, combined);
        return { state: "ready", context, value: combined };
      } catch (error) { if (ticket.signal.aborted) { throw error; } return { state: "unavailable" }; }
    });
    redraw(count => count + 1);
    const current = portal.getSnapshot(), result = owner.view.snapshot;
    return current.context !== undefined && !current.blocked && result !== undefined && result.value.key === receipt.key
      && portalContextKey(result.context) === portalContextKey(current.context) ? result.value : undefined;
  }
  async function start(path: string, method: "POST" | "PUT", body: object, precondition?: string) {
    portal.checkExpiry();
    const current = portal.getSnapshot();
    if (!activeNow.current || pending.current || current.context === undefined || current.blocked || current.verification !== undefined) { return undefined; }
    const prior = portal.receipts.load();
    if (prior.kind !== "ready") { setMessage("Original references are unavailable. Nothing was submitted."); return undefined; }
    for (const receipt of prior.receipts.filter(item => item.family === intent.family && JSON.stringify(item.target) === JSON.stringify(intent.target))) {
      if (!schedulerOperationResolved(known.current.get(receipt.key)) || !known.current.get(receipt.key)?.transport.cleanupSucceeded
        || known.current.get(receipt.key)?.original?.attemptCompletion?.cleanupSucceeded === false
        || portal.receipts.forgetExact(receipt).kind !== "forgotten") {
        setMessage("Check the earlier original result before submitting another operation."); return undefined;
      }
      known.current.delete(receipt.key);
    }
    registration.ensureRegistered();
    const prepared = portal.receipts.prepare(intent);
    if (prepared.kind !== "prepared") { setMessage("The original key could not be retained. Nothing was submitted."); return undefined; }
    pending.current = true; setBusy(true); setMessage(undefined);
    try { return await exchange(prepared.receipt, path, { method, body: JSON.stringify(body), headers: {
      "Content-Type": "application/json", "Idempotency-Key": prepared.receipt.key,
      ...(precondition === "*" ? { "If-None-Match": "*" } : precondition === undefined ? {} : { "If-Match": precondition }) } }); }
    finally { pending.current = false; setBusy(false); registration.retireIfEmpty(); }
  }
  async function recover(receipt: CommandReceipt) {
    if (!activeNow.current || pending.current || portal.receipts.recoveryBusy) { return; }
    registration.ensureRegistered();
    pending.current = true; setBusy(true); setMessage(undefined);
    const path = `${base}/operations/${encodeURIComponent(receipt.key)}`;
    try {
      // Changing protected targets cancels the preceding recovery. Select first,
      // so this original-result read cannot cancel its own retained request.
      owner.selectTarget({ requestKey: path + "#lookup", applicationId: intent.target.applicationId });
      const recovered = await portal.receipts.recover(receipt, (_original, signal) => exchange(receipt, path, { method: "GET" }, signal));
      return recovered.kind === "settled" ? recovered.value : undefined;
    }
    finally { pending.current = false; setBusy(false); registration.retireIfEmpty(); }
  }
  function forget(receipt: CommandReceipt) {
    if (!activeNow.current) { return; }
    const fact = known.current.get(receipt.key);
    if (schedulerOperationResolved(fact) && fact?.transport.cleanupSucceeded && fact.original?.attemptCompletion?.cleanupSucceeded !== false) {
      if (portal.receipts.forgetExact(receipt).kind === "forgotten") {
        known.current.delete(receipt.key);
        if (deferIdleRegistration && owner.view.snapshot?.value.key === receipt.key) { owner.selectTarget(undefined); }
        registration.retireIfEmpty(); redraw(count => count + 1);
      }
    }
  }
  return { busy, message, receipts, observation, start, recover, forget };
}
export function SchedulerOriginalResults({ operation, recovered }: { readonly operation: ReturnType<typeof useSchedulerCommand>;
  readonly recovered?: ((value: SchedulerOperationObservation | undefined) => void) | undefined }) {
  const result = operation.observation;
  return <section aria-label="Original Scheduler results">{operation.message === undefined ? null : <p role="status" className="notice">{operation.message}</p>}
    {operation.receipts.map(receipt => <div className="notice" key={receipt.key}><strong>{result?.key === receipt.key
      ? result.disposition === "applied" ? "Original change committed" : result.disposition === "conflict" ? "Current revision changed — reconcile your draft"
        : result.disposition === "rejected" ? "Original change rejected" : result.disposition === "notCommitted" ? "Original change not committed" : "Original result not confirmed"
      : "Original result not confirmed"}</strong>
      {result?.key !== receipt.key ? null : <><p>{result.recoveryUnavailable ? "The earlier original fact is retained; the latest lookup was unavailable." : null}</p>
        <TechnicalDetails fields={[{ label: "Original key", value: receipt.key }, { label: "Decision code", value: result.original?.result?.code ?? result.code },
          { label: "Original completion", value: result.original?.originalCompletion }, { label: "Request cleanup", value: result.transport.cleanupSucceeded ? "Confirmed" : "Unconfirmed" }]} /></>}
      <button type="button" disabled={operation.busy} onClick={() => { void operation.recover(receipt).then(value => recovered?.(value)); }}>Check original result</button>
      {result?.key === receipt.key && schedulerOperationResolved(result) && result.transport.cleanupSucceeded && result.original?.attemptCompletion?.cleanupSucceeded !== false
        ? <button type="button" disabled={operation.busy} onClick={() => operation.forget(receipt)}>Dismiss original result</button> : null}
    </div>)}{result === undefined || !schedulerOperationClean(result) ? null : <p className="muted">{result.family === "management.scheduler.run.write"
      ? "The cancellation request is committed. It does not establish that an already entered callback stopped or cleaned up."
      : "This step is committed. Configuration adoption, Task activation and physical callback settlement remain separate facts."}</p>}
  </section>;
}
