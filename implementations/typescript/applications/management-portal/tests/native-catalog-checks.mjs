import assert from "node:assert/strict";
import { expect } from "@playwright/test";
import { featureQuery } from "../src/portal-catalog.ts";

/** Actual existing portal host and native catalog fixture; no invented definitions or success responses. */
export async function verifyTrustedCatalog({ page, origin, applicationA, applicationB, catalog, screenshot, cases }) {
  assert.ok(catalog?.jobName && catalog?.key, "The native producer supplies an exact trusted definition.");
  const base = `${origin}/api/portal/applications/${applicationA}`;
  const definitions = await page.request.get(`${base}/capability-definitions?kind=job`);
  assert.equal(definitions.status(), 200);
  const first = await definitions.json();
  assert.equal(first.state, "ready");
  assert.ok(first.value.items.some(item => item.displayName === catalog.jobName && item.key.definitionVersion === catalog.key.definitionVersion));
  await definitions.dispose();
  await page.goto(`${origin}/applications/${applicationA}?tab=capabilities`);
  const jobs = page.getByRole("region", { name: "Schedulable job types", exact: true });
  const providers = page.getByRole("region", { name: "Trigger providers", exact: true });
  await expect(jobs.getByRole("heading", { name: "Schedulable job types", exact: true })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Registered RuleEngine instances", exact: true })).toBeVisible();
  await expect(providers.getByRole("heading", { name: "Trigger providers", exact: true })).toBeVisible();
  const button = jobs.getByRole("button", { name: catalog.jobName, exact: true });
  await expect(button).toBeVisible();
  if (catalog.providerName !== undefined) { await expect(providers.getByRole("button", { name: catalog.providerName, exact: true })).toBeVisible(); }
  await expect(page.getByRole("button", { name: /Create Scheduled Task|Create named trigger|Run now/u })).toHaveCount(0);
  await expect(page.locator(".service-api-details table")).not.toBeVisible();
  await screenshot(page, "trusted-feature-groups");
  await button.click();
  const panel = page.getByRole("dialog");
  await expect(panel.getByRole("heading", { name: catalog.jobName, exact: true })).toBeVisible();
  await expect(panel.getByRole("heading", { name: "Versioned participation", exact: true })).toBeVisible();
  await expect(panel).toContainText(catalog.key.definitionVersion);
  await expect(panel).toContainText("Declared operations and reported availability grant no permission");
  const technical = panel.locator(".technical-details").first();
  await expect(technical).not.toHaveAttribute("open", "");
  await technical.locator("summary").click();
  await expect(technical).toContainText(catalog.key.ownerApplication);
  await expect(technical).toContainText(catalog.key.executionScope);
  await expect(technical).toContainText(catalog.key.definitionId);
  // Controlled clipboard boundary, as in the existing inspection fixture: no system clipboard read/write.
  await page.evaluate(() => {
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText: async value => { globalThis.__cisCopiedIdentifier = value; } } });
  });
  try {
    await technical.getByRole("button", { name: "Copy Definition ID", exact: true }).focus();
    await page.keyboard.press("Enter");
    await expect(technical.getByRole("status")).toHaveText("Definition ID copied.");
    assert.equal(await page.evaluate(() => globalThis.__cisCopiedIdentifier), catalog.key.definitionId);
  } finally {
    await page.evaluate(() => { delete navigator.clipboard; delete globalThis.__cisCopiedIdentifier; });
  }
  for (const text of catalog.participationLabels ?? []) { await expect(panel.getByText(text, { exact: true }).first()).toBeVisible(); }
  const query = new URLSearchParams({ kind: catalog.key.kind, executionScope: catalog.key.executionScope,
    definitionId: catalog.key.definitionId, definitionVersion: catalog.key.definitionVersion });
  const reports = await page.request.get(`${base}/capability-participation?${query}`);
  assert.equal(reports.status(), 200);
  const observed = await reports.json();
  assert.equal(observed.state, "ready");
  if (catalog.participationCount !== undefined) { assert.equal(observed.value.items.length, Math.min(25, catalog.participationCount)); }
  await reports.dispose();
  if (observed.value.nextCursor !== undefined) {
    const participation = panel.getByRole("region", { name: "Versioned participation", exact: true });
    await participation.getByRole("button", { name: "Next", exact: true }).click();
    await expect(participation.getByRole("button", { name: "Previous", exact: true })).toBeEnabled();
    await participation.getByRole("button", { name: "Previous", exact: true }).click();
    await expect(participation.getByRole("button", { name: "Previous", exact: true })).toBeDisabled();
    const crossed = new URLSearchParams(query);
    crossed.set("cursor", observed.value.nextCursor);
    crossed.set("definitionVersion", catalog.key.definitionVersion === "1" ? "2" : "1");
    const rejected = await page.request.get(`${base}/capability-participation?${crossed}`);
    assert.equal(rejected.status(), 400, "An exact-version participation cursor cannot cross definitions.");
    await rejected.dispose();
  }
  await screenshot(page, "trusted-feature-participation-panel");
  await page.keyboard.press("Escape");
  await expect(button).toBeFocused();
  const foreign = await page.request.get(`${origin}/api/portal/applications/${applicationB}/capability-definition?${new URLSearchParams(featureQuery(catalog.key))}`);
  assert.ok([400, 403, 404].includes(foreign.status()));
  assert.equal((await foreign.text()).includes(catalog.jobName), false);
  await foreign.dispose();
  for (const route of ["capability-definitions", "capability-definitions/"]) {
    for (const raw of ["definitionId=%FF", "executionScope=%ED%A0%80"]) {
      const malformed = await page.request.get(`${base}/${route}?${raw}`);
      assert.equal(malformed.status(), 400, "Malformed transport must not alias another exact feature key, including through a trailing-slash redirect.");
      await malformed.dispose();
    }
  }
  cases.push("trusted-five-part-catalog-and-independent-exact-participation", "approved-feature-panel-technical-details-focus-and-cross-application-refusal",
    "controlled-copy-action-preserves-exact-definition-id");
  return { trustedCatalog: true, independentParticipation: true };
}
