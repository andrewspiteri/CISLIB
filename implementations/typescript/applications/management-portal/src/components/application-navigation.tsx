"use client";

import Link from "next/link";
import * as Tabs from "@radix-ui/react-tabs";
import { applicationRoute } from "../portal-routes.ts";
import { schedulerRoute } from "../scheduler-routes.ts";
import type { PortalListContext } from "../portal-routes.ts";

export type ApplicationNavigationTab = "instances" | "configuration" | "capabilities" | "scheduled-tasks";

export function ApplicationNavigation({ applicationId, applicationName, context, intercept = false }: {
  readonly applicationId: string; readonly applicationName?: string | undefined;
  readonly context: PortalListContext; readonly intercept?: boolean;
}) {
  return <Tabs.List className="tabs" aria-label="Application details">{([
    ["instances", "Instances"], ["configuration", "Configuration"], ["capabilities", "Capabilities"], ["scheduled-tasks", "Scheduled Tasks"]
  ] as const).map(([name, label]) => <Tabs.Trigger key={name} value={name} asChild onMouseDown={event => {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) { event.preventDefault(); }
  }}><Link href={name === "scheduled-tasks" ? schedulerRoute({ applicationId, applicationName, context })
    : applicationRoute({ applicationId, applicationName, tab: name, context })}
    onClick={event => {
      if (intercept && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey && event.button === 0) { event.preventDefault(); }
    }}>{label}</Link></Tabs.Trigger>)}</Tabs.List>;
}
