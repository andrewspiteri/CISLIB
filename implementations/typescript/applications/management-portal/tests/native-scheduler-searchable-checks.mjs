import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { expect } from "@playwright/test";

/** Choose an actual loaded option by its complete opaque key, independently of colliding labels. */
export async function selectSearchableChoice(page, label, key, query = "") {
  const control = page.getByRole("combobox", { name: label, exact: true });
  await expect(control).toBeEnabled();
  await control.click();
  await control.fill(query);
  const choice = choiceByKey(control, key);
  await expect(choice).toBeVisible();
  await expect(choice).toHaveAttribute("aria-disabled", "false");
  const chosenLabel = await choice.locator(".searchable-combobox-option-label").textContent();
  await choice.click();
  await expect(control).toHaveAttribute("aria-expanded", "false");
  await expect(control).toHaveValue(chosenLabel);
  return key;
}

/** Call on the existing new-Task page, before the ordinary fixture fills its invocation arguments. */
export async function verifySearchableTaskSelectors({ page, origin, applicationId, triggerType, job, publishedTrigger,
  cases, screenshot, readControl, settingsReady }) {
  assert.ok(triggerType?.key && job?.key, "Use the actual registered type and Job identities supplied by the native fixture.");
  const name = page.getByLabel("Task name", { exact: true });
  const originalName = await name.inputValue();
  const reviewName = originalName || "Searchable selector review draft";
  const effects = [];
  const observe = request => {
    const url = new URL(request.url());
    if (url.origin === origin && request.method() !== "GET" && url.pathname.startsWith("/api/portal/")
      && !/^\/api\/portal\/applications\/[^/]+\/scheduler\/(?:tasks|calendar)\/preview$/u.test(url.pathname)) {
      effects.push({ method: request.method(), path: url.pathname });
    }
  };
  page.on("request", observe);
  let settingsHandle;
  let keyboardPageLoads = 0;
  try {
    await name.fill(reviewName);
    const type = page.getByRole("combobox", { name: "Trigger type", exact: true });
    await expect(type).toBeEnabled();
    await type.click(); await type.fill(triggerType.query ?? "");
    const exactType = choiceByKey(type, triggerType.key);
    await expect(exactType).toBeVisible();
    const matches = combo(type).locator('[role="option"][aria-disabled="false"]');
    const count = await matches.count();
    assert.ok(count > 0 && count <= 500);
    await type.press("ArrowDown");
    for (let index = 0; index <= count; index++) {
      const activeId = await type.getAttribute("aria-activedescendant");
      if (activeId === await exactType.getAttribute("id")) { break; }
      assert.ok(index < count, "Arrow navigation must reach the exact enabled registered type within the bounded loaded choices.");
      await type.press("ArrowDown");
    }
    await type.press("Enter");
    await assertSelected(type, triggerType.key);
    await expect(name).toHaveValue(reviewName);
    cases.push("searchable-trigger-type-keyboard-filter-commits-exact-native-identity");

    await selectSearchableChoice(page, "Job", job.key, job.query ?? "");
    await page.getByRole("tab", { name: "Job", exact: true }).click();
    const jobPanel = page.getByRole("tabpanel", { name: "Job", exact: true });
    const settings = jobPanel.locator(".configuration-version-editor");
    await expect(settings).toHaveCount(1);
    if (settingsReady !== undefined) {
      await expect(settings.getByLabel(settingsReady.label, { exact: true })).toHaveValue(settingsReady.value);
    }
    settingsHandle = await settings.elementHandle(); assert.ok(settingsHandle);
    const beforeSettings = await settingsFingerprint(settings);

    const privateQuery = "no native choice matches this private query 9f0c8a";
    await type.click(); await type.fill(privateQuery);
    await expect(combo(type).getByRole("option")).toHaveCount(0);
    await expect(combo(type).getByText("No matching loaded choices.", { exact: true })).toBeVisible();
    await type.press("Enter");
    await expect(type).toHaveAttribute("aria-expanded", "true");
    await type.press("Escape");
    await assertSelected(type, triggerType.key);
    await expect(name).toHaveValue(reviewName);
    assert.equal(await settingsHandle.evaluate(node => node.isConnected), true, "Typing never replaces the current private Job settings owner.");
    assert.equal(await settingsFingerprint(settings), beforeSettings);
    cases.push("searchable-no-match-enter-and-escape-preserve-task-job-and-private-settings");

    const jobControl = page.getByRole("combobox", { name: "Job", exact: true });
    await page.getByRole("button", { name: "Clear Job", exact: true }).click();
    await jobControl.press("Escape");
    await expect(jobControl).toHaveValue("");
    await expect(name).toHaveValue(reviewName);
    await selectSearchableChoice(page, "Job", job.key, job.query ?? "");
    await assertSelected(jobControl, job.key);
    await expect(settings).toHaveCount(1);
    if (settingsReady !== undefined) {
      await expect(settings.getByLabel(settingsReady.label, { exact: true })).toHaveValue(settingsReady.value);
    }
    assert.equal(await settingsFingerprint(settings), beforeSettings);
    cases.push("searchable-explicit-clear-and-exact-job-reselection-preserve-task-name-and-settings");

    if (publishedTrigger !== undefined) {
      await page.getByRole("tab", { name: "Trigger", exact: true }).click();
      if (await page.getByRole("combobox", { name: "Published trigger", exact: true }).count() === 0) {
        await page.getByRole("button", { name: "Use an existing shared schedule", exact: true }).click();
      }
      await selectSearchableChoice(page, "Published trigger", publishedTrigger.key, publishedTrigger.query ?? "");
      await assertSelected(page.getByRole("combobox", { name: "Published trigger", exact: true }), publishedTrigger.key);
      await expect(name).toHaveValue(reviewName);
    }
    await type.click(); await type.fill("");
    const typeCombo = combo(type), status = typeCombo.locator(".searchable-combobox-status");
    await expect(status).toContainText("Search covers loaded choices.");
    assert.ok(await typeCombo.getByRole("option").count() <= 500);
    const more = typeCombo.getByRole("button", { name: "Load more choices", exact: true });
    if (await more.count() === 1 && await more.isEnabled()) {
      await expect(status).toContainText("Press Page Down");
      const loaded = await status.textContent();
      await type.press("PageDown");
      await expect.poll(async () => {
        const text = await status.textContent();
        return text !== loaded && !text.includes("Loading choices.");
      }).toBe(true);
      await expect(type).toHaveValue("");
      await expect(type).toHaveAttribute("aria-expanded", "true");
      assert.ok(await typeCombo.getByRole("option").count() <= 500);
      keyboardPageLoads++;
    }
    await type.press("Escape");
    await assertSelected(type, triggerType.key);
    cases.push("searchable-loaded-choice-boundary-is-explicit-and-available-paging-keeps-selection");

    if (readControl !== undefined) {
      assert.ok(readControl.url && readControl.refreshLabel, "Controlled state checks reuse one real existing selector GET and refresh action.");
      for (const mode of ["unavailable", "denied"]) {
        await type.click(); await type.fill(privateQuery);
        await controlledSelectorRead(page, readControl.url, mode, async observed => {
          const refresh = page.getByRole("button", { name: readControl.refreshLabel, exact: true });
          await refresh.click();
          assert.ok(await observed, "The controlled failure must first obtain the actual authorized native selector response.");
          await expect(type).toBeDisabled();
          await expect(type).toHaveAttribute("aria-expanded", "false");
          await expect(type).not.toHaveValue(privateQuery);
          if (mode === "denied") { await expect(type).toHaveValue(""); }
        });
        await page.getByRole("button", { name: readControl.refreshLabel, exact: true }).click();
        await expect(type).toBeEnabled();
        await type.click(); await expect(type).toHaveValue(""); await type.press("Escape");
      }
      cases.push("controlled-searchable-unavailable-and-denied-reads-clear-private-query-with-owned-drain");
    }
    assert.deepEqual(effects, [], "Search, type/Job selection, clearing and readonly previews never publish settings or mutate Scheduler objects.");
    await expect(name).toHaveValue(reviewName);
    if (screenshot !== undefined) { await screenshot(page, "scheduler-searchable-selectors-exact-choices-and-retained-task"); }
    return { applicationId, exactTypeKey: triggerType.key, exactJobKey: job.key, privateQueriesRetained: false,
      protectedWrites: 0, keyboardPageLoads, controlledReadReset: readControl !== undefined };
  } finally {
    page.off("request", observe);
    if (settingsHandle !== undefined) { await settingsHandle.dispose(); }
    if (await name.count() === 1 && await name.isEnabled()) { await name.fill(originalName); }
  }
}

function combo(control) {
  return control.locator("xpath=ancestor::*[contains(concat(' ',normalize-space(@class),' '),' searchable-combobox ')][1]");
}
function choiceByKey(control, key) {
  return combo(control).locator(`[role="option"][data-choice-key=${cssString(key)}]`);
}
function cssString(value) {
  return '"' + value.replace(/[\u0000-\u001f\u007f"\\]/gu, character => "\\" + character.codePointAt(0).toString(16) + " ") + '"';
}
async function assertSelected(control, key) {
  await control.click(); await control.fill("");
  await expect(choiceByKey(control, key)).toHaveAttribute("aria-selected", "true");
  await control.press("Escape");
  await expect(control).toHaveAttribute("aria-expanded", "false");
}
async function settingsFingerprint(settings) {
  const values = await settings.locator("input,textarea,select").evaluateAll(controls => controls.map(control => ({
    type: control.type, value: control.value, checked: control instanceof HTMLInputElement ? control.checked : undefined
  })));
  return createHash("sha256").update(JSON.stringify(values), "utf8").digest("hex");
}

// Controls only an existing selector response after its actual native read. It grants no backend authority.
async function controlledSelectorRead(page, url, mode, action) {
  let entered = false, failure, finish, observe;
  const joined = new Promise(resolve => { finish = resolve; });
  const observed = new Promise(resolve => { observe = resolve; });
  const handler = async route => {
    if (entered || route.request().method() !== "GET") { await route.continue(); return; }
    entered = true;
    let response;
    try {
      response = await route.fetch({ timeout: 15000 });
      const reply = await response.json();
      assert.equal(response.status(), 200); assert.equal(reply.state, "ready");
      await route.fulfill({ status: mode === "denied" ? 403 : 503,
        headers: { "Content-Type": "application/json", "Cache-Control": "private, no-store" },
        body: JSON.stringify({ state: mode, context: reply.context, message: "One controlled selector read did not remain ready." }) });
      observe(true);
    } catch (error) {
      failure = error; observe(false); try { await route.abort("failed"); } catch { /* Keep the first callback failure. */ }
    } finally {
      try { if (response !== undefined) { await response.dispose(); } } catch (error) { failure ??= error; }
      finally { finish(); }
    }
  };
  await page.route(url, handler);
  let timer;
  try {
    await action(Promise.race([observed, new Promise(resolve => { timer = setTimeout(() => resolve(false), 15000); })]));
  } finally {
    clearTimeout(timer);
    await page.unroute(url, handler);
    if (entered) { await joined; }
  }
  if (failure !== undefined) { throw failure; }
}
