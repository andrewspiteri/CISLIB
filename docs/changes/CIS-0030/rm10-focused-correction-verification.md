# RM-10 focused correction verification

Working branch: `codex/rm10-scheduler-delivery`, based on `c96998aa639ae06aa01a2581cd6db9cc89fee21f`. The exact user request is retained in `review-inputs/rm10-corrections-c96998aa.md`. Existing manual Scheduler/Rule Engine fixture changes are preserved. The user subsequently requested merging the latest `main` **into this branch** after the corrections are ready; publishing and merging this branch into `main` remain excluded.

This is a development correction record, not release or deployment qualification. Native execution uses the existing Windows MSTest, PostgreSQL/RabbitMQ Testcontainers and production portal/browser fixtures with SDK 10.0.401, runtime 10.0.12 and private Node 24.16.0. No dependency or runtime pin changed.

## Current observed results

| Selection | Passed | Failed | Skipped | Observation |
| --- | ---: | ---: | ---: | --- |
| ManagementSchedulerWorkerTests | 37 | 0 | 0 | Includes the exact 100 uncertain-handle settlement/readiness regression and closed admission gates. |
| CountryCacheRefreshExamples and CountrySchedulerExamples | 10 | 0 | 0 | Real maintained catalogue callback, captured timeout/drain, honest nontransactional result and default opt-in boundaries. |
| Portable Management client tests | 14 | 0 | 0 | Includes complete exact-instance inventory reads and protocol refusal boundaries. |
| First focused portal model selection | 29 | 0 | 0 | Earlier source checkpoint; later lifecycle changes require their own focused verification. |
| Initial native persistence selection | 18 | 19 | 0 | Genuine failures retained; 17 new assertions compared collection references, one late-entry authority defect and one fixture cursor identity defect. |
| Corrected native persistence selection | 38 | 0 | 0 | Real SQL stale failure/cancellation/progress, late committed original, unknown-entry limits/clarification, original provenance, exact inventory and 64 ordinary records plus terminal recovery. |
| Calendar evaluator/composition selection | 21 | 0 | 0 | Includes 11 new complete-default/null-boundary rows; 10 overlap the previous selection. |
| Focused lifecycle/session/form models | 86 | 0 | 0 | Includes the unchanged sixteen-owner bound, exact nullable Calendar switches, original-result and protected-session cases. |
| Final preview/session/owner selection | 15 | 0 | 0 | Includes new retained-key bootstrap/clock, actual preview request and failed repeated-preview regressions. Overlaps the earlier selection. |
| Calendar request/form selection | 19 | 0 | 0 | Actual Calendar preview command serialization, nullable form controls and preview freshness; overlaps earlier models. |
| Initial rendered Scheduler selection | 1 | 2 | 0 | Real populated History passed. Calendar provisioning and inline editor owner capacity failed; both retained and being corrected. |
| Second rendered Scheduler selection | 1 | 2 | 0 | History passed; genuine Calendar accessible-label and collapsed mapping interaction failures retained. |
| Third rendered editor selection | 0 | 2 | 0 | Required-input mapping summary and secondary Configuration opening race identified and corrected. |
| Fourth rendered editor selection | 1 | 1 | 0 | Complete original Task editor passed. Calendar reached the Weekly controls but exposed a request schema/direction error before transport; corrected and retained. |
| Fifth rendered Calendar selection | 0 | 1 | 0 | Native Weekly/candidate preview, both Configuration save/deploy flows and clean reediting passed before an unnecessary empty Calendar preview owner exceeded the retained sixteen-owner cap. Only that empty slot was deferred; real pending/results remain owned. |
| Sixth rendered editor selection | 0 | 2 | 0 | Calendar verified actual pending/applied owner adoption and original lost-save recovery before a creation-reader overlap; the unused creation-hints reader now retires as the new Task reader starts. Legacy preview testing now waits for its actual response instead of repeatedly checking the loading DOM. |
| Final rendered Calendar and Task editor selection | 2 | 0 | 0 | Weekly Calendar 37 seconds; original Task editor 17 seconds. Real controls, candidate preview, settings Save/Deploy/adoption, uncertain original recovery, explicit activation and separate History all completed. |
| Initial distinct-artifact process selection | 0 | 1 | 0 | Worker B genuinely compiled and early process checks ran. Retained checkpoint entry after producer closure was refused; this identified a further recovery boundary. |
| Corrected retained-entry/process selection | 4 | 0 | 0 | Actual artifact-B drain, forced-producer recovery and guarded checkpoint continuation, plus all three native live/closed entry/replay authority rows. |

Counts from overlapping selections are not additive. The final rendered selection passed on the actual current source; its TRX is `WORK-211/rm10-corrections-rendered-browser-tests-v7/results/scheduler-rendered.trx` under the native report root below. The populated independent History journey passed in both earlier three-row selections. Main integration and its current-source checks follow separately.

Native reports and invocation logs are retained under the primary authority checkout's `.artifacts/management-portal/CIS-0030/WORK-207`, `WORK-208`, `WORK-209`, `WORK-210`, `WORK-211` and `WORK-213`. Browser evidence is under the isolated checkout's `.artifacts/management-portal/CIS-0030/WORK-165`, `WORK-166` and `WORK-211`. Failed fixtures retain their reports and screenshots while joining owned hosts, sockets, key scopes and isolated services.

## Source corrections and evidence boundaries

1. Old ordinary attempt progress/noncommitted settlement updates its own facts without changing its successor's logical run. Valid late committed original evidence retains producer/resolver provenance.
2. Unknown callback entry reserves the captured business allowance. Explicit no-entry alone gets the exemption. Later clarification is monotonic, charged once and does not reopen terminal runs or reschedule an existing retry.
3. Only exact accepted original no-entry acknowledgment releases uncertain admission retention. The original admission guard and stopping/control eligibility remain intact.
4. Scheduled Task selects Trigger and Job at task level, with two contextual tabs and separate History. Instance-reported inventory belongs to its exact Instance. Trusted forms reach the existing renderer. Calendar v2 explicitly supports nullable inactive form fields in detached evaluator candidates while preserving source bytes, legacy decoding and Configuration composition. Inline owners retain private drafts and reduce idle readers/commands within the unchanged 16-owner bound.
5. Worker B resolves the pinned SDK through the actual selected .NET installation and runs from the repository language directory. The passing native process case asserts actual distinct compilation, original-producer interruption/recovery, guarded checkpoint continuation and owned drain.
6. Real SQL and rendered native fixtures provide their stated evidence. Linux, external deployment, release qualification and broad coverage/mutation remain unverified and outside this pass.

The closed-registration entry correction uses only a server-projected native closure fact and exact original owner, registration and build binding. It records historical `interrupted` / `outcomeUnknown` observation, grants no callback/lease/replay permission, and keeps fresh live entry restricted. The passing retained-entry/process selection verifies that boundary, exact accepted replay versus altered replay, and actual retained checkpoint delivery. Expiry, stale telemetry or a missing registration row do not establish closure.

Independent review also identified and corrected two local UI lifetime defects. An unknown bootstrap context now preserves retained original command references; a trusted context and actual session invalidation retain their existing authority. A repeated whole-Task preview that becomes unavailable cannot expose an older successful validation or enable Save. The original command key remains available for recovery. Real protected-owner/coordinator regressions cover both boundaries.

## Focused commands

The retained invocation receipts contain the full arguments, working directory, selected owner, SDK/runtime and actual exit status. The common native prefix was `dotnet exec --fx-version 10.0.12 <selected-dotnet>/sdk/10.0.401/dotnet.dll` from `implementations/csharp`, with `DOTNET_ROLL_FORWARD=Disable`.

- Build: `build tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false`; the full affected build preceded incremental builds. Changed C# used ordinary `format whitespace CisLib.slnx --no-restore --include <changed-files>` and `--verify-no-changes`.
- Worker: `test tests/CIS.Core.UnitTests/CIS.Core.UnitTests.csproj -c Release --no-build --no-restore --filter FullyQualifiedName~ManagementSchedulerWorkerTests`.
- Persistence: the exact 16-name affected filter is retained in `.cis/local/scheduler-intake/focused-native-tests-v2.ps1`, with native TRX at `WORK-207/rm10-corrections-persistence-tests-v2/results/focused-persistence.trx` under the native report root above.
- Calendar: `--filter FullyQualifiedName~ManagementSchedulerCalendarEvaluatorTests`; retained-entry/process: the native live/closed report rows plus `NativeDistinctWorkerArtifactsDrainRecoverKilledCommittedProducerAndContinueOnlyTheGuardedCompatibleCheckpoint` (the actual invocation is retained in `native-costs.jsonl`).
- Portal: private pinned `node --test --test-concurrency=1 <affected-test-files>`; production `node ../../node_modules/next/dist/bin/next build --webpack`. SDK packages used `tsc -b` and the browser compatibility compilation.
- Rendered browser checks use ordinary Integration `dotnet test`, `--settings tests/CIS.Core.IntegrationTests/service-tests.runsettings`, and the exact method filters `ActualWeeklyCalendarTaskUsesRegisteredCountryCacheSettingsAndNativePreviewSaveActivation`, `ActualScheduledTaskEditorPreservesDraftsPublishesSettingsAndRecoversItsOriginalTaskChange` and `ActualSchedulerHistoryPreservesOriginalAndResolverFactsIndependentPagesAndCapturedContentPermissions`.

## CIS selection and storage observations

The current source graph built with zero errors and 162 warnings, build `sha256:ee2d577c377b393ecdfdecbda3abaf249a9b0baaa980aba1bec4845edc695417`. Its compiler extraction was partial. Subsequent two UI edits made the bounded worker queries stale; `tests-for` returned no verified test links. Static graph candidates do not prove runtime coverage. The focused selection therefore explicitly includes the new defect rows, relevant native history/worker/provider cases and the three rendered operator journeys. No automatic test-reduction or token-saving claim is made from this graph.

Graph generation exceeded its 512 MiB forecast: native admission subsequently measured 6,622,307,409 counted bytes against the 6,442,450,944-byte ceiling. No next native build was admitted. After queries and diagnostics were retained, exact hash/exclusive-open manifests retired only the newly generated 1,457,413,754-byte graph/compiler caches and restored headroom. The prior stale primary graph cache was separately retired with its own manifest. Reports, controls, authority/recovery data, user files and unknown service ownership were preserved. This transient overrun remains recorded.

The approved correction increment remains 20 shared hours with 22 existing attempts redistributed, inside 208 combined hours / 206 consumer hours and the original shared attempt, restoration and physical limits. The latest redistribution funds owner lifecycle correction within that same increment. WORK-210's cumulative shared source/review forecast is 3.5 hours inside its unchanged 4-hour owner limit, covering all agents, controller review, actual browser corrections, documents and the requested main integration; exact native/metadata costs remain additional and counted. No completed historical owner is reopened.
