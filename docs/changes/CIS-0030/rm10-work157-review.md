# RM-10 WORK-157 persistence and acceptance source review

## Primary continuation review — 28 November 2026

The independent implementation reviewer rechecked the actual primary integration,
including its newer RuleEngine code. Scheduler registration and the optional
backend companion retain the reviewed isolated composition. Ordinary startup
still validates rather than installs. Generic Configuration assignment, catalog
apply and RuleEngine deployment retain Scheduler invalidation in their original
transaction. Optional fixture Audit additions preserve the existing default
broker identity/profile. No integration correction was required.

Two subsequent corrections were independently reviewed and cleared:

- The additive schema12 migration uses every immutable revision's captured
  source, not the mutable desired source. Existing RuleEngine installers are
  preserved. Bounded sequential strict snapshot decoding and row-revision checks
  precede SQL backfill; malformed/duplicate/missing/conflicting retained data
  refuses with the original transaction intact. The seven new refusal rows
  retain the existing rollback/body/metadata/RuleEngine assertions.
- Native execution exposed the Scheduler constant validator's accidental use of
  Configuration's object-only payload API. A Scheduler-local helper now validates
  already strictly framed arbitrary JSON values through the existing shape
  checker. Configuration validation/hashing, strict Scheduler framing and the
  aggregate64KiB input bound remain unchanged. The added native case checks
  boolean/null/array preview, save, activation, exact retained texts and wrong
  shape refusal without changing the existing Task.

The reviewer authored neither correction and ran no native command. Root's
primary build and final affected runtime acceptance are recorded separately in
[verification](rm10-work157-verification.md). The final source hashes below were
unchanged by formatting; two missing namespace imports discovered by compilation
were added only to the test files.

| Primary path under `implementations/csharp` | SHA-256 |
| --- | --- |
| `applications/CIS.Management.Service/Persistence/ManagementSchema.cs` | `227cfafadfda55108023a35215c1d6a9b027ccc8b912b731913d1c358b432a3b` |
| `applications/CIS.Management.Service/Persistence/ManagementSchema.Scheduler.cs` | `270316827d29b0be4594751d63c44de406a7aa7d0a16cfce731747409ac03f38` |
| `applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Validation.cs` | `9bd5adaed4b655d661c920db1372cb2d1b090958f783d694b089523024f1d7cb` |
| `tests/CIS.Core.IntegrationTests/Management/ManagementSchedulerMigrationTests.cs` | `36fc572b8821ce69fb32969fe18ba72f2f4b2a6458cf17dc5a4669d4e56eb13b` |
| `tests/CIS.Core.IntegrationTests/Management/ManagementSchedulerCompletionTests.cs` | `40ce9009f0b36e0ec0a85700414edf51032c5ce7acf717e8a4d824c9214e7338` |
| `tests/CIS.Core.IntegrationTests/Management/ManagementSchedulerActivationTests.cs` | `87e4ba738544df7c2425f34c0902a0109b56f6d8e3dbac32afcdc958d6bbd3df` |

Later admission, calendar, attempt/history, workers, routes and portal behavior
remain with their existing owners. No new framework, approval stage or broad
RuleEngine qualification was included.

## Original isolated-source review

Reviewed on 2026-11-27 at 22:54 UTC by the `rm10_portal_reconcile` agent. This is a bounded, targeted source review of the isolated Scheduler worktree. The reviewer did not implement the persistence or integration assertions listed below. The review does **not** claim independence for the reviewer's Scheduler service, operation definitions, options, Audit helpers, backend or composition code; those require the other reviewer's record.

No further material source correction was identified in this reviewed scope after the effective-association authorization fix, incompatible-source barrier, page bounds and positive Task-family assertions. This is a source-review conclusion, not a native test pass or formal task closure.

## Reviewed behavior

- Explicit v4-to-v5 migration validates the retained authority namespace, UUID and recovery epoch, preserves the Configuration catalog, and installs Scheduler structures in the existing transaction. Normal readiness only validates. The migration assertion removes the actual v5 structures, checks the fixed v4 column/constraint inventories and retained row bodies, then checks upgrade/rerun/reconstruction without replacing prior originals or Audit intent.
- Trusted catalog provisioning checks every retained immutable five-part definition conflict, complete logical storage delta and definition bound before changing availability. Selected readiness fails closed on a digest/quota mismatch. Definition reads now reject an uninitialized catalog rather than reporting an empty installed catalog.
- Native reads preflight whole-item encoded sizes before materializing bodies. Task admission includes both desired and active snapshots; an unfittable first item refuses rather than returning an empty advancing page. Authored assertions exercise byte-limited continuation and the impossible retained-pair boundary.
- Original-context association snapshots hold the same Configuration/Scheduler locks through authorization and effect. They resolve the actual application and effective `draft.TriggerConfiguration ?? storedTrigger.Definition.Configuration`, with distinct Job/source bindings and native proof for any generic predeployment fallback. Disable/retire does not acquire dependent settings authority. The new Completion assertions deny both Trigger writes and an omitted-source-binding Task, retain replay ordering, and restore a fixture-owned renamed column after a genuine native association-read failure before asserting no new claim, effect or Audit record.
- Desired and active Task captures remain separate. Promotion checks exact source revision, inherited binding and current authenticated owner adoption of the selected release/generation. Captured historical adoption is finalized once; it does not become a worker permit or binary-attestation claim. Existing cleanup protects referenced releases while allowing old telemetry to be pruned and retaining detached identity/adoption facts.
- The new source-change barrier resolves immutable **active** Task revision references, including an active source that differs from the newly edited desired source. A provider/settings/inherited-identity replacement refuses before any source revision or quota effect while an active Task depends on it. Provider and settings test rows assert the old source revision/ETag/state/body and Task desired/active snapshots remain intact, then demonstrate replacement after disabling the Task.
- The Completion association row now also executes a positive Task save and retire through the actual Scheduler Operations/Audit owner, decodes their result contracts, replays each original key, and asserts exactly two additional journal/Audit records and one immutable Task revision. Trigger rows separately cover unknown native commit, known commit with failed cleanup, recovery/replay and required-Audit rollback.

## Remaining native acceptance and later-task boundaries

This reviewer ran no build, tests, Docker, CIS or Git operation. Root's serialized native integration build and focused PostgreSQL executions must establish the assertions above, including both incompatible-source rows and the positive Task branch. A service build alone cannot establish those native outcomes. Check these hashes again if formatting or another correction changes a reviewed file before recording task completion; retain failed attempts as evidence.

WORK-157 supplies persistence/service foundations. This review does not qualify Scheduler HTTP routes or grant bundles, event/calendar admission, history/attempt ownership, worker callbacks/reconciliation, portal screens or trusted participation reporting. Scheduler APIs must remain unadvertised until their actual routes are installed. Task 172 must qualify real application containment before publishing application-scoped creator helpers: Core grants support exact resources or all-of-type, not identifier prefixes. Neither this record nor captured adoption facts grant broader implementation or execution authority.

## Reviewed byte snapshot

Paths are relative to `C:/Users/andrs/.codex/worktrees/rm10-scheduler-isolated/cislib`. Hashes are SHA-256 of the exact files at the review snapshot. Existing cleanup files and validation helpers were reviewed for their Scheduler-related paths; this is not an assertion of exhaustive review of unrelated existing behavior.

| Relative path | SHA-256 |
| --- | --- |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/ManagementSchema.cs` | `96e2b750327da35596c8571cd88caae4f82be77c2022a3f2ebbf1cb749394162` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/ManagementSchema.Scheduler.cs` | `6daa84d5e006d90d74ea665f54e8afe4c34f20758e043f22e26ce8e8d612d28a` |
| `implementations/csharp/applications/CIS.Management.Service/ManagementDatabase.cs` | `d104ac695bce9d3afc23758b760d75e5e058a3694c975ac5037ca82dce292ca9` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Catalog.cs` | `0ec18dc5307795ae59029d93c6ee8ebae939530fe8868f31b991fba581507ee4` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Reads.cs` | `b7e5b69e70ddedb179eca8bbf5f126be371e7f0912c3e0ada2eb49dea06ac427` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Writes.cs` | `372a3c4a4335c2c082d77c2de182faf82c9a169e82338600e3b27c108e91cd8b` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.State.cs` | `eb971ef82c2fbc552e5660153f09b424580becf46c2f52f7890a92cc1921bb19` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Captures.cs` | `e89de688c58b42a3fd07f18929b3c396749e071720c47b78e9b8587106b7b313` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Associations.cs` | `ebee8933887a4cd8778c929a557f603027d3bb520a17c5e1797834c00169d9e5` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Revalidation.cs` | `2ab5aa514d4f2b74baad861784beb616a24271d733c3a7969ff961e348122c1b` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Validation.cs` | `6d5d14edbd176392dffe4c5dcc65231fc11cd6bb6f4936b6bb8d4cd06a5539d8` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Cleanup.cs` | `94fa473af827c94d0fc6617ed2053562949531a51546ec90ffccbc21b36b4423` |
| `implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Configuration.Cleanup.cs` | `f56526ba121a261b06e7befd4587b6364265df057a458758bcf799ab52325227` |
| `implementations/csharp/tests/CIS.Core.IntegrationTests/Management/ManagementSchedulerMigrationTests.cs` | `1f7475c53be9e34de555466b22d93382a123127c682594b410bef94b8ff39a5d` |
| `implementations/csharp/tests/CIS.Core.IntegrationTests/Management/ManagementSchedulerPersistenceTests.cs` | `7ece1bf8cacc212d9f55b97528f264fba171572bbe55289f941ee0b7758e71b3` |
| `implementations/csharp/tests/CIS.Core.IntegrationTests/Management/ManagementSchedulerActivationTests.cs` | `4937db21d7d98d1204da5a4940bdb37ba5707f15ef349c0c8d676ea0eb2d7363` |
| `implementations/csharp/tests/CIS.Core.IntegrationTests/Management/ManagementSchedulerCompletionTests.cs` | `7f8037a9bed8a1c291f7187e8995fdb942e6ea714ed04446ae62fc2f2a805b13` |
