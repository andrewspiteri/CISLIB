import { JobDetail } from "../../../../src/components/job-detail";
import { schedulerRoute } from "../../../../src/scheduler-routes.ts";
import { isCursor } from "@cislib/management-client";
import { applicationSelection, listContext, parameter, reportedJobSelection, validRouteParameters } from "../../../../src/page-input";
import { notFound, redirect } from "next/navigation";
import type { PageInput } from "../../../../src/page-input";
export default async function JobPage({ params, searchParams }: { params: Promise<{ applicationId: string }>; searchParams: Promise<PageInput> }) {
  const path = await params, input = await searchParams, applicationId = applicationSelection(path.applicationId, input);
  const fields = ["registration", "report", "scope", "job", "resource", "mode", "cursor", "instanceCursor", "view"] as const;
  if (applicationId === undefined || !validRouteParameters(input, [...fields, "tab"])) { notFound(); }
  const detail = fields.some(name => name !== "cursor" && input[name] !== undefined);
  const cursor = parameter(input, "cursor"), tab = parameter(input, "tab");
  if (!detail) {
    if (tab !== undefined && tab !== "jobs" || cursor !== undefined && !isCursor(cursor)) { notFound(); }
    redirect(schedulerRoute({ applicationId, context: listContext(input) }));
  }
  const target = reportedJobSelection(input);
  if (target === undefined) { notFound(); }
  return <JobDetail key={JSON.stringify([applicationId, target])} applicationId={applicationId} target={target} context={listContext(input)} />;
}
