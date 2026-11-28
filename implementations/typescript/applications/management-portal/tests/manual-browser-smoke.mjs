import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { chromium, expect } from '@playwright/test';
import { verifyConfigurationRepairsBrowser } from './native-configuration-repairs-checks.mjs';
const directory = process.argv[2];
const status = JSON.parse(await readFile(join(directory, 'status.json'), 'utf8'));
assert.equal(status.state, 'ready');
let browser;
let original;
let report;
const cases = [];
const formObservations = [];
const headerCaptures = [];
const headerErrors = [];
const contexts = [];
const dialogCaptures = [];
const dialogErrors = [];
try {
  browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await ownedContext();
  const page = await context.newPage();
  observeForms(page);
  const entry = await page.goto(status.portalUrl);
  assert.equal(entry.headers()['referrer-policy'], 'same-origin');
  assert.equal(entry.headers()['content-encoding'], undefined);
  assert.ok(entry.headers()['content-security-policy'].includes("form-action 'self' " + status.issuerUrl));
  await page.getByRole('link', {name:'Sign in',exact:true}).first().click();
  await page.getByRole('button', {name:/Management operator/}).click();
  await expect(page.getByRole('heading', {name:'Local test sign-in'})).toBeVisible();
  await page.getByRole('button', {name:'Operator A — Country Services and Billing Worker editor',exact:true}).click();
  await expect(page.getByRole('link', {name:'Country Services',exact:true})).toBeVisible();
  await expect(page.getByRole('link', {name:'Billing Worker',exact:true})).toBeVisible();
  cases.push('real-browser-chooser-pkce-signin-and-two-native-applications');
  const applicationLink = page.getByRole('link', {name:'Country Services',exact:true});
  const applicationA = new URL(await applicationLink.getAttribute('href'), status.portalUrl).searchParams.get('applicationId');
  assert.match(applicationA, /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/u);
  await applicationLink.click();
  await expect(page.getByRole('row').filter({has:page.getByRole('button',{name:'country-api-eu-01',exact:true})})).toContainText('1.0.0');
  await expect(page.getByRole('row').filter({has:page.getByRole('button',{name:'country-api-eu-02',exact:true})})).toContainText('2.4.2');
  cases.push('two-reported-instance-versions');
  const application = await get(page, `/api/portal/applications/${applicationA}`);
  assert.equal(application.applicationId, applicationA);
  await verifyDesktopBounds(page, application);
  const metadata = await verifyMetadataNavigation(page, applicationA, application);
  await page.getByRole('tab',{name:'Configuration',exact:true}).click();
  await expect(page.getByRole('button',{name:'shared.settings',exact:true})).toBeVisible();
  await page.getByRole('tab',{name:'Instances',exact:true}).click();
  await page.getByRole('button',{name:'country-api-eu-02',exact:true}).click();
  await page.getByRole('dialog').getByRole('link',{name:'Instance-reported job inventory',exact:true}).click();
  await expect(page.getByRole('alert')).toContainText('Item unavailable');
  await expect(page.getByRole('button',{name:'Refresh country cache',exact:true})).toHaveCount(0);
  await page.getByRole('link',{name:'← Back to Instances',exact:true}).click();
  await page.getByRole('button',{name:'country-api-eu-01',exact:true}).click();
  await page.getByRole('dialog').getByRole('link',{name:'Instance-reported job inventory',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Instance-reported job inventory',exact:true})).toBeVisible();
  await expect(page.getByRole('button',{name:'Refresh country cache',exact:true})).toBeVisible();
  cases.push('real-configuration-metadata-and-exact-instance-job-report-with-no-fallback-for-unreported-instance');
  await page.screenshot({path:join(directory,'manual-smoke.png'),fullPage:true});
  await page.getByRole('link',{name:'← Back to Instances',exact:true}).click();
  const schedulerAndRules = await verifyManualSchedulerAndRules(page, applicationA);
  const signout = await Promise.allSettled([
    page.waitForURL(url => url.origin === new URL(status.portalUrl).origin && url.pathname === '/api/auth/signout'),
    page.getByRole('link',{name:'Sign out',exact:true}).click()
  ]);
  const signoutErrors = signout.filter(item => item.status === 'rejected').map(item => item.reason);
  if (signoutErrors.length > 0) { throw new AggregateError(signoutErrors, 'The native sign-out destination and click did not both complete.'); }
  await expect(page.getByRole('button',{name:'Sign out',exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Sign out',exact:true}).click();
  await page.goto(status.portalUrl);
  const revoked = await page.request.get(new URL('/api/portal/applications', status.portalUrl).href);
  try {
    assert.equal(revoked.status(), 401);
    const reply = await revoked.json();
    assert.equal(reply.state, 'unauthenticated');
    assert.equal('context' in reply, false);
    assert.equal('value' in reply, false);
  } finally { await revoked.dispose(); }
  await expect(page.getByRole('link',{name:'Country Services',exact:true})).toHaveCount(0);
  await page.getByRole('link',{name:'Sign in',exact:true}).first().click();
  await page.getByRole('button',{name:/Management operator/}).click();
  await page.getByRole('button',{name:'Operator A — Country Services and Billing Worker editor',exact:true}).click();
  await expect(page.getByRole('link',{name:'Country Services',exact:true})).toBeVisible();
  cases.push('ordinary-browser-signout-and-reauthentication');
  const other = await ownedContext();
  const b = await other.newPage();
  observeForms(b);
  await b.goto(status.portalUrl);
  await b.getByRole('link',{name:'Sign in',exact:true}).first().click();
  await b.getByRole('button',{name:/Management operator/}).click();
  await b.getByRole('button',{name:'Operator B — Billing Worker reader',exact:true}).click();
  await expect(b.getByRole('link',{name:'Billing Worker',exact:true})).toBeVisible();
  await expect(b.getByRole('link',{name:'Country Services',exact:true})).toHaveCount(0);
  cases.push('independent-browser-operator-b-native-target-isolation');
  const repairsContext = await ownedContext();
  const repairs = await repairsContext.newPage();
  observeForms(repairs);
  await repairs.goto(status.portalUrl);
  await repairs.getByRole('link', {name:'Sign in',exact:true}).first().click();
  await repairs.getByRole('button', {name:/Management operator/}).click();
  await repairs.getByRole('button', {name:'Operator A — Country Services and Billing Worker editor',exact:true}).click();
  await expect(repairs.getByRole('link', {name:'Country Services',exact:true})).toBeVisible();
  const configuration = await verifyConfigurationRepairsBrowser({page:repairs,origin:new URL(status.portalUrl).origin,applicationA,
    screenshot:async (target,name) => target.screenshot({path:join(directory,name+'.png'),fullPage:true}),cases});
  let dirtyExitAccepted = false;
  repairs.once('dialog', dialog => captureDialog(async () => {
    if (dialog.type() !== 'confirm') { await dialog.dismiss(); assert.fail('Dirty Back must use its explicit confirmation.'); }
    dirtyExitAccepted = true; await dialog.accept();
  }));
  await repairs.getByRole('navigation', {name:'Configuration breadcrumb',exact:true})
    .getByRole('button', {name:'Configuration',exact:true}).click();
  await expect(repairs).toHaveURL(url => url.pathname.endsWith('/configuration') && url.searchParams.get('applicationId') === applicationA);
  assert.equal(dirtyExitAccepted, true, 'Leaving the unsubmitted local buffer requires an explicit discard choice.');
  await Promise.all(dialogCaptures);
  if (dialogErrors.length > 0) { throw new AggregateError(dialogErrors,'Browser dialog handling failed.'); }
  cases.push('manual-configuration-dirty-buffer-exit-explicitly-accepted');
  await Promise.all(headerCaptures);
  if (headerErrors.length > 0) { throw new AggregateError(headerErrors, 'Browser form header capture failed.'); }
  assert.ok(formObservations.length >= 4);
  assert.ok(formObservations.every(item => item.origin === new URL(status.portalUrl).origin && item.site !== 'cross-site'));
  assert.ok(formObservations.some(item => item.path === '/api/auth/signout'), 'Real browser signout must submit its maintained CSRF form.');
  report = {passed:true,cases,formObservations,metadataProofHashes:metadata,schedulerAndRuleProof:schedulerAndRules,
    configurationProofHashes:Object.fromEntries(Object.entries(configuration).map(([name,value]) => [name.endsWith('Sha256') ? name : name+'Sha256',name.endsWith('Sha256') ? value : sha(String(value))]))};
} catch (error) {
  original = error;
} finally {
  const contextCleanup = await Promise.allSettled(contexts.map(context => context.close()));
  await Promise.all(headerCaptures);
  await Promise.all(dialogCaptures);
  const settled = await Promise.allSettled([
    writeFile(join(directory,'form-observations.json'),JSON.stringify(formObservations,null,2)),
    browser?.close() ?? Promise.resolve(),
    writeFile(join(directory,'stop.request'),'Manual smoke finished; join owned cleanup.')
  ]);
  const errors = original === undefined ? [] : [original];
  for (const item of contextCleanup) { if (item.status === 'rejected') { errors.push(item.reason); } }
  if (headerErrors.length > 0) { errors.push(...headerErrors); }
  if (dialogErrors.length > 0) { errors.push(...dialogErrors); }
  for (const item of settled) { if (item.status === 'rejected') { errors.push(item.reason); } }
  if (errors.length > 0) { throw new AggregateError(errors, 'The manual browser check or its owned cleanup failed.'); }
}
await writeFile(join(directory,'smoke-report.json'),JSON.stringify(report,null,2));
process.stdout.write(JSON.stringify({passed:true,cases}));
function observeForms(page) {
  page.on('request', request => {
    const url = new URL(request.url());
    if (request.method() === 'POST' && (url.pathname === '/api/auth/signin/cis-management' || url.pathname === '/api/auth/signout')) {
      headerCaptures.push(request.allHeaders().then(headers => {
        formObservations.push({path:url.pathname,origin:headers.origin ?? null,site:headers['sec-fetch-site'] ?? null});
      }).catch(error => { headerErrors.push(error); }));
    }
  });
}

async function ownedContext() {
  // Trust is scoped to this newly owned browser context and the fixture's local test certificates.
  const context = await browser.newContext({ignoreHTTPSErrors:true,viewport:{width:1600,height:1000}});
  contexts.push(context); return context;
}
function sha(value) { return createHash('sha256').update(value,'utf8').digest('hex'); }
function captureDialog(work) { dialogCaptures.push(work().catch(error => {dialogErrors.push(error);})); }
async function get(page,path) {
  const response = await page.request.get(new URL(path,status.portalUrl).href);
  try { assert.equal(response.status(),200); const reply = await response.json(); assert.equal(reply.state,'ready'); return reply.value; }
  finally { await response.dispose(); }
}

async function verifyManualSchedulerAndRules(page, applicationId) {
  const applicationUrl = page.url();
  await page.getByRole('tab', {name:'Scheduled Tasks',exact:true}).click();
  await expect(page.getByRole('heading', {name:'Scheduled Tasks',exact:true})).toBeVisible();
  await expect(page.getByRole('button', {name:'Validate UK invoice batch',exact:true})).toBeVisible();
  await expect(page.getByRole('button', {name:'New Scheduled Task',exact:true})).toBeEnabled();
  await page.getByRole('button', {name:'Reconcile European invoice batch',exact:true}).click();
  let panel = page.getByRole('dialog');
  await expect(panel.getByRole('heading', {name:'Reconcile European invoice batch',exact:true})).toBeVisible();
  await panel.getByRole('link', {name:'View run history',exact:true}).click();
  const taskHistory = page.getByRole('region', {name:'Task run history',exact:true});
  await expect(taskHistory.locator('[data-run-id]')).toHaveCount(3);
  await taskHistory.getByLabel('Run state', {exact:true}).selectOption('succeeded');
  await taskHistory.getByRole('button', {name:'Apply history filters',exact:true}).click();
  await expect(taskHistory.locator('[data-run-id]')).toHaveCount(1);
  const runId = await taskHistory.locator('[data-run-id]').getAttribute('data-run-id');
  const detail = await get(page, `/api/portal/applications/${applicationId}/scheduler/runs/${runId}`);
  assert.equal(detail.run.state, 'succeeded');
  assert.equal(detail.run.attemptCount, '2');
  assert.equal(detail.originalEffectProvenance.state, 'established');
  await taskHistory.getByRole('button', {name:'View run',exact:true}).click();
  panel = page.getByRole('dialog');
  await expect(panel.getByRole('heading', {name:'Original effect producer',exact:true})).toBeVisible();
  const attempts = panel.getByRole('region', {name:'Run attempts',exact:true});
  await expect(attempts.locator('[data-attempt-id]')).toHaveCount(2);
  const nativeAttempts = await get(page, `/api/portal/applications/${applicationId}/scheduler/runs/${runId}/attempts`);
  const resolver = nativeAttempts.items.find(item => item.admissionKind === 'terminalReconciliation');
  assert.ok(resolver);
  assert.notEqual(resolver.attemptId, detail.originalEffectProvenance.attemptId);
  const resolverRow = attempts.locator(`[data-attempt-id="${resolver.attemptId}"]`);
  await resolverRow.locator('summary').first().click();
  await expect(resolverRow).toContainText('grants no business callback entry');
  await page.screenshot({path:join(directory,'manual-scheduler-run.png'),fullPage:true});
  await panel.getByRole('button', {name:'View source event',exact:true}).click();
  await expect(panel.getByRole('heading', {name:'Source event details',exact:true})).toBeVisible();
  await expect(panel.getByRole('region', {name:'Source event',exact:true})).toBeVisible();
  await expect(panel.locator('[data-run-id]')).toHaveCount(2);
  await expect(panel.locator(`[data-run-id="${runId}"]`)).toHaveCount(1);
  await panel.getByRole('button', {name:'Back to run',exact:true}).click();
  await panel.getByRole('link', {name:'Job history',exact:true}).click();
  await expect(page.getByRole('region', {name:'Job run history',exact:true}).locator('[data-run-id]')).toHaveCount(6);
  cases.push('manual-native-scheduler-task-list-success-filter-original-and-resolver-source-event-and-six-job-runs');

  await page.goto(applicationUrl);
  await page.getByRole('tab', {name:'Capabilities',exact:true}).click();
  await page.getByRole('link', {name:'Rule engines',exact:true}).click();
  await expect(page.getByRole('heading', {name:'Registered rulesets',exact:true})).toBeVisible();
  await page.getByRole('link', {name:'Country eligibility',exact:true}).click();
  await page.getByRole('link', {name:'Versions',exact:true}).click();
  await expect(page.getByRole('heading', {name:'Saved versions',exact:true})).toBeVisible();
  for (const note of ['Historical eligibility','Initial eligibility','Expanded trial']) {
    await expect(page.getByRole('button', {name:note,exact:true})).toBeVisible();
  }
  await page.getByRole('button', {name:'Initial eligibility',exact:true}).click();
  await expect(page.getByRole('heading', {name:'Initial eligibility',exact:true})).toBeVisible();
  await expect(page.getByText('Read only', {exact:false})).toBeVisible();
  await page.getByRole('button', {name:'View saved rules',exact:true}).click();
  const grid = page.getByRole('region', {name:'Rules grid',exact:true});
  for (const column of ['Residence country','Pensioner','Monthly income','Referral']) {
    await expect(grid.getByRole('columnheader', {name:column,exact:true})).toBeVisible();
  }
  await expect(grid.locator('tbody > tr')).toHaveCount(2);
  await page.screenshot({path:join(directory,'manual-rule-saved-version.png'),fullPage:true});
  await page.getByRole('link', {name:'Deployment',exact:true}).click();
  await expect(page.getByRole('heading', {name:'Instance adoption',exact:true})).toBeVisible();
  await expect(page.getByRole('row').filter({has:page.getByText('Rejected', {exact:true})})).toHaveCount(1);
  await expect(page.getByText('Applied', {exact:true})).toBeVisible();
  await expect(page.getByText('Pending', {exact:true})).toBeVisible();
  cases.push('manual-native-rule-engine-saved-versions-read-only-typed-grid-and-distinct-deployment-observations');
  await page.goto(applicationUrl);
  return {taskIdSha256:sha(detail.run.taskId),runIdSha256:sha(runId),logicalJobRuns:6,savedRuleVersions:3};
}

async function verifyDesktopBounds(page,application) {
  assert.equal(typeof application.metadata.description,'string'); assert.ok(application.metadata.description.length > 0);
  const title = page.getByRole('heading',{name:application.metadata.displayName,exact:true});
  const description = page.locator('.application-description');
  await expect(description).toHaveText(application.metadata.description);
  try {
    for (const width of [900,1280]) {
      await page.setViewportSize({width,height:900});
      await expect(title).toBeVisible(); await expect(description).toBeVisible();
      const titleBox = await title.boundingBox(), descriptionBox = await description.boundingBox();
      assert.ok(titleBox !== null && descriptionBox !== null && descriptionBox.y >= titleBox.y + titleBox.height - 1);
      const bounds = await page.evaluate(() => {
        const main = document.querySelector('main').getBoundingClientRect();
        return {viewport:document.documentElement.clientWidth,width:document.documentElement.scrollWidth,
          main:{left:main.left,right:main.right,width:main.width},frames:[...document.querySelectorAll('.instance-section .table-frame')].map(frame => {
            const box = frame.getBoundingClientRect(); return {left:box.left,right:box.right,width:box.width};
          })};
      });
      assert.ok(bounds.width <= bounds.viewport + 1,'The actual desktop document must not overflow at this window width.');
      assert.equal(bounds.frames.length,2);
      assert.ok(bounds.frames.every(frame => frame.left >= bounds.main.left - 1 && frame.right <= bounds.main.right + 1 && frame.width <= bounds.main.width + 1));
      await expect(page.getByRole('row').filter({has:page.getByRole('button',{name:'country-api-eu-01',exact:true})})).toContainText('1.0.0');
      await expect(page.getByRole('row').filter({has:page.getByRole('button',{name:'country-api-eu-02',exact:true})})).toContainText('2.4.2');
      await page.screenshot({path:join(directory,`manual-instance-bounds-${width}.png`),fullPage:true});
    }
  } finally { await page.setViewportSize({width:1600,height:1000}); }
  cases.push('manual-native-description-below-title-and-contained-desktop-tables-900-1280');
}

async function verifyMetadataNavigation(page,applicationId,application) {
  const origin = new URL(status.portalUrl).origin, path = `/api/portal/applications/${applicationId}/metadata`;
  const updatedDescription=application.metadata.description+' · Confirmed in the bounded manual browser check';
  let writes = 0, unexpectedDialogs = 0, responseEntered = false, confirmation, responseFailure, settle;
  const joined = new Promise(resolve => {settle=resolve;});
  const count = request => {if (request.method()==='PUT' && request.url()===origin+path) {writes++;}};
  const dismiss = dialog => captureDialog(async () => {unexpectedDialogs++; await dialog.dismiss();});
  page.on('request',count); page.on('dialog',dismiss);
  const routeHandler = async route => {
    if (route.request().method()!=='PUT') {await route.continue(); return;}
    responseEntered=true; let response;
    try {
      response=await route.fetch({timeout:30000}); assert.equal(response.status(),200);
      const body=await response.json(); assert.equal(body.state,'ready');
      confirmation=body.value;
      assert.equal(confirmation.family,'management.metadata.replace'); assert.equal(confirmation.disposition,'applied');
      assert.equal(confirmation.originalCompletion,'committed'); assert.equal(confirmation.target.applicationId,applicationId);
      assert.equal(confirmation.key,route.request().headers()['idempotency-key']);
      assert.equal(confirmation.decision.metadata.displayName,application.metadata.displayName);
      assert.equal(confirmation.decision.metadata.description,updatedDescription);
      await route.fulfill({response});
    } catch (error) {responseFailure=error; try {await route.abort('failed');} catch {/* Preserve the original native/observer fault. */}}
    finally {
      try {if (response!==undefined) {await response.dispose();}}
      catch (error) {responseFailure=responseFailure===undefined ? error : new AggregateError([responseFailure,error],'Metadata response cleanup failed.');}
      finally {settle();}
    }
  };
  try {
    await page.getByRole('link',{name:'Display metadata',exact:true}).click();
    await expect(page.getByRole('heading',{name:'Edit display metadata',exact:true})).toBeVisible();
    await page.getByRole('button',{name:'Back to application',exact:false}).click();
    await expect(page).toHaveURL(url => url.pathname.endsWith('/instances') && url.searchParams.get('applicationId')===applicationId);
    assert.equal(writes,0,'Clean Back performs no metadata write.'); assert.equal(unexpectedDialogs,0);
    await page.getByRole('link',{name:'Display metadata',exact:true}).click();
    await page.getByLabel('Description',{exact:true}).fill(updatedDescription);
    await page.getByRole('button',{name:'Review changes',exact:true}).click();
    await expect(page.getByRole('heading',{name:'Review display metadata',exact:true})).toBeFocused();
    await page.route(origin+path,routeHandler);
    await page.getByRole('button',{name:'Confirm metadata change',exact:true}).click();
    await expect.poll(() => responseEntered).toBe(true); await joined;
    if (responseFailure!==undefined) {throw responseFailure;}
    assert.ok(confirmation);
    await expect(page).toHaveURL(url => url.pathname.endsWith('/instances') && url.searchParams.get('applicationId')===applicationId);
    await expect(page.locator('.application-description')).toHaveText(updatedDescription);
    const titleBox=await page.getByRole('heading',{name:application.metadata.displayName,exact:true}).boundingBox();
    const descriptionBox=await page.locator('.application-description').boundingBox();
    assert.ok(titleBox!==null && descriptionBox!==null && descriptionBox.y>=titleBox.y+titleBox.height-1);
    const actual=await get(page,path);
    assert.equal(actual.applicationId,applicationId); assert.equal(actual.metadata.displayName,application.metadata.displayName);
    assert.equal(actual.metadata.description,updatedDescription); assert.equal(writes,1); assert.equal(unexpectedDialogs,0);
    cases.push('manual-native-clean-metadata-back-with-zero-writes','manual-native-fresh-metadata-confirmation-exact-return-and-description');
    return {applicationIdSha256:sha(applicationId),originalKeySha256:sha(confirmation.key),descriptionSha256:sha(updatedDescription)};
  } finally {
    try {if (responseEntered) {await joined;} await page.unroute(origin+path,routeHandler);}
    finally {page.off('request',count); page.off('dialog',dismiss);}
  }
}
