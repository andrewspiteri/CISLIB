import { notFound } from "next/navigation";
import { isUuid } from "@cislib/management-client";
import { applicationSelection, listContext, parameter, validRouteParameters } from "../../../../src/page-input.ts";
import type { PageInput } from "../../../../src/page-input.ts";
import { ScheduledTasksPage } from "../../../../src/components/scheduler-task-page";
import { SchedulerRunHistory } from "../../../../src/components/scheduler-history";

export default async function ScheduledTaskPage({ params, searchParams }: { params: Promise<{ applicationId: string }>; searchParams: Promise<PageInput> }) {
  const path = await params, input = await searchParams, applicationId = applicationSelection(path.applicationId, input);
  const taskId = parameter(input, "taskId"), create = parameter(input, "create"), view = parameter(input, "view");
  if (applicationId === undefined || !validRouteParameters(input, ["applicationId", "taskId", "create", "view"])
    || taskId !== undefined && !isUuid(taskId) || create !== undefined && create !== "true" || create !== undefined && taskId === undefined
    || view !== undefined && (view !== "history" || taskId === undefined || create !== undefined)) { notFound(); }
  return <ScheduledTasksPage key={JSON.stringify([applicationId, taskId, create, view])} applicationId={applicationId}
    {...(taskId === undefined ? {} : { taskId })} create={create === "true"} context={listContext(input)}
    {...(view !== "history" || taskId === undefined ? {} : { history: <SchedulerRunHistory applicationId={applicationId} taskId={taskId} /> })} />;
}
