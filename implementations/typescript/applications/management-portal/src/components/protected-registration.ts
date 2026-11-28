"use client";

import { useCallback, useEffect, useRef } from "react";
import type { ProtectedStateOwner } from "../protected-state.ts";
import { adoptKnownProtectedContext } from "../protected-registration-context.ts";
import { useProtectedPortal } from "./protected-context";

/** Empty optional command/preview owners consume a slot only when their subflow starts. */
export function useProtectedRegistration<T>(owner: ProtectedStateOwner<T>, { deferIdleRegistration = false }: {
  readonly deferIdleRegistration?: boolean;
} = {}) {
  const { owner: portal, snapshot: session } = useProtectedPortal();
  const release = useRef<(() => void) | undefined>(undefined);
  const mounted = useRef(true);
  const deferred = useRef(deferIdleRegistration);
  deferred.current = deferIdleRegistration;
  // An unregistered empty owner still adopts the document's latest nonsecret
  // context before any view inspection or explicit request can use it.
  if (release.current === undefined) { adoptKnownProtectedContext(owner, session.context); }
  const ensureRegistered = useCallback(() => {
    if (!mounted.current) { throw new Error("The protected owner was retired."); }
    if (release.current === undefined) {
      adoptKnownProtectedContext(owner, portal.getSnapshot().context);
      release.current = portal.register(owner);
    }
  }, [portal, owner]);
  const retireIfEmpty = useCallback(() => {
    if ((!deferred.current && mounted.current) || release.current === undefined) { return; }
    const view = owner.view;
    if (view.pendingRequests !== 0 || view.snapshot !== undefined || view.draft !== undefined || view.navigationBlocked) { return; }
    const unregister = release.current;
    release.current = undefined;
    unregister();
  }, [owner]);
  useEffect(() => {
    mounted.current = true;
    if (!deferIdleRegistration) { ensureRegistered(); }
    else { retireIfEmpty(); }
  });
  useEffect(() => () => {
    mounted.current = false;
    owner.selectTarget(undefined);
    owner.cancelRequests();
    // The request's existing finally calls retireIfEmpty after actual drain.
    // Unmount requests cancellation; it does not free an unsettled owner slot.
    retireIfEmpty();
  }, [owner, retireIfEmpty]);
  return { ensureRegistered, retireIfEmpty };
}
