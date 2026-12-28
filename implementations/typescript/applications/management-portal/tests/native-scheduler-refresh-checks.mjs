import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { expect } from "@playwright/test";

/** Call inside the existing native editor journey with dirty Task and contextual Configuration drafts. */
export async function verifySchedulerTaskRefreshKeepsDrafts({ page, origin, applicationId, expectedTaskName, expectedConfigurationNote, screenshot, cases }) {
  const applicationUrl = `${origin}/api/portal/applications/${applicationId}`;
  const name = page.getByLabel("Task name", { exact: true });
  await expect(name).toHaveValue(expectedTaskName);
  const editors = page.locator(".configuration-version-editor");
  assert.ok(await editors.count() > 0, "The existing contextual Configuration owner must be mounted before refreshing.");
  if (expectedConfigurationNote !== undefined) {
    await expect(page.locator(".configuration-version-editor:visible").getByLabel("Version note", { exact: true })).toHaveValue(expectedConfigurationNote);
  }
  const originalName = await name.elementHandle();
  assert.ok(originalName);
  const before = await localDraftFingerprint(page);
  const effects = [];
  const observe = request => {
    const url = new URL(request.url());
    if (url.origin === origin && request.method() !== "GET" && url.pathname.startsWith("/api/portal/")) {
      effects.push({ method: request.method(), path: url.pathname });
    }
  };
  const retained = async () => {
    assert.equal(await originalName.evaluate(node => node.isConnected), true, "The same Task editor must remain mounted during application refresh.");
    await expect(name).toHaveValue(expectedTaskName);
    assert.equal(await localDraftFingerprint(page), before, "Refresh must retain exact Task and contextual Configuration control drafts, including unapplied text.");
  };
  const refresh = () => page.getByRole("button", { name: "Refresh", exact: true }).first().click();
  page.on("request", observe);
  try {
    await interceptApplication(page, applicationUrl, "hold", async ready => {
      await refresh();
      const actual = await ready;
      assert.equal(actual?.value.applicationId, applicationId);
      await retained();
      for (const label of ["Save task", "Activate", "Enable Task", "Disable Task", "Retire Task", "Run now"]) {
        const button = page.getByRole("button", { name: label, exact: true });
        if (await button.count() > 0) { await expect(button).toBeDisabled(); }
      }
      assert.deepEqual(effects, [], "Holding one real application read must not submit a replacement mutation.");
    });
    await retained();
    await interceptApplication(page, applicationUrl, "unavailable", async ready => {
      await refresh();
      assert.equal((await ready)?.value.applicationId, applicationId);
    });
    await expect(page.getByText(/Showing an earlier observation from/u).first()).toBeVisible();
    await retained();
    await expect(page.getByRole("button", { name: "Save task", exact: true })).toBeDisabled();
    const recovered = page.waitForResponse(response => response.url() === applicationUrl && response.request().method() === "GET");
    await refresh();
    assert.equal((await recovered).status(), 200);
    await retained();
    assert.deepEqual(effects, []);
    await screenshot(page, "scheduler-task-application-refresh-preserves-private-owner-drafts");
    cases.push("native-scheduler-application-refresh-keeps-task-and-contextual-configuration-drafts",
      "native-scheduler-transient-application-read-retains-drafts-and-blocks-mutations");
    return { applicationId, dirtyDraftsRetained: true, sameTaskOwnerRetained: true, transientApplicationReadRetried: true, mutationsSubmitted: 0 };
  } finally {
    page.off("request", observe);
    await originalName.dispose();
  }
}

async function localDraftFingerprint(page) {
  const values = await page.locator('[aria-label="Scheduled Task settings"] input, [aria-label="Scheduled Task settings"] select, [aria-label="Scheduled Task settings"] textarea, [data-scheduler-job-inputs] input, [data-scheduler-job-inputs] select, [data-scheduler-job-inputs] textarea, .configuration-version-editor input, .configuration-version-editor textarea').evaluateAll(controls =>
    controls.map(control => ({ id: control.id, type: control.type, value: control.value, checked: control instanceof HTMLInputElement ? control.checked : undefined })));
  return createHash("sha256").update(JSON.stringify(values), "utf8").digest("hex");
}

// Only response delivery is controlled: every intercepted request first obtains
// the actual native application and current protected context, then joins cleanup.
async function interceptApplication(page, url, mode, action) {
  let entered = false, failure, settle, release, ready;
  const joined = new Promise(resolve => { settle = resolve; });
  const released = new Promise(resolve => { release = resolve; });
  const observed = new Promise(resolve => { ready = resolve; });
  const handler = async route => {
    if (entered || route.request().method() !== "GET") { await route.continue(); return; }
    entered = true;
    let response;
    try {
      response = await route.fetch({ timeout: 15000 });
      const body = await response.json();
      assert.equal(response.status(), 200); assert.equal(body.state, "ready");
      ready(body);
      if (mode === "hold") { await released; await route.fulfill({ response }); }
      else { await route.fulfill({ status: 503, headers: { "Content-Type": "application/json", "Cache-Control": "private, no-store" },
        body: JSON.stringify({ state: "unavailable", context: body.context, message: "One application read was unavailable. Refresh retains the same private drafts." }) }); }
    } catch (error) {
      failure = error; ready(undefined);
      try { await route.abort("failed"); } catch { /* Preserve the original callback failure. */ }
    } finally {
      try { if (response !== undefined) { await response.dispose(); } } catch (error) { failure ??= error; }
      finally { settle(); }
    }
  };
  await page.route(url, handler);
  let timer;
  const bounded = Promise.race([observed, new Promise(resolve => { timer = setTimeout(() => resolve(undefined), 15000); })]);
  try { await action(bounded); }
  finally { clearTimeout(timer); release(); if (entered) { await joined; } await page.unroute(url, handler); }
  if (failure !== undefined) { throw failure; }
}
