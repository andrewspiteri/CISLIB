import assert from "node:assert/strict";
import { unlink, writeFile } from "node:fs/promises";
import { dirname, resolve } from "node:path";
import { expect } from "@playwright/test";
import { schedulerKey, schedulerOperationClean, schedulerProviderChoiceKey, schedulerTriggerKey } from "../src/scheduler-model.ts";
import { verifySchedulerTaskRefreshKeepsDrafts } from "./native-scheduler-refresh-checks.mjs";
import { selectSearchableChoice, verifySearchableTaskSelectors } from "./native-scheduler-searchable-checks.mjs";

/** One ordinary protected browser, the existing native Calendar owner and real typed CountryData settings adoption. */
export async function verifySchedulerCalendar({ page, pageB, origin, directory, applicationA, calendar, screenshot, cases }) {
  assert.ok(calendar?.sourceApplicationId && calendar.triggerId && calendar.job && calendar.jobSettings && calendar.calendarSettings);
  assert.ok(calendar.foreignTriggerApplicationId && calendar.foreignTriggerId && calendar.foreignTriggerName);
  assert.equal(calendar.foreignSettings?.applicationId, calendar.foreignTriggerApplicationId);
  assert.equal(calendar.foreignTriggerId, calendar.invoiceTriggerId, "The native fixture deliberately publishes the same Trigger UUID from two applications.");
  assert.ok(calendar.adoptionHoldPath && dirname(resolve(calendar.adoptionHoldPath)) === resolve(directory),
    "The optional existing observer hold is one exact file inside this fixture's private directory.");
  const base = `${origin}/api/portal/applications/${applicationA}/scheduler`;
  const sourceBase = `${origin}/api/portal/applications/${calendar.sourceApplicationId}/scheduler`;
  const configuration = (app, id) => `${origin}/api/portal/applications/${app}/configurations/${encodeURIComponent(id)}`;
  const jobBase = configuration(applicationA, calendar.jobSettings.configurationId);
  const calendarBase = configuration(calendar.sourceApplicationId, calendar.calendarConfigurationId);
  const calendarNote = "Weekly 09:00 Malta weekdays", jobNote = "Country cache execution timeout 45 seconds";
  const weekly = { form: "weekly", missedRunPolicy: "skip", localTime: "09:00:00.0000000", timeZoneId: "Europe/Malta", weekdays: [1, 2, 3, 4, 5] };
  let holdInstalled = false;
  let inlineTriggerId;
  const read = async (url, stage) => {
    const response = await page.request.get(url);
    try { assert.equal(response.status(), 200, `The native read must remain authorized: ${new URL(url).pathname}`);
      const reply = await response.json(); assert.equal(reply.state, "ready"); return reply.value; }
    catch (error) {
      if (["foreignSource", "foreignMap"].includes(stage)) { error.schedulerRead = { stage, status: response.status() }; }
      throw error;
    }
    finally { await response.dispose(); }
  };
  const assertAbsentTask = async taskId => {
    const response = await page.request.get(`${base}/tasks/${taskId}`);
    try { assert.equal(response.status(), 404, "Preview and Configuration changes do not create a Task."); }
    finally { await response.dispose(); }
  };
  const triggerTab = page.getByRole("tab", { name: "Trigger", exact: true });
  const jobTab = page.getByRole("tab", { name: "Job", exact: true });
  const triggerPanel = page.getByRole("tabpanel", { name: "Trigger", exact: true });
  const jobPanel = page.getByRole("tabpanel", { name: "Job", exact: true });
  const preview = page.getByRole("button", { name: "Preview task", exact: true });
  const mapping = jobPanel.locator("details").filter({ has: page.locator("summary", { hasText: /^Advanced execution/u }) });
  const providers = (await read(`${base}/available-trigger-providers`)).items;
  const published = (await read(`${base}/available-triggers`)).items;
  async function choosePublished(reference) {
    const source = published.find(item => schedulerTriggerKey(item) === schedulerTriggerKey(reference));
    assert.ok(source, "The actual native available-source page must contain the exact publisher/Trigger identity.");
    const provider = providers.find(item => item.applicationId === source.applicationId
      && schedulerKey(item.definition.key) === schedulerKey(source.definition.provider));
    assert.ok(provider, "The selected source must retain its actual immutable publisher-owned type.");
    await selectSearchableChoice(page, "Trigger type", schedulerProviderChoiceKey(provider), provider.definition.displayName);
    await triggerTab.click();
    if (await page.getByRole("combobox", { name: "Published trigger", exact: true }).count() === 0) {
      await page.getByRole("button", { name: "Use an existing shared schedule", exact: true }).click();
    }
    await selectSearchableChoice(page, "Published trigger", schedulerTriggerKey(reference), source.definition.name);
  }
  async function wholePreview() {
    await expect(preview).toBeEnabled();
    const responsePromise = page.waitForResponse(response => response.url() === `${base}/tasks/preview` && response.request().method() === "POST");
    await preview.click();
    const response = await responsePromise;
    assert.equal(response.status(), 200);
    const reply = await response.json(); assert.equal(reply.state, "ready");
    await expect(preview).toBeEnabled();
    return { value: reply.value, command: response.request().postDataJSON() };
  }
  async function saveVersion(panel, note, url, schemaVersion) {
    const publications = `${origin}/api/portal/configuration/sources/*/publications`;
    let entered = false, failure, releaseResponse, finishResponse, observeResponse, submissions = 0;
    const released = new Promise(resolve => { releaseResponse = resolve; });
    const joined = new Promise(resolve => { finishResponse = resolve; });
    const observed = new Promise(resolve => { observeResponse = resolve; });
    const hold = async route => {
      if (route.request().method() !== "POST" || route.request().postDataJSON()?.reason !== note) { await route.continue(); return; }
      submissions++;
      if (entered) { failure ??= new Error("One settings Save must not submit a second publication while its original response is held."); await route.abort("failed"); return; }
      entered = true;
      let response;
      try {
        response = await route.fetch({ timeout: 15000 });
        const reply = await response.json();
        assert.equal(response.status(), 200); assert.equal(reply.state, "ready");
        assert.equal(reply.value.disposition, "applied"); assert.equal(reply.value.originalCompletion, "committed");
        observeResponse(reply.value.key);
        await released;
        await route.fulfill({ response });
      } catch (error) { failure ??= error; observeResponse(undefined); try { await route.abort("failed"); } catch { /* Preserve the callback failure. */ } }
      finally { try { if (response !== undefined) { await response.dispose(); } } catch (error) { failure ??= error; } finally { finishResponse(); } }
    };
    await page.route(publications, hold);
    let timer;
    try {
      await panel.locator(".configuration-version-editor").getByRole("button", { name: "Save version", exact: true }).click();
      const key = await Promise.race([observed, new Promise(resolve => { timer = setTimeout(() => resolve(undefined), 15000); })]);
      assert.ok(key, "Hold only delivery of the actual committed native publication response.");
      await expect(triggerTab).toBeDisabled(); await expect(jobTab).toBeDisabled();
      await expect(page.getByRole("button", { name: "Save task", exact: true })).toBeDisabled();
      assert.equal(submissions, 1);
    } finally {
      clearTimeout(timer); releaseResponse();
      if (entered) { await joined; }
      await page.unroute(publications, hold);
    }
    if (failure !== undefined) { throw failure; }
    let saved;
    await expect.poll(async () => { saved = (await read(`${url}/releases?schemaVersion=${schemaVersion}&pageSize=100`)).items.find(item => item.reason === note); return saved?.releaseId; },
      { timeout: 30000 }).toBeTruthy();
    await expect(panel.getByRole("button", { name: "Save / Deploy Configuration", exact: true })).toBeEnabled();
    assert.equal(submissions, 1, "Releasing the held original response continues the same Save without another publication.");
    return saved.releaseId;
  }
  async function deployVersion(panel, releaseId, note) {
    await panel.getByRole("button", { name: "Save / Deploy Configuration", exact: true }).click();
    const versions = panel.getByRole("region", { name: "Configuration versions", exact: true });
    const row = versions.locator(`[data-version-id="${releaseId}"]`);
    await expect(row).toBeVisible();
    await row.getByRole("button", { name: "Deploy", exact: true }).click();
    const dialog = page.getByRole("dialog").filter({ has: page.getByRole("heading", { name: /^Deploy /u }) });
    await dialog.getByLabel("Deployment note", { exact: true }).fill(note);
    await dialog.getByRole("button", { name: /^Deploy /u }).click();
    await expect(dialog).not.toBeVisible();
    await panel.getByRole("button", { name: "Close Configuration versions", exact: true }).click();
    await panel.getByRole("button", { name: "Refresh Configuration status", exact: true }).click();
    await expect(panel.getByLabel("Deployed settings", { exact: true }).locator(`option[value="${releaseId}"]`)).toHaveCount(1);
  }
  async function selectDeployed(panel, releaseId) {
    await panel.getByLabel("Deployed settings", { exact: true }).selectOption(releaseId);
    await panel.getByRole("button", { name: "Use selected deployed settings", exact: true }).click();
  }
  function assertWeekly(value) {
    for (const [name, expected] of Object.entries(weekly)) { assert.deepEqual(value[name], expected, `The candidate preserves ${name}.`); }
  }
  async function verifyForeignTask(jobReleaseId) {
    const foreignBase = `${origin}/api/portal/applications/${calendar.foreignTriggerApplicationId}/scheduler`;
    const sourceBefore = await read(`${foreignBase}/triggers/${calendar.foreignTriggerId}`, "foreignSource");
    assert.deepEqual(sourceBefore.definition.configuration, calendar.foreignSettings);
    const foreignMap = await read(`${configuration(calendar.foreignTriggerApplicationId, calendar.foreignSettings.configurationId)}/assignments?schemaVersion=${calendar.foreignSettings.schemaVersion}`, "foreignMap");
    assert.equal(foreignMap.applicationId, calendar.foreignTriggerApplicationId);
    assert.equal(foreignMap.defaultReleaseId, calendar.foreignSettings.releaseId);
    assert.equal(foreignMap.generation, calendar.foreignSettings.assignmentGeneration);
    await page.goto(`${origin}/applications/${applicationA}/scheduled-tasks?applicationId=${applicationA}`);
    await page.getByRole("button", { name: "New Scheduled Task", exact: true }).click();
    const foreignTaskId = new URL(page.url()).searchParams.get("taskId");
    assert.match(foreignTaskId, /^[0-9a-f-]{36}$/u);
    await page.getByLabel("Task name", { exact: true }).fill("Catalogue event cache refresh");
    await page.getByLabel("Task enabled", { exact: true }).check();
    await choosePublished({ applicationId: calendar.foreignTriggerApplicationId, triggerId: calendar.foreignTriggerId });
    await selectSearchableChoice(page, "Job", schedulerKey(calendar.job));
    await expect(triggerPanel.getByRole("combobox", { name: "Published trigger", exact: true })).toHaveValue(calendar.foreignTriggerName);
    await expect(triggerPanel.getByRole("heading", { name: "Trigger settings", exact: true })).toBeVisible();
    await expect(triggerPanel.getByLabel("Deployed settings", { exact: true }).locator(`option[value="${calendar.foreignSettings.releaseId}"]`)).toHaveCount(1);
    await expect(triggerPanel.getByRole("group", { name: "Schedule", exact: true })).toHaveCount(0);
    await triggerPanel.getByRole("button", { name: "Use this source’s current settings in Task", exact: true }).click();
    await jobTab.click();
    await selectDeployed(jobPanel, jobReleaseId);
    await expect(jobPanel.getByLabel("Execution timeout", { exact: true })).toHaveValue("45");
    await mapping.locator("summary").click();
    await jobPanel.getByLabel("Work target", { exact: true }).fill(calendar.resourceId);
    await mapping.getByRole("button", { name: "Add input mapping", exact: true }).click();
    await mapping.getByLabel("Target JSON pointer", { exact: true }).fill("/Reason");
    await mapping.getByLabel("Mapping type", { exact: true }).selectOption("field");
    await mapping.getByLabel("Event field JSON pointer", { exact: true }).fill("/Reason");
    await page.getByLabel("Reason / note", { exact: true }).fill("Consume the separately published catalogue event without changing its owner");
    let checked;
    await expect.poll(async () => { checked = await wholePreview(); return checked.value.valid; }, { timeout: 30000 }).toBe(true);
    assert.equal(checked.command.definition.trigger.applicationId, calendar.foreignTriggerApplicationId);
    assert.equal(checked.command.definition.trigger.triggerId, calendar.foreignTriggerId);
    assert.deepEqual(checked.command.definition.triggerConfiguration, calendar.foreignSettings);
    assert.equal(checked.command.definition.job.ownerApplication, calendar.job.ownerApplication);
    assert.equal(checked.command.definition.jobConfiguration.releaseId, jobReleaseId);
    assert.deepEqual(checked.command.definition.inputMappings, [{ targetPath: "/Reason", kind: "field", sourcePath: "/Reason" }]);
    await assertAbsentTask(foreignTaskId);
    await expect(page.getByText("Native Task validation passed", { exact: true })).toBeVisible();
    const [savedResponse] = await Promise.all([
      page.waitForResponse(response => response.url() === `${base}/tasks` && response.request().method() === "POST"),
      page.getByRole("button", { name: "Save task", exact: true }).click()
    ]);
    assert.equal(savedResponse.status(), 200);
    const savedReply = await savedResponse.json();
    assert.equal(savedReply.state, "ready");
    assert.equal(schedulerOperationClean(savedReply.value), true, "The actual desired Save must be applied with known committed original and settled transport.");
    await expect.poll(async () => (await read(`${base}/tasks/${foreignTaskId}`)).desiredRevision).toBe("1");
    const desired = await read(`${base}/tasks/${foreignTaskId}`);
    assert.equal(desired.activeRevision, undefined, "Saving a consumer Task does not activate it or edit the publisher.");
    await expect(page.getByRole("button", { name: "Activate", exact: true })).toBeEnabled();
    const [activatedResponse] = await Promise.all([
      page.waitForResponse(response => response.url() === `${base}/tasks/${foreignTaskId}/state` && response.request().method() === "POST"),
      page.getByRole("button", { name: "Activate", exact: true }).click()
    ]);
    assert.equal(activatedResponse.status(), 200);
    const activatedReply = await activatedResponse.json();
    assert.equal(activatedReply.state, "ready");
    assert.equal(schedulerOperationClean(activatedReply.value), true, "The separate activation must be applied with known committed original and settled transport.");
    await expect.poll(async () => (await read(`${base}/tasks/${foreignTaskId}`)).activeRevision).toBe("1");
    const active = await read(`${base}/tasks/${foreignTaskId}`);
    assert.deepEqual(active.activeSnapshot.definition.trigger, { applicationId: calendar.foreignTriggerApplicationId, triggerId: calendar.foreignTriggerId });
    assert.deepEqual(active.activeSnapshot.definition.triggerConfiguration, calendar.foreignSettings);
    assert.equal(active.activeSnapshot.definition.jobConfiguration.releaseId, jobReleaseId);
    assert.equal((await read(`${base}/runs?taskId=${foreignTaskId}`)).items.length, 0);
    const sourceAfter = await read(`${foreignBase}/triggers/${calendar.foreignTriggerId}`);
    assert.equal(sourceAfter.eTag, sourceBefore.eTag); assert.equal(sourceAfter.revision, sourceBefore.revision);
    assert.deepEqual(sourceAfter.definition, sourceBefore.definition);
    await screenshot(page, "scheduler-consumer-task-keeps-foreign-publisher-and-current-job-settings");
    cases.push("native-consumer-task-selects-ordinary-foreign-publisher-with-current-job-settings-and-no-source-or-event-effects");
    return foreignTaskId;
  }
  const jobMapBefore = await read(`${jobBase}/assignments?schemaVersion=${calendar.jobSettings.schemaVersion}`);
  const calendarMapBefore = await read(`${calendarBase}/assignments?schemaVersion=${calendar.calendarSchemaVersion}`);
  try {
    await page.goto(`${origin}/applications/${applicationA}/scheduled-tasks?applicationId=${applicationA}`);
    await page.getByRole("button", { name: "New Scheduled Task", exact: true }).click();
    const taskId = new URL(page.url()).searchParams.get("taskId");
    assert.match(taskId, /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/u);
    const originalCalendar = published.find(item => item.applicationId === calendar.sourceApplicationId && item.triggerId === calendar.triggerId);
    assert.ok(originalCalendar);
    const calendarType = providers.find(item => item.applicationId === calendar.sourceApplicationId
      && schedulerKey(item.definition.key) === schedulerKey(originalCalendar.definition.provider));
    assert.ok(calendarType);
    await verifySearchableTaskSelectors({ page, origin, applicationId: applicationA,
      triggerType: { key: schedulerProviderChoiceKey(calendarType), query: calendarType.definition.displayName }, job: { key: schedulerKey(calendar.job) },
      settingsReady: { label: "Execution timeout", value: "30" },
      readControl: { url: `${base}/available-trigger-providers**`, refreshLabel: "Refresh Task context" }, cases, screenshot });
    await triggerTab.click();
    await page.getByLabel("Task name", { exact: true }).fill(calendar.taskName);
    await page.getByLabel("Task enabled", { exact: true }).check();
    await expect(page.getByRole("tablist", { name: "Scheduled task configuration", exact: true }).getByRole("tab")).toHaveCount(2);
    await expect(triggerTab).toHaveAttribute("aria-selected", "true");

    // A type is only local authoring state. The existing publisher-owned source
    // becomes real only through this explicit native Save, independently of Task Save.
    await selectSearchableChoice(page, "Trigger type", schedulerProviderChoiceKey(calendarType), calendarType.definition.displayName);
    await selectSearchableChoice(page, "Job", schedulerKey(calendar.job));
    await expect(triggerPanel.getByLabel("Schedule name", { exact: true })).toHaveValue(calendar.taskName);
    await assertAbsentTask(taskId);
    await jobTab.click();
    await jobPanel.getByLabel("Work target", { exact: true }).fill(calendar.resourceId);
    await jobPanel.getByLabel("Reason", { exact: true }).fill("Keep this Job argument while saving its schedule");
    await selectDeployed(jobPanel, calendar.jobSettings.releaseId);
    await triggerTab.click();
    await selectDeployed(triggerPanel, calendar.calendarSettings.releaseId);
    const [savedSchedule] = await Promise.all([
      page.waitForResponse(response => response.url() === `${sourceBase}/triggers` && response.request().method() === "POST"),
      triggerPanel.getByRole("button", { name: "Save schedule", exact: true }).click()
    ]);
    assert.equal(savedSchedule.status(), 200);
    const scheduleCommand = savedSchedule.request().postDataJSON();
    assert.match(scheduleCommand.triggerId, /^[0-9a-f-]{36}$/u);
    inlineTriggerId = scheduleCommand.triggerId;
    assert.notEqual(scheduleCommand.triggerId, calendar.triggerId);
    assert.equal(scheduleCommand.definition.enabled, true);
    assert.equal(scheduleCommand.definition.name, calendar.taskName);
    assert.deepEqual(scheduleCommand.definition.provider, originalCalendar.definition.provider);
    assert.deepEqual(scheduleCommand.definition.configuration, calendar.calendarSettings);
    assert.ok(savedSchedule.request().headers()["idempotency-key"]);
    const scheduleReply = await savedSchedule.json();
    assert.equal(scheduleReply.state, "ready");
    assert.equal(schedulerOperationClean(scheduleReply.value), true);
    assert.equal(scheduleReply.value.original.result.kind, "triggerCreated");
    const savedSource = await read(`${sourceBase}/triggers/${scheduleCommand.triggerId}`);
    assert.equal(savedSource.applicationId, calendar.sourceApplicationId);
    assert.equal(savedSource.triggerId, scheduleCommand.triggerId);
    assert.equal(savedSource.revision, "1");
    assert.deepEqual(savedSource.definition, scheduleCommand.definition);
    assert.ok(["enabled", "pending"].includes(savedSource.state), "The actual native owner decides enablement and adoption state.");
    await assertAbsentTask(taskId);
    assert.equal((await read(`${base}/runs?taskId=${taskId}`)).items.length, 0);
    await expect(page.getByLabel("Task name", { exact: true })).toHaveValue(calendar.taskName);
    await expect(page.getByLabel("Task enabled", { exact: true })).toBeChecked();
    await expect(page.getByRole("combobox", { name: "Job", exact: true })).toHaveValue(calendar.jobName);
    await jobTab.click();
    await expect(jobPanel.getByLabel("Work target", { exact: true })).toHaveValue(calendar.resourceId);
    await expect(jobPanel.getByLabel("Reason", { exact: true })).toHaveValue("Keep this Job argument while saving its schedule");
    await expect(jobPanel.locator(".technical-field").filter({ has: page.locator("dt", { hasText: /^Selected release$/u }) }).locator("code"))
      .toHaveText(calendar.jobSettings.releaseId);
    await screenshot(page, "scheduler-inline-type-save-retains-job-arguments-and-real-publisher-source");
    cases.push("native-type-selection-is-local-and-explicit-inline-schedule-save-keeps-publisher-identity-and-job-arguments-without-task-effects");
    await triggerTab.click();

    // Both source choices are real catalog entries. Selecting an invoice source
    // cannot manufacture a Calendar, and selecting the Calendar clears that scope.
    const source = page.getByRole("combobox", { name: "Trigger type", exact: true });
    await expect(page.getByLabel("Source application", { exact: true })).toHaveCount(0);
    const localKey = schedulerTriggerKey({ applicationId: calendar.invoiceTriggerApplicationId, triggerId: calendar.invoiceTriggerId });
    const foreignKey = schedulerTriggerKey({ applicationId: calendar.foreignTriggerApplicationId, triggerId: calendar.foreignTriggerId });
    assert.notEqual(localKey, foreignKey);
    const applications = await read(`${origin}/api/portal/applications?environment=Development`);
    assert.equal(applications.nextCursor, undefined);
    assert.equal(applications.items.some(item => item.applicationId === calendar.foreignTriggerApplicationId), false,
      "Published source discovery remains independent of publisher application-list visibility.");
    assert.equal(published.filter(item => [localKey, foreignKey].includes(schedulerTriggerKey(item))).length, 2,
      "Duplicate Trigger UUIDs from different publishers remain separate native choices.");
    await choosePublished({ applicationId: calendar.invoiceTriggerApplicationId, triggerId: calendar.invoiceTriggerId });
    await expect(page.getByRole("combobox", { name: "Published trigger", exact: true })).toHaveValue(calendar.invoiceTriggerName);
    await expect(triggerPanel.getByRole("group", { name: "Schedule", exact: true })).toHaveCount(0);
    await choosePublished({ applicationId: calendar.foreignTriggerApplicationId, triggerId: calendar.foreignTriggerId });
    await expect(page.getByRole("combobox", { name: "Published trigger", exact: true })).toHaveValue(calendar.foreignTriggerName);
    await expect(triggerPanel.getByRole("heading", { name: "Trigger settings", exact: true })).toBeVisible();
    await expect(triggerPanel.getByRole("group", { name: "Schedule", exact: true })).toHaveCount(0);
    await choosePublished({ applicationId: calendar.sourceApplicationId, triggerId: calendar.triggerId });
    await selectSearchableChoice(page, "Job", schedulerKey(calendar.job));
    await triggerPanel.getByRole("button", { name: "Use this source’s current settings in Task", exact: true }).click();
    const schedule = triggerPanel.getByRole("group", { name: "Schedule", exact: true });
    await expect(schedule.getByLabel("Schedule type", { exact: true })).toHaveValue("daily");
    await expect(schedule.getByLabel("Local execution time", { exact: true })).toHaveValue("09:00:00.0000000");
    await expect(triggerPanel.locator(".configuration-version-editor details").filter({ has: page.locator("summary", { hasText: /^Exact source JSON$/u }) })).toHaveJSProperty("open", false);
    await jobTab.click();
    await expect(jobPanel.getByLabel("Execution timeout", { exact: true })).toHaveValue("30");
    await expect(jobPanel.getByText("seconds", { exact: true })).toBeVisible();
    await expect(jobPanel.getByText(/One through 300 seconds/u)).toBeVisible();
    await selectDeployed(jobPanel, calendar.jobSettings.releaseId);
    await expect(mapping).toHaveJSProperty("open", false);
    await jobPanel.getByLabel("Work target", { exact: true }).fill(calendar.resourceId);
    await expect(jobPanel.getByLabel("Reason", { exact: true })).toHaveValue("");
    const missing = await wholePreview();
    assert.ok(missing.value.issues.some(issue => /input|mapper|mapping/iu.test(issue.code)), "The actual native required-input check must reject the missing Reason mapping.");
    await expect(mapping).toHaveJSProperty("open", false);
    await expect(page.getByText(/input mapping issue.*Open the Job tab/u)).toBeVisible();
    await jobPanel.getByLabel("Reason", { exact: true }).fill("Scheduled morning cache refresh");
    await expect(mapping).toHaveJSProperty("open", false);
    await mapping.locator("summary").click();
    const retry = mapping.getByLabel("Automatic business retry", { exact: true });
    await retry.check();
    await expect(mapping.getByText(/Up to 3 total business attempts, including the first/u)).toBeVisible();
    await retry.uncheck();
    await expect(mapping.getByText(/Off — one business attempt/u)).toBeVisible();
    await mapping.locator("summary").click();
    cases.push("native-calendar-default-trigger-tab-and-direct-registered-job-duration-form", "native-collapsed-input-mapping-keeps-native-validation-issues-visible");

    await triggerTab.click();
    await schedule.getByLabel("Schedule type", { exact: true }).selectOption("weekly");
    await schedule.getByLabel("Local execution time", { exact: true }).fill("09:00");
    await schedule.getByRole("button", { name: "Apply local time", exact: true }).click();
    await selectSearchableChoice(page, "Time zone", "Europe/Malta", "Malta");
    for (const day of ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday"]) { await schedule.getByLabel(day, { exact: true }).check(); }
    for (const day of ["Saturday", "Sunday"]) { await expect(schedule.getByLabel(day, { exact: true })).not.toBeChecked(); }
    await schedule.getByLabel("Missed-event policy", { exact: true }).selectOption("skip");
    await triggerPanel.getByLabel("Version note", { exact: true }).fill(calendarNote);
    const retainedTime = await schedule.getByLabel("Local execution time", { exact: true }).elementHandle();
    const localCalendarResponse = page.waitForResponse(response => response.url() === `${sourceBase}/calendar/preview` && response.request().method() === "POST");
    await schedule.getByRole("button", { name: "Preview calendar occurrences", exact: true }).click();
    const localResponse = await localCalendarResponse;
    assert.equal(localResponse.status(), 200); assertWeekly(localResponse.request().postDataJSON().calendar);
    const localReply = await localResponse.json(); assert.equal(localReply.state, "ready"); assert.equal(localReply.value.valid, true);
    assert.equal(localReply.value.nextOccurrencesUtc.length, 5);
    await expect(schedule.getByRole("region", { name: "Calendar occurrence preview", exact: true })).toContainText("Europe/Malta");
    for (const instant of localReply.value.nextOccurrencesUtc) {
      const parts = new Intl.DateTimeFormat("en-GB", { weekday: "short", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23", timeZone: "Europe/Malta" }).formatToParts(new Date(instant));
      assert.ok(["Mon", "Tue", "Wed", "Thu", "Fri"].includes(parts.find(part => part.type === "weekday").value));
      assert.equal(parts.find(part => part.type === "hour").value, "09"); assert.equal(parts.find(part => part.type === "minute").value, "00");
    }
    await jobTab.click();
    const timeout = jobPanel.getByLabel("Execution timeout", { exact: true });
    await timeout.fill("45");
    await jobPanel.getByLabel("Version note", { exact: true }).fill(jobNote);
    await expect(preview).toBeDisabled();
    const refresh = await verifySchedulerTaskRefreshKeepsDrafts({ page, origin, applicationId: applicationA,
      expectedTaskName: calendar.taskName, expectedConfigurationNote: jobNote, screenshot, cases });
    await expect(timeout).toHaveValue("45");
    await jobPanel.getByRole("button", { name: "Apply Execution timeout", exact: true }).click();
    await expect(source).toBeDisabled(); await expect(page.getByRole("combobox", { name: "Job", exact: true })).toBeDisabled();
    await triggerTab.click();
    assert.equal(await retainedTime.evaluate(node => node.isConnected), true, "The same private Calendar form remains mounted across Job tab edits and parent refresh.");
    await retainedTime.dispose();
    await expect(schedule.getByLabel("Schedule type", { exact: true })).toHaveValue("weekly");
    await expect(triggerPanel.getByLabel("Version note", { exact: true })).toHaveValue(calendarNote);
    const candidateEffects = [];
    const observeCandidate = request => { if (new URL(request.url()).origin === origin && request.headers()["idempotency-key"] !== undefined) { candidateEffects.push(request.method()); } };
    page.on("request", observeCandidate);
    let candidate;
    try { candidate = await wholePreview(); }
    finally { page.off("request", observeCandidate); }
    assert.equal(candidate.value.valid, true); assert.equal(candidate.value.activationState, "candidatePending");
    assertWeekly(JSON.parse(candidate.command.candidateTriggerPayloadJson).calendar);
    assert.deepEqual(JSON.parse(candidate.command.candidateJobPayloadJson), { ExecutionTimeoutSeconds: 45 });
    assert.deepEqual(candidate.command.definition.inputMappings,
      [{ targetPath: "/Reason", kind: "constant", constantJson: '"Scheduled morning cache refresh"' }]);
    assert.deepEqual(candidate.command.definition.retry,
      { enabled: false, maximumAttempts: 1, initialDelayMs: "5000", maximumDelayMs: "60000" },
      "Turning Automatic retry off must send the valid native one-attempt None policy.");
    assert.deepEqual(candidateEffects, [], "Candidate preview submits no original Configuration, Task, event or run mutation.");
    await expect(page.getByText(/Preview includes unpublished local Configuration/u)).toBeVisible();
    await expect(page.getByRole("button", { name: "Save task", exact: true })).toBeDisabled();
    await expect(page.getByText("Upcoming occurrences · Europe/Malta", { exact: true })).toBeVisible();
    await assertAbsentTask(taskId);
    assert.deepEqual(await read(`${jobBase}/assignments?schemaVersion=${calendar.jobSettings.schemaVersion}`), jobMapBefore);
    assert.deepEqual(await read(`${calendarBase}/assignments?schemaVersion=${calendar.calendarSchemaVersion}`), calendarMapBefore);
    assert.equal((await read(`${sourceBase}/triggers/${calendar.triggerId}`)).definition.configuration.releaseId, calendar.calendarSettings.releaseId);
    await screenshot(page, "scheduler-weekly-private-candidate-calendar-and-whole-task-preview");
    cases.push("native-weekly-weekdays-0900-malta-controls-without-json-editing", "native-two-mounted-contextual-form-drafts-and-exact-candidate-preview-without-effects");

    const calendarReleaseId = await saveVersion(triggerPanel, calendarNote, calendarBase, calendar.calendarSchemaVersion);
    assert.notEqual(calendarReleaseId, calendar.calendarSettings.releaseId);
    assert.deepEqual(await read(`${calendarBase}/assignments?schemaVersion=${calendar.calendarSchemaVersion}`), calendarMapBefore, "Saving a Calendar version does not deploy it.");
    await deployVersion(triggerPanel, calendarReleaseId, "Deploy the reviewed Weekly calendar version");
    assert.equal((await read(`${calendarBase}/assignments?schemaVersion=${calendar.calendarSchemaVersion}`)).defaultReleaseId, calendarReleaseId);
    assert.equal((await read(`${sourceBase}/triggers/${calendar.triggerId}`)).definition.configuration.releaseId, calendar.calendarSettings.releaseId,
      "Configuration deployment alone does not rewrite the shared configured source.");
    await selectDeployed(triggerPanel, calendarReleaseId);
    const sourceManagement = triggerPanel.locator("details").filter({ has: page.locator("summary", { hasText: /^Shared source management$/u }) });
    // The other tab still owns a local settings draft. Finish both settings
    // owners before the Task context can obtain a fresh source revision.
    await expect(triggerPanel.getByLabel("Shared source reason", { exact: true })).toBeDisabled();
    await jobTab.click();
    await expect(timeout).toHaveValue("45"); await expect(jobPanel.getByLabel("Version note", { exact: true })).toHaveValue(jobNote);
    const jobReleaseId = await saveVersion(jobPanel, jobNote, jobBase, calendar.jobSettings.schemaVersion);
    assert.deepEqual(await read(`${jobBase}/assignments?schemaVersion=${calendar.jobSettings.schemaVersion}`), jobMapBefore, "Saving Job settings does not deploy them.");
    // The direct clean form must acknowledge only the completed Save's clean
    // originals, just like ordinary Edit as new version, so another edit works.
    await expect(timeout).toHaveValue("45");
    await timeout.fill("46");
    await jobPanel.getByRole("button", { name: "Apply Execution timeout", exact: true }).click();
    await jobPanel.getByLabel("Version note", { exact: true }).fill("Second direct settings edit, deliberately discarded");
    await expect(jobPanel.getByRole("button", { name: "Save version", exact: true })).toBeEnabled();
    await timeout.fill("45");
    await jobPanel.getByRole("button", { name: "Apply Execution timeout", exact: true }).click();
    page.once("dialog", dialog => dialog.accept());
    await jobPanel.getByRole("button", { name: "Cancel edits", exact: true }).click();
    await expect(timeout).toHaveValue("45");
    await expect(jobPanel.getByRole("button", { name: "Save / Deploy Configuration", exact: true })).toBeEnabled();
    cases.push("native-clean-direct-settings-form-admits-a-second-edit-after-completed-save");
    await writeFile(calendar.adoptionHoldPath, "WORK-211 observes actual pending adoption before releasing the existing typed observer.\n", { flag: "wx", mode: 0o600 });
    holdInstalled = true;
    await deployVersion(jobPanel, jobReleaseId, "Deploy 45 second CountryData refresh settings");
    await selectDeployed(jobPanel, jobReleaseId);
    await triggerTab.click();
    await selectDeployed(triggerPanel, calendarReleaseId);
    if (!await sourceManagement.evaluate(element => element.open)) { await sourceManagement.locator("summary").click(); }
    await triggerPanel.getByLabel("Shared source reason", { exact: true }).fill("Use the deployed Weekly calendar source settings");
    await triggerPanel.getByRole("button", { name: "Revise shared configured trigger", exact: true }).click();
    await expect.poll(async () => (await read(`${sourceBase}/triggers/${calendar.triggerId}`)).definition.configuration.releaseId).toBe(calendarReleaseId);
    await triggerPanel.getByRole("button", { name: "Use this source’s current settings in Task", exact: true }).click();
    await page.getByLabel("Reason / note", { exact: true }).fill("Save the reviewed morning cache refresh Task after actual owner adoption");
    const pending = await wholePreview();
    assert.equal(pending.value.activationState, "pending");
    assert.ok(pending.value.issues.some(issue => issue.code === "management.scheduler.owner_adoption_pending" && issue.path === "/jobConfiguration"));
    assert.equal(pending.command.candidateJobPayloadJson, undefined); assert.equal(pending.command.candidateTriggerPayloadJson, undefined);
    const adoptionUrl = `${jobBase}/adoption?schemaVersion=${calendar.jobSettings.schemaVersion}&pageSize=100`;
    const pendingOwner = (await read(adoptionUrl)).items.find(item => item.registrationId === calendar.jobRegistrationId);
    assert.ok(pendingOwner); assert.equal(pendingOwner.desired.releaseId, jobReleaseId);
    assert.notEqual(pendingOwner.reported?.applied?.releaseId, jobReleaseId);
    await assertAbsentTask(taskId);
    await screenshot(page, "scheduler-deployed-configuration-is-still-native-owner-adoption-pending");
    await unlink(calendar.adoptionHoldPath); holdInstalled = false;
    let adopted;
    await expect.poll(async () => { adopted = (await read(adoptionUrl)).items.find(item => item.registrationId === calendar.jobRegistrationId);
      return adopted?.reported?.applied?.releaseId; }, { timeout: 30000 }).toBe(jobReleaseId);
    assert.equal(adopted.reported.liveStateValid, true); assert.ok(["Applied", "AppliedUnchanged"].includes(adopted.reported.state));
    assert.equal(adopted.reported.applied.generation, adopted.desired.generation);
    assert.ok(adopted.reported.applied.localRevision);
    let checked;
    await expect.poll(async () => { checked = await wholePreview(); return checked.value.valid; }, { timeout: 30000 }).toBe(true);
    assert.equal(checked.value.activationState, "eligible");
    assert.equal(checked.command.candidateJobPayloadJson, undefined); assert.equal(checked.command.candidateTriggerPayloadJson, undefined);
    await expect(page.getByText("Native Task validation passed", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Save task", exact: true })).toBeEnabled();
    cases.push("native-configuration-save-deploy-shared-source-revision-and-real-typed-owner-adoption-are-separate",
      "native-pending-settings-write-blocks-tab-switching-with-one-actual-committed-publication",
      "native-held-owner-adoption-is-pending-until-the-existing-pipeline-reports-the-new-applied-release");

    let originalKey, sends = 0;
    const loseCommittedSave = async route => {
      if (route.request().method() !== "POST") { await route.continue(); return; }
      sends++;
      const response = await route.fetch();
      try { const reply = await response.json(); assert.equal(reply.state, "ready"); assert.equal(reply.value.disposition, "applied");
        originalKey = route.request().headers()["idempotency-key"]; await route.abort("failed"); }
      finally { await response.dispose(); }
    };
    await page.route(`${base}/tasks`, loseCommittedSave);
    try { await page.getByRole("button", { name: "Save task", exact: true }).click();
      await expect(page.getByText("The Task step is not fully confirmed. Its original key and your draft are retained.", { exact: true })).toBeVisible(); }
    finally { await page.unroute(`${base}/tasks`, loseCommittedSave); }
    assert.ok(originalKey);
    const savedTask = await read(`${base}/tasks/${taskId}`);
    assert.equal(savedTask.desiredRevision, "1"); assert.equal(savedTask.activeRevision, undefined);
    const originals = page.getByRole("region", { name: "Original Scheduler results", exact: true }).filter({ has: page.getByRole("button", { name: "Check original result", exact: true }) });
    const recovery = page.waitForResponse(response => response.url() === `${base}/tasks/${taskId}/operations/${originalKey}` && response.request().method() === "GET");
    await originals.last().getByRole("button", { name: "Check original result", exact: true }).click();
    const recovered = await recovery;
    assert.equal(recovered.status(), 200); const recoveredReply = await recovered.json();
    assert.equal(recoveredReply.state, "ready"); assert.equal(recoveredReply.value.key, originalKey);
    assert.equal(recoveredReply.value.disposition, "applied"); assert.equal(recoveredReply.value.original.result.kind, "taskCreated");
    assert.equal(sends, 1, "Recovery reads the retained original Task change without a second Save.");
    await expect(page.getByRole("button", { name: "Activate", exact: true })).toBeDisabled();
    page.once("dialog", dialog => dialog.accept());
    await page.getByRole("button", { name: "Discard local Task edits", exact: true }).click();
    await expect(page.getByRole("button", { name: "Activate", exact: true })).toBeEnabled();
    await screenshot(page, "scheduler-weekly-desired-save-recovered-before-separate-activation");
    assert.equal((await read(`${base}/tasks/${taskId}`)).activeRevision, undefined);
    await page.getByRole("button", { name: "Activate", exact: true }).click();
    await expect.poll(async () => (await read(`${base}/tasks/${taskId}`)).activeRevision).toBe("1");
    const active = await read(`${base}/tasks/${taskId}`);
    assert.equal(active.state, "active"); assert.equal(active.definition.jobConfiguration.releaseId, jobReleaseId);
    assert.equal(active.activeSnapshot.definition.triggerConfiguration.releaseId, calendarReleaseId);
    assert.equal((await read(`${base}/runs?taskId=${taskId}`)).items.length, 0, "Preview, Configuration operations and future activation do not manufacture a logical run.");
    cases.push("native-uncertain-task-save-recovers-the-exact-original-without-resubmission", "native-task-save-and-activation-remain-separate-with-no-early-execution-effects");
    await page.getByRole("link", { name: "View run history", exact: true }).click();
    const history = page.getByRole("region", { name: "Task run history", exact: true });
    await expect(history.getByText("No logical runs on this page", { exact: true })).toBeVisible();
    await expect(history.locator("[data-run-id]")).toHaveCount(0);
    await expect(page.getByLabel("Task name", { exact: true })).toHaveCount(0);
    await screenshot(page, "scheduler-calendar-history-separate-from-two-configuration-tabs");
    const hidden = await pageB.request.get(`${base}/tasks/${taskId}`);
    try { assert.ok([403, 404].includes(hidden.status())); assert.equal((await hidden.text()).includes(calendar.taskName), false); }
    finally { await hidden.dispose(); }
    cases.push("native-task-history-is-a-separate-view-without-invented-run-or-attempt-facts");
    const foreignTaskId = await verifyForeignTask(jobReleaseId);
    return { taskId, calendarReleaseId, jobReleaseId, inlineTriggerId, foreignTaskId, foreignJobReleaseId: jobReleaseId, originalKey, actualConfigurationAdoption: true, executionTimeoutSeconds: 45,
      weeklyCalendar: true, sideEffectFreePreview: true, refresh, desiredRevision: "1", activeRevision: "1", earlyRuns: 0 };
  } finally {
    if (holdInstalled) { await unlink(calendar.adoptionHoldPath); }
  }
}
