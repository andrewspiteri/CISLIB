import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { expect } from "@playwright/test";
import { portalContextHeader, portalContextKey } from "../src/portal-context.ts";
import { schedulerKey, schedulerProviderChoiceKey, schedulerTriggerKey } from "../src/scheduler-model.ts";
import { selectSearchableChoice } from "./native-scheduler-searchable-checks.mjs";

/** Ordinary protected portal, actual native Configuration/adoption/Scheduler owners; no success-response substitute. */
export async function verifySchedulerEditor({ page, pageB, origin, applicationA, applicationB, editor, screenshot, cases }) {
  assert.ok(editor?.triggerId && editor?.job && editor?.alternateJob);
  const base = `${origin}/api/portal/applications/${applicationA}/scheduler`;
  const read = async path => {
    const response = await page.request.get(`${base}/${path}`);
    try { assert.equal(response.status(), 200, await response.text()); const reply = await response.json(); assert.equal(reply.state, "ready"); return reply; }
    finally { await response.dispose(); }
  };
  const nativeHints = (await read("capabilities")).value;
  for (const operationId of ["createSchedulerTask", "createSchedulerTrigger", "previewSchedulerTask"]) {
    assert.ok(nativeHints.some(hint => hint.operationId === operationId && hint.allowed === true),
      `The actual native application capability hint must permit ${operationId}; the browser never overrides it.`);
  }
  const selectionFacts = async () => {
    const facts = {};
    for (const [name, path, matches] of [
      ["triggers", "available-triggers", item => item.applicationId === applicationA && item.triggerId === editor.triggerId],
      ["jobs", "definitions?kind=job", item => schedulerKey(item.key) === schedulerKey(editor.job)]
    ]) {
      const response = await page.request.get(`${base}/${path}`);
      try {
        let reply;
        try { reply = await response.json(); } catch { /* Keep the bounded HTTP fact if the response is unreadable. */ }
        const items = reply?.state === "ready" && Array.isArray(reply.value?.items) ? reply.value.items : undefined;
        facts[name] = { status: response.status(), state: ["ready", "unauthenticated", "denied", "not-found", "invalid", "unavailable"].includes(reply?.state)
          ? reply.state : "unreadable", itemCount: items?.length ?? 0, exactMatch: items?.some(matches) === true };
      } finally { await response.dispose(); }
    }
    return facts;
  };
  const availableSelections = await selectionFacts();
  if (!availableSelections.triggers.exactMatch || !availableSelections.jobs.exactMatch) {
    throw Object.assign(new Error("The actual authorized native selector pages must contain the seeded source and Job."),
      { schedulerSelection: availableSelections });
  }
  const providers = await read("available-trigger-providers");
  assert.equal(providers.value.items.length, 1);
  const originalSource = (await read(`triggers/${editor.triggerId}`)).value;
  assert.equal(schedulerKey(providers.value.items[0].definition.key), schedulerKey(originalSource.definition.provider));
  await page.goto(`${origin}/applications/${applicationA}/scheduled-tasks?applicationId=${applicationA}`);
  await page.getByRole("button", { name: "New Scheduled Task", exact: true }).click();
  await expect(page.getByRole("heading", { name: "New Scheduled Task", exact: true })).toBeVisible();
  const taskId = new URL(page.url()).searchParams.get("taskId");
  assert.match(taskId, /^[0-9a-f-]{36}$/u);
  const name = page.getByLabel("Task name", { exact: true });
  await name.fill("Portal invoice Task");
  const enabled = page.getByLabel("Task enabled", { exact: true });
  await enabled.check();
  const enabledBounds = await enabled.boundingBox();
  assert.ok(enabledBounds !== null && enabledBounds.width < 32 && enabledBounds.height < 32,
    "The actual Task checkbox uses the existing compact native-checkbox presentation.");
  try {
    const triggerType = page.getByRole("combobox", { name: "Trigger type", exact: true });
    const registeredJob = page.getByRole("combobox", { name: "Job", exact: true });
    await expect(page.getByLabel("Source application", { exact: true })).toHaveCount(0);
    await expect(triggerType).toHaveCount(1);
    await selectSearchableChoice(page, "Trigger type", schedulerProviderChoiceKey(providers.value.items[0]));
    await page.getByRole("button", { name: "Use an existing shared schedule", exact: true }).click();
    await selectSearchableChoice(page, "Published trigger", schedulerTriggerKey({ applicationId: applicationA, triggerId: editor.triggerId }), editor.triggerName);
    await expect(registeredJob).toHaveCount(1);
    await selectSearchableChoice(page, "Job", schedulerKey(editor.job));
  } catch (error) {
    error.schedulerSelection = { ...await selectionFacts(),
      triggerControls: await page.getByRole("combobox", { name: "Published trigger", exact: true }).count(),
      jobControls: await page.getByRole("combobox", { name: "Job", exact: true }).count() };
    throw error;
  }
  const triggerTab = page.getByRole("tab", { name: "Trigger", exact: true });
  const jobTab = page.getByRole("tab", { name: "Job", exact: true });
  await expect(page.getByRole("tablist", { name: "Scheduled task configuration", exact: true }).getByRole("tab")).toHaveCount(2);
  await page.getByRole("button", { name: "Use this source’s current settings in Task", exact: true }).click();
  await jobTab.click();
  const jobPanel = page.getByRole("tabpanel", { name: "Job", exact: true });
  const inputMapping = jobPanel.locator("details").filter({ has: page.locator("summary", { hasText: /^Advanced execution/u }) });
  await expect(inputMapping).not.toHaveAttribute("open", "");
  await inputMapping.locator("summary").click();
  await expect(page.getByLabel("Resource mapping", { exact: true })).toHaveValue("constant");
  await jobPanel.getByLabel("Work target", { exact: true }).fill("invoices");
  await page.getByRole("button", { name: "Add input mapping", exact: true }).click();
  await expect(page.getByLabel("Mapping type", { exact: true })).toHaveValue("constant");
  await page.getByLabel("Target JSON pointer", { exact: true }).fill("/InvoiceId");
  const constant = page.getByLabel("Exact constant JSON", { exact: true });
  await expect(constant).toHaveCount(1);
  await expect(constant).toHaveValue("null");
  const constantBounds = await constant.boundingBox();
  assert.ok(constantBounds !== null && constantBounds.width >= 200 && constantBounds.height >= 110,
    "The exact JSON field uses the existing usable Portal textarea presentation.");
  await constant.fill('"PORTAL-EXACT-INVOICE"');
  await expect(jobPanel.getByLabel("Invoice Id", { exact: true })).toHaveValue("PORTAL-EXACT-INVOICE");
  await jobPanel.getByLabel("Deployed settings", { exact: true }).selectOption(editor.baselineReleaseId);
  await jobPanel.getByRole("button", { name: "Use selected deployed settings", exact: true }).click();
  await selectSearchableChoice(page, "Job", schedulerKey(editor.alternateJob));
  const selectedRelease = jobPanel.locator(".technical-field").filter({ has: page.locator("dt", { hasText: /^Selected release$/u }) }).locator("code");
  await expect(selectedRelease).toHaveText("Not reported");
  await selectSearchableChoice(page, "Job", schedulerKey(editor.job));
  await expect(selectedRelease).toHaveText(editor.baselineReleaseId);
  await inputMapping.locator("summary").click();
  await expect(page.getByLabel("Exact constant JSON", { exact: true })).toHaveValue('"PORTAL-EXACT-INVOICE"');
  cases.push("whole-task-two-context-tabs-and-exact-job-version-isolated-drafts");

  // The approved inline source owner replaces the old modal. Its local settings
  // cancellation must still retain the Task and issue no source/configuration write.
  const sourceBeforeCancel = (await read(`triggers/${editor.triggerId}`)).value;
  await triggerTab.click();
  await page.getByRole("button", { name: "Create a new schedule", exact: true }).click();
  const sourcePanel = page.getByRole("tabpanel", { name: "Trigger", exact: true });
  await expect(sourcePanel.getByLabel("Schedule name", { exact: true })).toHaveValue("Portal invoice Task");
  await sourcePanel.getByLabel("Deployed settings", { exact: true }).selectOption(editor.baselineReleaseId);
  await sourcePanel.getByRole("button", { name: "Use selected deployed settings", exact: true }).click();
  await expect(page.getByRole("combobox", { name: "Trigger type", exact: true })).toBeDisabled();
  await sourcePanel.getByRole("button", { name: "Save / Deploy Configuration", exact: true }).click();
  const sourceVersions = sourcePanel.getByRole("region", { name: "Configuration versions", exact: true });
  await sourceVersions.locator(`[data-version-id="${editor.baselineReleaseId}"]`).locator(".version-title").click();
  await sourceVersions.getByRole("button", { name: "Edit as new version", exact: true }).click();
  await sourceVersions.getByLabel("Version note", { exact: true }).fill("Canceled source-local note");
  page.once("dialog", dialog => dialog.accept());
  await sourceVersions.getByRole("button", { name: "Cancel edits", exact: true }).click();
  await sourcePanel.getByRole("button", { name: "Close Configuration versions", exact: true }).click();
  page.once("dialog", dialog => dialog.accept());
  await sourcePanel.getByRole("button", { name: "Use an existing shared schedule", exact: true }).click();
  await selectSearchableChoice(page, "Published trigger", schedulerTriggerKey({ applicationId: applicationA, triggerId: editor.triggerId }), editor.triggerName);
  const sourceAfterCancel = (await read(`triggers/${editor.triggerId}`)).value;
  assert.equal(sourceAfterCancel.revision, sourceBeforeCancel.revision);
  assert.deepEqual(sourceAfterCancel.definition, sourceBeforeCancel.definition);
  assert.equal((await read("available-triggers")).value.items.length, availableSelections.triggers.itemCount,
    "Choosing and canceling inline source settings must not create a configured source.");
  await expect(name).toHaveValue("Portal invoice Task");
  await jobTab.click();
  await expect(jobPanel.getByLabel("Invoice Id", { exact: true })).toHaveValue("PORTAL-EXACT-INVOICE");
  if (!await inputMapping.evaluate(element => element.open)) { await inputMapping.locator("summary").click(); }
  await expect(page.getByLabel("Exact constant JSON", { exact: true })).toHaveValue('"PORTAL-EXACT-INVOICE"');
  cases.push("existing-protected-owner-bound-composes-source-configuration-and-cancel-preserves-whole-task-draft");

  await jobPanel.getByRole("button", { name: "Save / Deploy Configuration", exact: true }).click();
  const versions = jobPanel.getByRole("region", { name: "Configuration versions", exact: true });
  const baseline = versions.locator(`[data-version-id="${editor.baselineReleaseId}"]`);
  await baseline.locator(".version-title").click();
  await versions.getByRole("button", { name: "Edit as new version", exact: true }).click();
  await versions.getByLabel("Version note", { exact: true }).fill("Portal Task settings version");
  await versions.getByRole("button", { name: "Apply Count", exact: true }).click();
  await expect(versions.getByLabel("Version note", { exact: true })).toHaveValue("Portal Task settings version");
  await expect(page.getByRole("combobox", { name: "Job", exact: true })).toBeDisabled();
  await versions.getByLabel("Application JSON", { exact: true }).fill('{"Greeting":"Applied typed Task defaults","Enabled":true,"Count":2}');
  await expect(page.getByRole("button", { name: "Preview task", exact: true })).toBeEnabled();
  await expect(page.getByRole("combobox", { name: "Job", exact: true })).toBeDisabled();
  await versions.getByRole("button", { name: "Save version", exact: true }).click();
  await expect(versions.getByRole("button", { name: "Edit as new version", exact: true })).toBeVisible();
  const saved = versions.locator("[data-version-id]").filter({ hasText: "Portal Task settings version" });
  await expect(saved).toHaveCount(1);
  const releaseId = await saved.getAttribute("data-version-id");
  assert.ok(releaseId && releaseId !== editor.baselineReleaseId);
  const difference = versions.locator("details.configuration-comparison");
  await difference.locator("summary").click();
  await expect(difference).toContainText("Applied typed Task defaults");
  await expect(difference).toContainText("Initial Task defaults");
  await difference.locator("summary").click();
  await saved.getByRole("button", { name: "Deploy", exact: true }).click();
  const deploy = page.getByRole("dialog").filter({ has: page.getByRole("heading", { name: /^Deploy /u }) });
  await deploy.getByLabel("Deployment note", { exact: true }).fill("Apply real Task configuration owner");
  await deploy.getByRole("button", { name: /^Deploy /u }).click();
  await expect(deploy).not.toBeVisible();
  await jobPanel.getByRole("button", { name: "Close Configuration versions", exact: true }).click();
  await jobPanel.getByRole("button", { name: "Refresh Configuration status", exact: true }).click();
  await expect(jobPanel.getByLabel("Deployed settings", { exact: true }).locator(`option[value="${releaseId}"]`)).toHaveCount(1);
  await jobPanel.getByLabel("Deployed settings", { exact: true }).selectOption(releaseId);
  await jobPanel.getByRole("button", { name: "Use selected deployed settings", exact: true }).click();
  await expect(name).toHaveValue("Portal invoice Task");
  await triggerTab.click();
  const triggerPanel = page.getByRole("tabpanel", { name: "Trigger", exact: true });
  await triggerPanel.getByRole("button", { name: "Refresh Configuration status", exact: true }).click();
  await expect(triggerPanel.getByLabel("Deployed settings", { exact: true }).locator(`option[value="${releaseId}"]`)).toHaveCount(1);
  await triggerPanel.getByLabel("Deployed settings", { exact: true }).selectOption(releaseId);
  await triggerPanel.getByRole("button", { name: "Use selected deployed settings", exact: true }).click();
  const sourceManagement = triggerPanel.locator("details").filter({ has: page.locator("summary", { hasText: /^Shared source management$/u }) });
  if (!await sourceManagement.evaluate(element => element.open)) { await sourceManagement.locator("summary").click(); }
  await triggerPanel.getByLabel("Shared source reason", { exact: true }).fill("Select applied native owner settings");
  await triggerPanel.getByRole("button", { name: "Revise shared configured trigger", exact: true }).click();
  await expect.poll(async () => (await read(`triggers/${editor.triggerId}`)).value.definition.configuration.releaseId).toBe(releaseId);
  await expect(triggerPanel.getByText("The shared source change is committed and its exact current revision has been read. Task selection, adoption and activation remain separate.", { exact: true })).toBeVisible();
  const currentSource = (await read(`triggers/${editor.triggerId}`)).value;
  assert.equal(currentSource.definition.configuration.releaseId, releaseId);
  await expect(triggerPanel.getByRole("button", { name: "Use this source’s current settings in Task", exact: true })).toBeEnabled();
  await triggerPanel.getByRole("button", { name: "Use this source’s current settings in Task", exact: true }).click();
  await page.getByLabel("Reason / note", { exact: true }).fill("Create the reviewed complete Task");
  const preview = page.getByRole("button", { name: "Preview task", exact: true });
  let actualPreview;
  try {
    await expect.poll(async () => {
      await expect(preview).toBeEnabled();
      const responsePromise = page.waitForResponse(response => response.url() === `${base}/tasks/preview` && response.request().method() === "POST");
      await preview.click();
      const response = await responsePromise;
      assert.equal(response.status(), 200);
      const reply = await response.json();
      assert.equal(reply.state, "ready");
      const command = response.request().postDataJSON();
      assert.deepEqual(command.definition.triggerConfiguration, currentSource.definition.configuration,
        "The actual native preview must carry the newly confirmed publisher settings selection.");
      actualPreview = { activationState: reply.value.activationState,
        hasCandidateTrigger: command.candidateTriggerPayloadJson !== undefined, hasCandidateJob: command.candidateJobPayloadJson !== undefined,
        issues: reply.value.issues.slice(0, 8).map(issue => ({ path: issue.path, code: issue.code })) };
      await expect(preview).toBeEnabled();
      return reply.value.valid;
    }, { timeout: 30000 }).toBe(true);
  } catch (error) { error.schedulerPreview = actualPreview; throw error; }
  await expect(page.getByText("Native Task validation passed", { exact: true })).toBeVisible();
  await screenshot(page, "scheduler-whole-task-native-preview");
  cases.push("existing-configuration-save-deploy-actual-typed-owner-adoption-and-whole-task-preview");

  let recoveredOriginal;
  let sends = 0;
  const lost = async route => {
    if (route.request().method() !== "POST") { await route.continue(); return; }
    sends++;
    const response = await route.fetch();
    try {
      const reply = await response.json();
      assert.equal(reply.state, "ready"); assert.equal(reply.value.disposition, "applied");
      recoveredOriginal = route.request().headers()["idempotency-key"];
      await route.abort("failed");
    } finally { await response.dispose(); }
  };
  await page.route(`${base}/tasks`, lost);
  await page.getByRole("button", { name: "Save task", exact: true }).click();
  await expect(page.getByText("The Task step is not fully confirmed. Its original key and your draft are retained.", { exact: true })).toBeVisible();
  await page.unroute(`${base}/tasks`, lost);
  await expect(name).toHaveValue("Portal invoice Task");
  const originals = page.getByRole("region", { name: "Original Scheduler results", exact: true }).filter({ has: page.getByRole("button", { name: "Check original result", exact: true }) });
  const [recoveredRead] = await Promise.all([
    page.waitForResponse(response => response.url() === `${base}/tasks/${taskId}/operations/${recoveredOriginal}` && response.request().method() === "GET"),
    originals.last().getByRole("button", { name: "Check original result", exact: true }).click()
  ]);
  assert.equal(recoveredRead.status(), 200);
  const recoveredReply = await recoveredRead.json();
  assert.equal(recoveredReply.state, "ready");
  assert.equal(recoveredReply.value.key, recoveredOriginal);
  assert.equal(recoveredReply.value.disposition, "applied");
  assert.equal(recoveredReply.value.original.result.kind, "taskCreated");
  await expect(originals.last().getByText("Original change committed", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Activate", exact: true })).toBeVisible();
  assert.equal(sends, 1, "Recovery checks the retained original; it never resubmits the Task.");
  assert.equal((await read(`tasks/${taskId}`)).value.desiredRevision, "1");
  await expect(page.getByRole("button", { name: "Activate", exact: true })).toBeDisabled();
  await expect(name).toHaveValue("Portal invoice Task");
  page.once("dialog", dialog => dialog.accept());
  await page.getByRole("button", { name: "Discard local Task edits", exact: true }).click();
  await page.getByRole("button", { name: "Activate", exact: true }).click();
  await expect.poll(async () => (await read(`tasks/${taskId}`)).value.activeRevision).toBe("1");
  await expect(page.getByText("active", { exact: true })).toBeVisible();
  const [manualRead] = await Promise.all([
    page.waitForResponse(response => response.url() === `${base}/tasks/${taskId}/runs` && response.request().method() === "POST"),
    page.getByRole("button", { name: "Run now", exact: true }).click()
  ]);
  let manualReply;
  try {
    manualReply = await manualRead.json();
    assert.equal(manualRead.status(), 200);
    assert.equal(manualReply.state, "ready");
    assert.equal(manualReply.value.disposition, "applied");
    assert.equal(manualReply.value.original.result.kind, "manualRunAdmitted");
  } catch (error) {
    const result = manualReply?.value;
    error.schedulerManual = { status: manualRead.status(), state: manualReply?.state, disposition: result?.disposition,
      nativeStatus: result?.transport?.status, cleanupSucceeded: result?.transport?.cleanupSucceeded,
      originalCompletion: result?.original?.originalCompletion,
      code: result?.original?.result?.code ?? result?.original?.rejection?.code ?? result?.code };
    throw error;
  }
  await expect.poll(async () => (await read(`runs?taskId=${taskId}`)).value.items.length).toBe(1);
  await expect(page.getByText("The manual request was admitted. Run outcome and physical settlement are separate history facts.", { exact: true })).toBeVisible();
  cases.push("lost-task-delivery-original-key-recovery-without-new-write-and-native-manual-admission");

  // Native competing update, not a controlled browser success. The old active capture must survive.
  await jobTab.click();
  if (!await inputMapping.evaluate(element => element.open)) { await inputMapping.locator("summary").click(); }
  await jobPanel.getByLabel("Work target", { exact: true }).fill("invoices-local-draft");
  await expect(page.getByRole("button", { name: "Disable Task", exact: true })).toBeDisabled();
  await expect(name).toHaveValue("Portal invoice Task");
  const observed = await read(`tasks/${taskId}`), task = observed.value;
  const concurrentDefinition = { ...task.definition, name: "Native competing name" };
  const checked = await page.request.post(`${base}/tasks/preview`, { headers: { origin, [portalContextHeader]: portalContextKey(observed.context) },
    data: { commandVersion: 1, taskId, definition: concurrentDefinition } });
  assert.equal(checked.status(), 200); const checkedReply = await checked.json(); await checked.dispose();
  assert.equal(checkedReply.value.valid, true);
  const concurrent = await page.request.put(`${base}/tasks/${taskId}`, { headers: { origin, "if-match": task.eTag,
    "idempotency-key": randomUUID(), [portalContextHeader]: portalContextKey(checkedReply.context) }, data: {
      commandVersion: 1, taskId, definition: concurrentDefinition, reason: "Native competing Task update",
      previewDigest: checkedReply.value.draftDigest, expectedTriggerETag: checkedReply.value.triggerETag } });
  assert.equal(concurrent.status(), 200); assert.equal((await concurrent.json()).value.disposition, "applied"); await concurrent.dispose();
  await page.getByRole("button", { name: "Refresh Task context", exact: true }).click();
  await expect(page.getByText("Another operator changed this Task. Your draft is retained.", { exact: true })).toBeVisible();
  await expect(name).toHaveValue("Portal invoice Task");
  await expect(jobPanel.getByLabel("Work target", { exact: true })).toHaveValue("invoices-local-draft");
  for (const action of ["Activate", "Enable Task", "Disable Task", "Retire Task", "Run now"]) {
    await expect(page.getByRole("button", { name: action, exact: true })).toBeDisabled();
  }
  await page.getByRole("button", { name: "Use current revision as reviewed baseline", exact: true }).click();
  await preview.click();
  await expect(page.getByText("Native Task validation passed", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Save task", exact: true }).click();
  await expect.poll(async () => (await read(`tasks/${taskId}`)).value.desiredRevision).toBe("3");
  await screenshot(page, "scheduler-desired-active-and-originals");
  cases.push("native-concurrent-task-revision-retains-local-draft-and-old-active-capture");
  const hidden = await pageB.request.get(`${origin}/api/portal/applications/${applicationA}/scheduler/tasks/${taskId}`);
  assert.ok([403, 404].includes(hidden.status())); assert.equal((await hidden.text()).includes("Portal invoice Task"), false); await hidden.dispose();
  const hiddenOriginal = await pageB.request.get(`${base}/tasks/${taskId}/operations/${recoveredOriginal}`);
  assert.ok([403, 404].includes(hiddenOriginal.status()));
  const hiddenOriginalBody = await hiddenOriginal.json();
  assert.notEqual(hiddenOriginalBody.state, "ready");
  assert.equal("value" in hiddenOriginalBody, false); await hiddenOriginal.dispose();
  for (const raw of ["jobId=%FF", "executionScope=%ED%A0%80"]) {
    const malformed = await page.request.get(`${base}/runs?${raw}`); assert.equal(malformed.status(), 400); await malformed.dispose();
  }
  cases.push("native-current-grants-cross-application-refusal-and-raw-exact-selector-validation");
  await page.goto(`${origin}/applications/${applicationA}/scheduled-tasks?applicationId=${applicationA}`);
  const taskButton = page.getByRole("button", { name: "Portal invoice Task", exact: true });
  await taskButton.click();
  await expect(page.getByRole("dialog").getByRole("heading", { name: "Portal invoice Task", exact: true })).toBeVisible();
  await page.keyboard.press("Escape"); await expect(taskButton).toBeFocused();
  await taskButton.click();
  await page.context().addCookies(await pageB.context().cookies());
  await page.evaluate(() => window.dispatchEvent(new Event("focus")));
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(page.getByText("Portal invoice Task", { exact: true })).toHaveCount(0);
  cases.push("native-task-panel-escape-focus-and-real-session-switch-retire-selected-task-details");
  return { taskId, recoveredOriginal, releaseId, wholeTask: true, actualConfigurationAdoption: true, originalTaskRecovered: true,
    desiredRevision: "3", activeRevision: "1" };
}
