import type { PortalSessionContext } from "./portal-context.ts";
import type { PortalStateHandle } from "./portal-session.ts";

/** Unknown bootstrap context is not an authoritative signout or receipt invalidation. */
export function adoptKnownProtectedContext(owner: Pick<PortalStateHandle, "setContext">, context: PortalSessionContext | undefined): void {
  if (context !== undefined) { owner.setContext(context); }
}
