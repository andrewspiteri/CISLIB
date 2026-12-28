import assert from "node:assert/strict";
import { expect } from "@playwright/test";

/** Native recorded facts. Reported build labels are not an A/B-process execution claim. */
export async function verifySchedulerHistory({ page, pageB, origin, applicationA, history, screenshot, cases }) {
  const base = `${origin}/api/portal/applications/${applicationA}/scheduler`;
  async function read(path, step) {
    const response = await page.request.get(`${base}/${path}`);
    try {
      let reply;
      try { reply = await response.json(); } catch { /* Keep the actual HTTP fact without retaining a response body. */ }
      if (response.status() !== 200 || reply?.state !== "ready") {
        throw Object.assign(new Error("The selected native history read must remain authorized and readable."),
          { schedulerHistoryRead: { step, status: response.status(), state: reply?.state } });
      }
      return reply.value;
    }
    finally { await response.dispose(); }
  }
  const task = await read(`runs?taskId=${history.taskId}`, "task-runs");
  assert.equal(task.items.length, 13);
  const jobQuery = new URLSearchParams({ executionScope: history.job.executionScope, jobId: history.job.definitionId });
  const job = await read(`runs?${jobQuery}`, "job-runs");
  assert.equal(job.items.length, 25); assert.ok(job.nextCursor);
  const jobNext = await read(`runs?${jobQuery}&cursor=${encodeURIComponent(job.nextCursor)}`, "job-runs-next");
  assert.equal(jobNext.items.length, 1); assert.equal(jobNext.nextCursor, undefined);
  const jobIds = [...job.items, ...jobNext.items].map(item => item.runId);
  assert.equal(new Set(jobIds).size, 26);
  for (const run of task.items) { assert.ok(jobIds.includes(run.runId)); }
  const crossed = await page.request.get(`${base}/runs?taskId=${history.taskId}&cursor=${encodeURIComponent(job.nextCursor)}`);
  assert.equal(crossed.status(), 400); await crossed.dispose();
  const attemptPage = await read(`runs/${history.mainRunId}/attempts`, "main-attempts");
  assert.equal(attemptPage.items.length, 10); assert.ok(attemptPage.nextCursor);
  const attemptNext = await read(`runs/${history.mainRunId}/attempts?cursor=${encodeURIComponent(attemptPage.nextCursor)}`, "main-attempts-next");
  assert.equal(attemptNext.items.length, 3); assert.equal(attemptNext.nextCursor, undefined);
  const attempts = [...attemptPage.items, ...attemptNext.items];
  assert.equal(new Set(attempts.map(item => item.attemptId)).size, 13);
  const original = attempts.find(item => item.attemptId === history.originalAttemptId);
  const resolver = attempts.find(item => item.attemptId === history.resolverAttemptId);
  assert.equal(original.number, "12"); assert.equal(original.build.buildId, history.originalBuildId);
  assert.ok(original.enteredAtUtc);
  assert.equal(resolver.number, "13"); assert.equal(resolver.build.buildId, history.resolverBuildId);
  assert.equal(resolver.admissionKind, "terminalReconciliation"); assert.equal(resolver.enteredAtUtc, undefined);
  const detail = await read(`runs/${history.mainRunId}`, "main-run");
  assert.equal(detail.originalEffectProvenance.attemptId, history.originalAttemptId);
  assert.equal(detail.originalEffectProvenance.build.buildId, history.originalBuildId);
  assert.equal(detail.run.attemptCount, "13");
  cases.push("native-task-job-same-logical-runs-independent-attempt-pages-and-cross-scope-cursor-refusal");

  const privateDetail = await read(`runs/${history.privateRunId}`, "private-run");
  const privateAttempts = await read(`runs/${history.privateRunId}/attempts`, "private-attempts");
  assert.equal(privateDetail.capsule, undefined);
  assert.equal(privateDetail.capturedContentAccess, "redacted");
  assert.equal(privateAttempts.items.length, 1);
  assert.equal(privateAttempts.items[0].summaryJson, undefined);
  assert.equal(JSON.stringify([privateDetail, privateAttempts]).includes(history.privateMarker), false);
  const eventPath = `events/${history.triggerApplicationId}/${history.triggerId}/${history.eventId}`;
  const event = await read(eventPath, "source-event");
  assert.equal(event.payloadJson, undefined); assert.equal(event.sourceSettings, undefined);
  assert.equal(JSON.stringify(event).includes("PORTAL_EVENT_PAYLOAD_PRIVATE"), false);
  assert.equal((await read(`${eventPath}/runs`, "source-event-runs")).items.length, 2);
  // The real resource U+FFFD is selectable. Malformed original UTF8 must not alias it.
  const realReplacement = await read(`runs?${jobQuery}&resourceId=%EF%BF%BD`, "replacement-resource");
  assert.equal(realReplacement.items.length, 13);
  const malformed = await page.request.get(`${base}/runs?${jobQuery}&resourceId=%FF`);
  assert.equal(malformed.status(), 400); await malformed.dispose();
  cases.push("native-status-does-not-disclose-restricted-summary-capsule-or-event-payload-and-malformed-selector-cannot-alias-resource");

  await page.goto(`${origin}/applications/${applicationA}/scheduled-tasks?applicationId=${applicationA}&taskId=${history.taskId}&view=history`);
  const list = page.getByRole("region", { name: "Task run history", exact: true });
  await expect(list.locator("[data-run-id]")).toHaveCount(13);
  const stateFilter = list.getByLabel("Run state", { exact: true });
  await stateFilter.selectOption("succeeded");
  await list.getByRole("button", { name: "Apply history filters", exact: true }).click();
  await expect(list.locator("[data-run-id]")).toHaveCount(1);
  await expect(list.locator(`[data-run-id="${history.mainRunId}"]`)).toHaveCount(1);
  await stateFilter.selectOption("");
  await list.getByRole("button", { name: "Apply history filters", exact: true }).click();
  await expect(list.locator("[data-run-id]")).toHaveCount(13);
  const main = list.locator(`[data-run-id="${history.mainRunId}"]`);
  await expect(main).toHaveCount(1);
  const open = main.getByRole("button", { name: "View run", exact: true });
  await open.click();
  let panel = page.getByRole("dialog");
  await expect(panel.getByRole("heading", { name: "Original effect producer", exact: true })).toBeVisible();
  await panel.locator("details.technical-details").filter({ hasText: history.originalBuildId }).first().locator("summary").click();
  await expect(panel.getByText(history.originalBuildId, { exact: true }).first()).toBeVisible();
  const attemptsRegion = panel.getByRole("region", { name: "Run attempts", exact: true });
  await expect(attemptsRegion.locator("[data-attempt-id]")).toHaveCount(10);
  await attemptsRegion.getByRole("button", { name: "Next", exact: true }).click();
  await expect(attemptsRegion.locator("[data-attempt-id]")).toHaveCount(3);
  const resolverRow = attemptsRegion.locator(`[data-attempt-id="${history.resolverAttemptId}"]`);
  await resolverRow.locator("summary").first().click();
  await expect(resolverRow).toContainText(history.resolverBuildId);
  await expect(resolverRow).toContainText("grants no business callback entry");
  await attemptsRegion.getByRole("button", { name: "Previous", exact: true }).click();
  await expect(attemptsRegion.locator("[data-attempt-id]")).toHaveCount(10);
  await screenshot(page, "scheduler-original-producer-and-separate-resolver");
  await panel.getByRole("button", { name: "View source event", exact: true }).click();
  panel = page.getByRole("dialog");
  await expect(panel.getByRole("heading", { name: "Source event details", exact: true })).toBeVisible();
  await expect(panel.getByRole("region", { name: "Source event", exact: true })).toBeVisible();
  await expect(panel.getByText("PORTAL_EVENT_PAYLOAD_PRIVATE", { exact: false })).toHaveCount(0);
  await expect(panel.locator(`[data-run-id="${history.mainRunId}"]`)).toHaveCount(1);
  await panel.locator(`[data-run-id="${history.mainRunId}"]`).getByRole("button", { name: "View run", exact: true }).click();
  await expect(panel.getByRole("heading", { name: "Original effect producer", exact: true })).toBeVisible();
  await page.keyboard.press("Escape"); await expect(open).toBeFocused();
  cases.push("native-task-run-attempts-original-vs-resolver-source-event-and-returned-same-run-with-focus");

  await open.click();
  await page.getByRole("dialog").getByRole("link", { name: "Job history", exact: true }).click();
  const jobs = page.getByRole("region", { name: "Job run history", exact: true });
  await expect(jobs.locator("[data-run-id]")).toHaveCount(25);
  await jobs.getByRole("button", { name: "Next", exact: true }).click();
  await expect(jobs.locator("[data-run-id]")).toHaveCount(1);
  await jobs.getByRole("button", { name: "Previous", exact: true }).click();
  await expect(jobs.locator("[data-run-id]")).toHaveCount(25);
  const directJob = new URL(page.url());
  directJob.searchParams.delete("job");
  for (const path of [directJob.pathname, directJob.pathname + "/"]) {
    const invalid = await page.request.get(`${origin}${path}?${directJob.searchParams}&job=%FF`);
    assert.equal(invalid.status(), 400, "The raw public Job history page rejects malformed UTF8 before redirects or selector normalization.");
    assert.equal((await invalid.json()).state, "invalid"); await invalid.dispose();
  }
  await screenshot(page, "scheduler-independent-job-history-pages");
  await page.goto(`${origin}/applications/${applicationA}/scheduled-tasks?applicationId=${applicationA}&taskId=${history.privateTaskId}&view=history`);
  await page.locator(`[data-run-id="${history.privateRunId}"]`).getByRole("button", { name: "View run", exact: true }).click();
  await expect(page.getByRole("dialog").getByRole("heading", { name: "Attempts", exact: true })).toBeVisible();
  await page.getByRole("dialog").locator("[data-attempt-id] > summary").click();
  await expect(page.getByRole("dialog").getByText(history.privateMarker, { exact: false })).toHaveCount(0);
  await expect(page.getByRole("dialog").getByText("Recorded result summary", { exact: true })).toHaveCount(0);
  await expect(page.getByRole("dialog").getByText("Captured input envelope", { exact: true })).toHaveCount(0);
  await screenshot(page, "scheduler-captured-content-current-grant-denial");
  const hidden = await pageB.request.get(`${base}/runs/${history.mainRunId}`);
  assert.ok([403, 404].includes(hidden.status()));
  assert.equal((await hidden.text()).includes(history.originalBuildId), false); await hidden.dispose();

  // Replace this browser's actual session cookie with the independently authenticated B session.
  // The ordinary focus check must retire the old protected detail, without a success-response stub.
  await page.context().addCookies(await pageB.context().cookies());
  await page.evaluate(() => window.dispatchEvent(new Event("focus")));
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(page.getByText(history.originalBuildId, { exact: false })).toHaveCount(0);
  await expect(page.locator("[data-attempt-id]")).toHaveCount(0);
  cases.push("actual-hidden-target-refusal-and-real-session-switch-retire-protected-history-detail");
  return { mainRunId: history.mainRunId, originalAndResolverSeparated: true, independentPaging: true, capturedContentDenied: true,
    nativeOriginalTransaction: true, reportedBuildLabelsOnly: true };
}
