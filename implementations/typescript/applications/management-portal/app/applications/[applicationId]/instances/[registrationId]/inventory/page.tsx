import { notFound } from "next/navigation";
import { isCursor, isOrderedInteger, isUuid } from "@cislib/management-client";
import { InstanceInventory } from "../../../../../../src/components/instance-inventory";
import { applicationSelection, listContext, parameter, validRouteParameters } from "../../../../../../src/page-input.ts";
import type { PageInput } from "../../../../../../src/page-input.ts";

export default async function InstanceInventoryPage({ params, searchParams }: {
  params: Promise<{ applicationId: string; registrationId: string }>; searchParams: Promise<PageInput>;
}) {
  const path = await params, input = await searchParams;
  const applicationId = applicationSelection(path.applicationId, input), reportSequence = parameter(input, "report"), cursor = parameter(input, "cursor");
  if (applicationId === undefined || !isUuid(path.registrationId) || !validRouteParameters(input, ["applicationId", "report", "cursor"])
    || reportSequence !== undefined && !isOrderedInteger(reportSequence) || cursor !== undefined && !isCursor(cursor)) { notFound(); }
  return <InstanceInventory key={JSON.stringify([applicationId, path.registrationId, reportSequence, cursor])} applicationId={applicationId}
    registrationId={path.registrationId} reportSequence={reportSequence} cursor={cursor} context={listContext(input)} />;
}
