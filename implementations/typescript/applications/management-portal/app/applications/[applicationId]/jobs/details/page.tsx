import { notFound } from "next/navigation";
import { JobDetail } from "../../../../../src/components/job-detail";
import { applicationSelection, listContext, reportedJobSelection } from "../../../../../src/page-input";
import type { PageInput } from "../../../../../src/page-input";

export default async function JobDetailsPage({ params, searchParams }: {
  params: Promise<{ applicationId: string }>; searchParams: Promise<PageInput>
}) {
  const path = await params, input = await searchParams, applicationId = applicationSelection(path.applicationId, input);
  const target = reportedJobSelection(input);
  if (applicationId === undefined || target === undefined) { notFound(); }
  return <JobDetail key={JSON.stringify([applicationId, target])} applicationId={applicationId} target={target} context={listContext(input)} />;
}
