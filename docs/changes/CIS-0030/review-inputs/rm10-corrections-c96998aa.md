Implement a focused correction pass for **CISLIB RM-10 Application Scheduler and Triggers**, covering the execution/recovery defects and UI requirements below.

## Context and scope

Repository: https://github.com/andrewspiteri/CISLIB

Reviewed baseline: [`c96998aa639ae06aa01a2581cd6db9cc89fee21f`](https://github.com/andrewspiteri/CISLIB/commit/c96998aa639ae06aa01a2581cd6db9cc89fee21f).

Work from the appropriate current scheduler branch or isolated worktree. Inspect the current code before applying corrections, preserve newer changes and other ongoing work, and establish which findings still require changes. The reviewed commit is a reference point.

Follow the existing repository instructions and CIS workflow. Keep implementation, focused regression tests and verification within the appropriate correction work items. Reuse existing components and native fixtures.

The design authority is the accepted **RM-10 specification v1.1**, together with the UI clarifications in this prompt. Restore the agreed layout described below, using the original approved screenshots where available.

This prompt authorizes the scoped implementation and focused verification. Resolve routine implementation choices without introducing another design or approval cycle for restoring the already agreed structure.

## 1. Prevent an older attempt from overwriting its successor

**Priority: P1**

Primary location:

`implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.History.Reports.cs`

The reviewed implementation allows an old attempt’s noncommitted settlement to change the logical run after a successor has been admitted.

The failing sequence is:

1. Attempt A enters, establishes a checkpoint, and is subsequently interrupted.
2. The run becomes `outcomeUnknown`.
3. A valid compatible continuation B is admitted through the existing ownership and recovery rules.
4. A reports a delayed `settled / failed / notCommitted` result.
5. A’s report changes the logical run to `failed`, or schedules a retry, while B is active.
6. B’s later committed success can be rejected as `original_outcome_conflict`.

### Required correction

Retain valid late reports and cleanup observations on their original attempt. Only the attempt currently entitled to control the logical run may change its ordinary running, waiting, retry or noncommitted terminal state.

An older attempt’s ordinary progress must also preserve the successor’s logical state.

Keep the existing handling of valid late evidence of an **actual committed original outcome**. A blanket rejection of all older-attempt reports would lose required recovery evidence.

Preserve:

- Original operation and run identity.
- Attempt-level entry and cleanup facts.
- Current attempt, retry timing and capacity accounting.
- Original effect-producer and subsequent resolver provenance.
- Actual application/build/handler identity for each attempt.

### Focused acceptance

Exercise A’s delayed noncommitted failure and cancellation after B has been admitted. A’s history must update, B must remain authoritative, and B’s subsequent committed success must be accepted.

With retry enabled, A’s stale settlement must not schedule another attempt. Retain coverage for valid late committed evidence and delayed progress.

## 2. Enforce retry policy when callback entry is unknown

**Priority: P1**

Primary locations:

- `PostgreSqlManagementStore.Scheduler.History.Reports.cs`
- `PostgreSqlManagementStore.Scheduler.History.Admission.cs`

The reviewed retry condition treats `CallbackEntered != true` as proof that the callback never entered. This incorrectly includes `null`.

### Required correction

Preserve the three distinct entry states:

| Value | Meaning |
|---|---|
| `true` | Callback entry is established. |
| `false` | Callback non-entry is explicitly established. |
| `null` | Callback entry remains unknown. |

An absent entry timestamp does not establish non-entry.

Only a genuine, explicitly confirmed no-entry result may receive the existing exemption from business-attempt consumption. Unknown entry must be accounted for conservatively against the captured retry policy and its configured limit, including when automatic retry is disabled.

The global hard limit must not substitute for a lower task retry allowance. Missing telemetry must not replenish the allowance.

Keep **callback-entry knowledge** separate from **transaction completion**: a known `notCommitted` result remains known even when callback entry is uncertain.

Process later clarification of the original attempt exactly once. A later `null → false` observation may resolve its reserved responsibility through the appropriate current-run rules; it must not reopen a completed run or overwrite a successor. Positive entry evidence must not be double charged.

### Focused acceptance

Cover:

- Retry disabled, entry unknown, settled noncommitted failure: no automatic business replay.
- Retry enabled with a small configured maximum: repeated missing entry evidence cannot exceed that maximum.
- Confirmed no-entry deferral: the valid exemption remains available.
- Replayed reports and delayed entry clarification: accounting remains correct and monotonic.
- Existing nonretryable authorization/validation outcomes retain their handling.

## 3. Release retained capacity after admission uncertainty is resolved

**Priority: P2 — reproduced by an executed regression**

Primary locations:

- `implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerWorker.cs`
- `implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerJobAttemptEntry.cs`

An uncertain admission sets `HasUnconfirmedAdmission`. The reviewed implementation has no effective later path to resolve that flag on the retained handle. After 100 retained handles, the worker remains unready even after the original attempts’ no-entry settlements have been acknowledged.

### Required correction

Provide a bounded, authoritative way to resolve uncertainty for the **original admission identity**, retire the corresponding retained responsibility, and reevaluate worker readiness.

An accepted settlement acknowledgment for the retained original attempt must be able to resolve the admission uncertainty when it establishes the required facts.

Keep reconciliation separate from permission to enter a callback. Resolving an old admission must not invoke business code, reset its one-shot admission guard, reuse an old lease or invent a replacement attempt identity.

Retain genuinely unresolved handles. A timeout, healthy connection, expired lease or missing responsibility row alone is insufficient evidence to discard them.

Release retention backpressure through the existing readiness gates. Preserve stopping state, current registration/control confirmation, authorization and other readiness restrictions.

Keep the existing finite retention bound and bounded retry/cleanup behaviour.

### Required regression

Reuse the prepared regression where available:

`ConfirmedNoEntrySettlementsReleaseUnknownAdmissionRetentionAndRestoreReadiness`

It must:

1. Produce 100 distinct uncertain admission acknowledgments.
2. Confirm that no business callback enters.
3. Acknowledge all 100 original no-entry settlements through the retained handles.
4. Allow bounded cleanup to examine those handles.
5. Reconcile successfully.
6. Verify that retention is released and readiness returns.

Before correction, this regression failed with:

> All original no-entry settlements were acknowledged, but 100 handles still block admission.

Also verify that unresolved attempts remain retained and that resolving retention cannot reopen a stopping or otherwise ineligible worker.

## 4. Restore the agreed Scheduled Task UI

### Terminology and navigation

Use these terms consistently:

- **Scheduled Task:** the configured parent connecting a Trigger to a Job.
- **Trigger:** the selected event source, including the central calendar provider.
- **Job:** the executable capability registered by an application.
- **Instance-reported job inventory:** runtime diagnostic information.

Make **Scheduled Tasks** the clear scheduler configuration entry within an application.

Move the instance-reported scheduled-job inventory into the relevant **Instance** view. Preserve its instance identity, reporting context and useful diagnostic/history links.

### Editor layout

At the top of the Scheduled Task editor, provide:

1. Task name.
2. Task enabled switch.
3. Trigger selector.
4. Job selector.

The enabled switch controls the **Scheduled Task**. Actions affecting a shared trigger must identify that broader scope explicitly.

Keep exactly two contextual configuration tabs:

- **Trigger**
- **Job**

Both tabs must use the selections from the same task draft. Keep the selectors at task level so the selected Trigger and Job remain unambiguous.

Changing either selection must update its contextual panel and invalidate the previous whole-task preview. Preserve task identity and name, correctly scoped configuration drafts, and isolation between definitions/schema versions.

Keep **Job input mapping collapsed by default**. Its collapsed summary should still make unresolved validation visible. Expanded mappings remain task invocation settings, distinct from persistent job configuration.

Keep **History** accessible as a separate action/view outside these two configuration tabs.

### Trigger tab: complete calendar configuration

Render the actual controls required by the supported calendar descriptors:

- Daily, Weekly and FixedDelay selection where supported.
- Weekday selection for Weekly.
- Local execution time and explicit supported time zone for Daily/Weekly.
- Applicable missed-event policy and bounded catch-up options.
- Appropriate interval controls for FixedDelay, preserving its existing completion and association rules.

Use the existing authoritative calendar evaluator for occurrence previews, and show the selected time zone alongside the proposed occurrences.

A normal Weekly schedule must be configurable through controls without editing raw JSON.

Other trigger providers must display their own supported settings and event-driven behaviour.

### Connect the registered form descriptions

The reviewed configuration flow passes the structural schema into the renderer but drops `definition.form`.

Inspect and correct the flow through:

- `scheduler-selectors.tsx`
- `configuration-version-page.tsx`
- `configuration-version-editor.tsx`
- `configuration-fields.tsx`

Extend the existing shared renderer to consume the trusted form description together with the structural schema. Implement the required supported field controls, including duration and calendar controls.

Apply declared labels, descriptions, grouping/order, units and read-only presentation. Preserve exact values, inherited/omitted values and explicit nulls.

Provide the matching form description from the central calendar provider. Unsupported editor identifiers must produce a clear unsupported state.

Keep the renderer within the existing trusted component model and dependency policy.

### Job tab

Display and edit the selected application Job’s supported persistent settings using its registered schema and form description.

Show its owner and relevant contract/version information without making technical identifiers dominate the ordinary editing flow.

Changing the selected Job must revalidate settings, input mappings and inherited execution identity. Settings belonging to another definition must not silently migrate into the new selection.

### Preview, Save and Activate

Make **Preview task** the primary editing action, accessible from either tab.

Preserve these separate outcomes:

| Action | Required behaviour |
|---|---|
| **Preview task** | Validate the complete draft without publishing configuration, creating an event/run or activating the task. |
| **Save task** | Save the desired task revision using the existing command identity and concurrency controls. Show its actual saved status. |
| **Activate** | Request promotion through the existing authoritative prerequisites. Show pending, refused and successful outcomes accurately. |

Configuration Save/Deploy and actual owner adoption remain distinct from Scheduled Task Save/Activate.

Preserve the currently active revision until the existing activation or explicit disablement rules change it. Relevant draft or configuration changes invalidate an earlier preview.

Keep the existing original-command recovery behaviour when a response is lost or uncertain.

### Complete the real calendar review setup

Manual review reported that the review instance contained invoice-event triggers but omitted the calendar provider.

Check the review environment and existing native fixture. Provision the **actual central Management calendar provider**, its trusted configuration/form definition and an authorized configured trigger through the ordinary registration, configuration and adoption paths.

The operator must be able to complete this journey through the normal Scheduled Tasks entry:

- **Scheduled Task:** Morning cache refresh.
- **Job:** the application’s registered Refresh country cache capability.
- **Trigger:** a central calendar trigger.
- **Schedule:** Monday–Friday, 09:00, Europe/Malta.
- Review the applicable missed-event policy.
- Preview, save and explicitly activate.
- Open history separately.

Use the maintained application capability and real endpoints. Retain the invoice-event trigger as a complementary case to verify that switching trigger types updates the contextual form correctly.

## 5. Make the deployment test’s SDK selection portable

Location:

`implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/MessageRpcProcessFixture.Scheduler.cs`

The worker-B build helper hard-codes:

`C:/Program Files/dotnet/sdk/10.0.401/dotnet.dll`

Replace this with portable resolution of the repository’s pinned SDK and selected .NET host. Ensure the build working directory honours the relevant `global.json`.

Preserve:

- SDK/runtime pins and disabled roll-forward.
- Actual compilation of artifact B with its intended build properties.
- Distinct artifact/build-identity assertions.
- Existing child-process bounds, output capture, drain and cleanup.

Verify on the platforms actually available and state the remaining limits.

## 6. Verification and completion

Use focused tests in the existing MSTest, Testcontainers and portal/browser fixtures. Select affected tests through the existing impact workflow, including the newly identified defect paths.

The earlier verification at the reviewed baseline established:

- 346 existing C# tests passed.
- 213 scheduler TypeScript tests passed.
- 24 portal/configuration model tests passed.
- Relevant TypeScript builds and browser compatibility checks passed.
- The additional worker-retention regression failed at its intended assertion.

Those passes did not cover the defects above.

Require actual native persistence tests for the stale-attempt and retry-accounting corrections. Require rendered browser coverage for the calendar and owner-form corrections; model tests and a successful production build are insufficient for those UI requirements.

The focused UI verification must cover:

- Correct navigation and the two-tab layout.
- Real Weekly calendar editing and timezone-aware preview.
- A declared duration field and its unit.
- Collapsed input mapping with visible validation status.
- Selection changes and correctly scoped draft preservation.
- Side-effect-free preview.
- Distinct save, adoption and activation states.
- Separate history retaining run/attempt, executor and build facts.
- Existing recovery of an uncertain original UI command.

Run provider/browser/process checks in an environment supporting the required Docker services and local IPC. The review workspace could not build the integration project because MSBuild’s task-host Unix socket was denied, and it had no usable Docker endpoint. Treat these as environment limitations and retain the existing fixture requirements.

Keep verification practical: affected builds, meaningful regressions and the required operator journeys. Retain a compact result record and preserve genuine failed attempts and remaining limitations.

On completion, report:

1. The exact branch/commit and changes made.
2. Resolution of each numbered section.
3. Test commands and actual passed/failed/skipped counts.
4. Results of the calendar UI journey and worker-recovery regression.
5. Any remaining blockers or unverified platforms.

The completion claim must match the behaviour actually implemented and exercised.