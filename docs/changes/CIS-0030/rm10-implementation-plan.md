---
title: "RM-10 Scheduler and Triggers bounded implementation plan"
type: implementation-plan
status: Approved
change_id: CIS-0030
---

# RM-10 implementation plan

Implement the production Scheduler/Triggers continuation using the existing CIS-0030 outcome and twelve retained scheduler tasks plus one contract/discovery leaf. Preserve completed RM-09 work, all task identities, approvals, failures and costs. Andrew Spiteri approved P01–P18, this plan and64 additional shared active hours/72 attempts including restoration on27November2026 (`USER-RM10-PROFILE-PLAN-64H72-20261127`). The original planning observations below remain historical; current delivery evidence belongs to each implementation task.

The original 27 November amendment recorded184hours/200attempts. Andrew's applied closeout amendment below raises only time to186hours, preserving200attempts,5restorationhours/5attempts, the6GiB pool and64MiB reserve. WORK-204 is Complete after [688 passing affected checks and independent review](rm10-work204-verification.md). Andrew Spiteri then approved a2hour/4attempt CIS source-repair subset from these existing totals. The tested local candidate now permits the approved five-root accounting update while preserving historical execution refusal, contracts, costs and bindings; see the [repair checkpoint](rm10-cis-accounting-repair.md). WORK-157 is Complete after [59 distinct focused checks, current primary compilation and independent review](rm10-work157-verification.md). Delivery through WORK-162, WORK-175, WORK-169, WORK-165 and WORK-166 is now canonically Complete. WORK-169 retains865 distinct passing checks including all five real native delivery/process rows; WORK-165 and WORK-166 retain53 and55 respectively, including two and one native cases. Component checks overlap and must not be summed. WORK-170 focused qualification is complete:17 example cases and two distinct native cases pass, with zero unresolved required issues/skips. CIS has now recorded WORK-170 Complete, and no executable successor is queued. See the [60-criterion acceptance map](rm10-acceptance-map.md) for retained evidence, approved replacements and limits.

## Baseline and requirements

- Checkout: `cedfbfcf0265ebabd7054ec2434a443958123d73`, branch `codex/rm10-scheduler-triggers`.
- The attached 25 November v1.1 is byte-identical to the [retained source](../../../planning/scheduler/sources/CISLIB_RM10_Application_Scheduler_and_Triggers_Specification_v1.1.md): 113,225 bytes, SHA-256 `cbb75ceec89564cefeebb003ab51eed565c2bbcad4e18235954accad97c36510`. Existing `feature-specification.md` already contains all forty RM10 acceptance rows. No duplicate revision or product-BRD replacement is needed.
- [Approved contract reconciliation and profile](rm10-contract-reconciliation.md); [all sixty acceptance cross-references](rm10-acceptance-map.md); [resource allocation](rm10-resource-proposal.json).
- Existing portable models/codecs/clients, Job execution/build descriptors, CommonTesting substitutes and approved desktop layouts are groundwork. At the original planning intake, native Scheduler/catalog stores, routes, recurrence, pending handoff, attempt/history authority and real portal integration were absent; the current completed delivery records below supersede that implementation status. Earlier 364-case CI qualifies its own merge, not RM-10 scheduling.

## Bounded work

Thirteen medium delivery leaves, each including its own tests, documentation, focused formatting/builds, meaningful native evidence and independent review. The numbers below are proposed task envelopes, not multiplied per agent. Existing decomposed parents remain containers.

| Task | Observable outcome | Proposed ordinary time / attempts | Dependencies |
| --- | --- | --- | --- |
| [WORK-204](agent-tasks/WORK-204.md) | Compatible contract and discovery delta | 5 h / 6 | WORK-151, WORK-152 |
| [WORK-157](agent-tasks/WORK-157.md) | PostgreSQL catalog, migration and coherent activation | 7 h / 6 | WORK-151, WORK-152, WORK-171, WORK-154, WORK-204 |
| [WORK-172](agent-tasks/WORK-172.md) | Exact Scheduler action and recovery authority | 3 h / 4 | WORK-151, WORK-152, WORK-157, WORK-158, WORK-160 |
| [WORK-158](agent-tasks/WORK-158.md) | Atomic events, fan-out, reservations and manual runs | 6 h / 6 | WORK-157 |
| [WORK-160](agent-tasks/WORK-160.md) | Attempt/history authority, reporting and protected retention | 6 h / 6 | WORK-157, WORK-158 |
| [WORK-161](agent-tasks/WORK-161.md) | Existing Jobs entry, captured settings and real handler provenance | 5 h / 6 | WORK-151, WORK-152, WORK-157, WORK-158, WORK-160 |
| [WORK-159](agent-tasks/WORK-159.md) | Replica-safe calendar and FixedDelay production | 5 h / 6 | WORK-157, WORK-158 |
| [WORK-162](agent-tasks/WORK-162.md) | Worker reconciliation, compatibility and deployment drain | 5 h / 6 | WORK-161, WORK-158, WORK-160 |
| [WORK-169](agent-tasks/WORK-169.md) | RM04 ingress, durable handoff and original outcome recovery | 4 h / 5 | WORK-157, WORK-158, WORK-160, WORK-161, WORK-162 |
| [WORK-175](agent-tasks/WORK-175.md) | Trusted capability and participation inspection | 3 h / 4 | WORK-151, WORK-152, WORK-171, WORK-155, WORK-156, WORK-157, WORK-173 |
| [WORK-165](agent-tasks/WORK-165.md) | Whole-task editing, preview and operational controls | 5 h / 5 | WORK-157, WORK-158, WORK-159, WORK-161, WORK-162, WORK-179, WORK-190, WORK-168, WORK-172, WORK-155, WORK-156 |
| [WORK-166](agent-tasks/WORK-166.md) | Event/run/attempt history and protected provenance views | 4 h / 4 | WORK-160, WORK-161, WORK-162, WORK-173, WORK-175, WORK-172, WORK-156 |
| [WORK-170](agent-tasks/WORK-170.md) | Maintained consumer composition and focused end-to-end proof | 2 h / 2 | WORK-169, WORK-173, WORK-175, WORK-174, WORK-179, WORK-165, WORK-166, WORK-190, WORK-168, WORK-162 |

`WORK-204` is the new additive compatibility leaf. `WORK-157` gains it as a prerequisite. Implementation review found that172's complete manual/cancel/recovery qualification requires158's admission and160's history backends; the supported task updates remove172 from158's prerequisites and add158/160 to172. All task identities, security obligations and accounting ancestry remain intact. Ingress/receipt authority remains part of158; CRUD-only evidence cannot complete172. The current table removes1hour/2attempts each from157 and160 for the approved source subset: product work60hours/66attempts, source repair2hours/4attempts and the original incremental restoration2hours/2attempts still total64hours/72attempts. These are shared task envelopes, never per-agent grants.

## Sequence and safe parallel work

1. Agree the explicit profile and allocate the shared amendment. Finish 204's compatible public/store/worker ports before native persistence or frontend integration relies on them.
2. 157 establishes explicit migration, trusted catalogs and coherent active revisions;158 adds complete durable admission with native ingress/receipt authority. Once160 supplies actual history,172 qualifies the complete current Task/manual/cancel/recovery grant matrix. No startup DDL or background side effects from construction.
3. Calendar159 component development and history160 can then progress independently;159 cannot close its FixedDelay native acceptance until160 supplies authoritative predecessor outcomes. Trusted catalog/participation UI175 can proceed against157's real port. Source edits may parallelize; builds sharing output, native fixtures and CIS mutations are serialized.
4. 161 integrates real native attempt entry into existing Jobs. 162 binds pending reconciliation, actual build compatibility and deployment drain;169 supplies RM04 handoff and original-outcome recovery. Calendar is central; no second app-side built-in producer.
5. 165 and166 connect the approved editor and separate history to actual ports. 170 composes the maintained consumer and the remaining cross-boundary proofs. It is a real consumer/delivery outcome, not a generic final testing sweep.

Runtime startup remains sequential: credentials and backend authority, trusted catalog, coherent adoption/reconciliation, then enabled producer/worker owners. Management's calendar never waits for self-bootstrap through RM07. Stop closes new admission first, then joins callbacks, scopes, outcome/outbox reporting and dependencies through existing barriers.

## Verification and checkpoints

- Use existing MSTest, opaque/lossless C#/TypeScript wire cases, CommonTesting, controllable time and real pooled PostgreSQL/RabbitMQ/HTTPS/process/browser fixtures. Add no test framework or parallel harness.
- Prove actual two-replica due arbitration, complete fan-out rollback, zero-run replay, quota settlement reservation, disable/cancel race orders, lost notification/restart rescan, original-operation outcomes, actual A/B artifact provenance and compatible checkpoint/recovery. Two DI roots do not prove two worker processes.
- Calendar units cover explicit zone validation, skipped/repeated local time, policy boundaries and FixedDelay predecessor rules. Real store tests cover cursor/atomicity; preview uses the same evaluator.
- Preserve actual known business rejection/cancellation versus transaction completion. No automatic callback retry by default, no retry charge for Busy/Deferred, no inference of rollback or physical termination from timeout.
- One representative hundreds-of-idle-definitions check covers bounded scans/history/progress/cached observations. No exhaustive Cartesian combinations, mutation/scanner/performance campaign, external deployment or release qualification.
- Checkpoint A: real calendar and application events atomically create exact pending runs across Management replicas. Checkpoint B: real managed worker dispatch, same-original recovery and drain/upgrade work. Checkpoint C: approved editor/history operate against the native backend with session/privacy/partial-recovery evidence. Keep checkpoints concise and retain failures.

## UI approval boundary

Reuse approved R07/R09 application context, human-readable names, collapsed Technical details, exactly Trigger/Job task tabs and separate history. Reuse current Save-version/Deploy composition; do not revive retired Configuration wizards. No repeated approval for accepted layouts or backend work. If implementation exposes a genuinely uncovered history/identity interaction or materially changes the approved editor, prepare only those concrete previews and obtain the existing screenshot approval before that visual implementation. No preview is needed merely to finish this plan.

## Shared resource admission — original approved amendment

Andrew approved **64 additional active hours and 72 logical attempts** on27November2026, including **two additional restoration hours andtwo restoration attempts**. That original amendment changed CIS-0030 from120h/128 to184h/200, with total restoration 5h/5; historical source/native/metadata costs and used attempts are preserved. The thirteen ordinary envelopes total 62h/70 and include every agent, already-performed RM10 intake, implementation, tests, docs and review. Resolve budgets through actual owner ancestry once; do not grant them again to each child/agent. CIS-0029's separate 48h/48 remains unchanged; the containing sum becomes 232h/248 without resetting either history.

Keep the existing physical **6GiB** ceiling and64MiB reserve, with Docker at most2GiB inside that pool. The original planning-intake sample left84,210,206 bytes above reserve, insufficient for its proposed graph/build/native forecasts. That historical preparation required exact settled-scratch inventory and narrow hash-verified cleanup under existing delegated ownership; preserve source, user files, reports, recovery evidence and unknown ownership. Do not infer free capacity from an idle process or delete historical material during planning. If bounded headroom cannot be established, stop that dependent launch and present the exact storage exception; never raise the ceiling implicitly.

No new runtime/tooling package is proposed. Keep Node24.16/npm11.12.1, SDK10.0.401/runtime10.0.12 and existing image/source mappings. Production Scheduler requires an explicit positive deployment logical quota; this plan selects no live database or deployment quota. Focused isolated fixtures choose finite test quotas inside the shared physical allowance.

## CIS reconciliation and limits of evidence

The feature-repository intake preview rejected reclassifying this sole authority repository as a participant; no registry/source mutation occurred. Use the already imported source, approved outcome and existing task-organization path. This is not a reason to create another product repository or rewrite global product baselines.

CIS reports product business/technical direction Active/current. Its unrelated global wizard still has foundation/dictionary review gaps; retain those without a product-wide tooling campaign. The existing graph is stale (59,743 nodes/347,748 edges at intake; context.db 1,079,992,320bytes). Bounded graph queries are navigation evidence only and are checked against actual source. A full rebuild is not admitted into 84MiB headroom. Preserve diagnostics and refresh the graph only after bounded storage admission; no complete semantic coverage or fresh graph is claimed.

The user has approved and CIS has recorded the amendment. WORK-204, WORK-157, WORK-158, WORK-159 and WORK-160 are Complete after the qualified source repair, supported allocation and focused native verification. WORK-158 retains 25 distinct passing checks. [Calendar verification](rm10-work159-verification.md) records 23 and [history verification](rm10-work160-verification.md) records 379 distinct passing checks, with original failures, unchanged-result reuse, actual cleanup and component evidence limits retained. WORK-172 and WORK-161 are Complete: 493 and 128 distinct passing checks respectively. [Worker verification](agent-tasks/WORK-162.md) records 166 distinct passing checks; [participation inspection verification](agent-tasks/WORK-175.md) records 1,007, including the real production Portal/browser journey. Both tasks are canonically Complete. WORK-169 uses WORK-110; WORK-165 and WORK-166 share WORK-100-BACKOFFICE. The cancelled WORK-150 pool remains untouched. Supported delegated distributions move only unused capacity within the unchanged amendment; source estimates and actual native/metadata journals remain additive. WORK-169 now qualifies the optional callback-entry fact, conservative unresolved-entry reservation, durable delivery and actual process continuity. WORK-165 and WORK-166 are now Complete after their current native editor, retained-settings-proof and history browser cases, strict SQL/Operations/Audit parent checks, source review and joined cleanup. Their exact records are `.cis/local/scheduler-intake/work165-final-results-20261128.json` and `work166-final-results-20261128.json`; earlier failed batches remain retained. WORK-169 is Complete with its distinct native process record and explicit unchanged-row reuse. WORK-170 now has focused qualification complete:17 maintained-example cases plus two distinct native cases pass, and the current unchanged-input/source assessment is recorded in `.cis/local/scheduler-intake/work170-final-results-20261128.json` and `work170-current-reuse-v1-20261128.json`. The passing whole idle case remains in its original mixed1pass/1fail report; CountryData passed separately1/1 with its strict guard. No synthetic green two-case report is claimed. The exact native source is `work170-native-source-v3-20261128.json`; owned processes/containers/volumes have joined/been removed as recorded. One actual CountryData child qualifies the maintained central-calendar/custom-event/two-Task/checkpoint composition; WORK-169 supplies the distinct A/B proof. No required implementation or focused-verification issue remains; canonical WORK-170 closeout is Complete with preserved accounting and no queued successor. Retained HEAD or screenshot approval alone does not identify the current qualified candidate. Schema integration, builds, native checks and CIS mutations remain serialized. A descendant cannot bypass its accounting parent's limit. No push, merge, release, live database access or infrastructure deployment is included.

## Planning checks completed

### WORK-170 closeout resource decision

The maintained CountryData recipe and native fixtures are implemented and
independently reviewed. The current CountryData and Integration Release builds
pass with zero warnings/errors;17 affected example cases pass with a strict
report check. Both required native cases now have passing complete observations:
the unchanged idle case from its original mixed report and CountryData from its
separate1/1 report. The strict CountryData guard and four scoped format checks
passed; current inputs/reuse and joined native cleanup are recorded in
`.cis/local/scheduler-intake/work170-final-results-20261128.json`. No required
qualification issue remains. Canonical WORK-170 closeout is Complete;
the supported CLI completion receipt and post-close owner status establish that transition. The earlier physical-admission
refusal and all failed executions/costs remain retained, with no storage increase.

At the amendment checkpoint, performed shared source/review effort was
conservatively3.32h against the initial
2.75h forecast: CountryData 1.80h, idle/review 0.47h, independent map/native/docs
review 0.70h and controller 0.35h. That correction is additive to retained costs;
actual build and CIS metadata time remains additional. Eight measured-unused
minutes were redistributed from the completed frontend owner, preserving all
history and shared totals. Before the amendment below, the ordinary allowance
could not cover the remaining bounded native checks and closeout. Protected
restoration remains untouched.

Andrew Spiteri approved decision
`USER-RM10-WORK170-CLOSEOUT-2H-20261128`, adding **two active hours** for this
existing task only. CIS has applied the authorization and allocation:
`.cis/local/scheduler-intake/work170-approved-amendment-result-v1-20261128.json`,
recorded `2026-11-28T17:23:55.4642556+00:00`, confirms
`nativeAllocationApplied:true`, authorization history entry 4, the unchanged
authorization ID and digest
`sha256:bc16c422ded907efc931a437e7dd2c0c380a399e0f59037598eec297436c5558`.

The current combined CIS-0030 limit is **186h / 669,600 seconds**; its consumer
share is **184h**, and the existing CIS-source subset remains **2h**.
WORK-110 is **69,840 seconds**, increased from 62,640. All attempts remain
unchanged (200 combined, 196 consumer, 12 for WORK-110; the current logical
attempt there remains 2), as do five restoration hours/five attempts, shared
6GiB storage/64MiB reserve, Docker's 2GiB subset, roots, controllers, other
allocations, prior costs and retained overrun. The dated November 27 narrative
and original 184h limit above remain history; this explicit applied decision
supersedes only that earlier time ceiling.

The amendment includes bounded required corrections, actual cleanup, strict
reports, source/reuse checks, final map/docs and native task/accounting closeout.
It grants no accepted-adoption rerun, reopening of completed owners, push, merge,
release or live deployment. The exact proposal remains retained at
`.cis/local/scheduler-intake/work170-closeout-amendment-proposal-v1-20261128.json`,
SHA-256 `1ad51cdeb9c9b3f46b739bf72072fa245cdde1ae2632f01619c66f4b3a4363a4`;
it is now the historical proposal behind the approved and applied amendment.

Supported CIS task add/update and final plan validation pass with zero errors or
warnings. The forty acceptance owners and resource arithmetic were checked; local
links resolve. Existing completed contracts/statuses, parent accounting links,
source specification, actual authorization/allocation and user launch settings
were mechanically compared with the baseline and remain intact. Three source-aware
planning reviews corrected scope ordering, finite recovery representation, task
handoffs and stale prerequisite prose. A separate context-limited model reader
understood the handoff; this is not human usability or native execution evidence.

Graph navigation remains stale: the Management query found four bounded candidates
including the exact service key `cislib::component::CIS.Management.Service`; the
three-row broad dispatcher result was truncated and contained test symbols. The
actual dispatcher was verified directly in its source instead of treating that
partial graph match as a complete runtime/caller analysis. No graph refresh, cleanup,
module implementation, build, test, push or merge was performed by that original planning intake. The approved implementation continuation records its own actual source, cleanup and native results separately.


Final closeout is retained in ".cis/local/scheduler-intake/work170-closed-outcome-20261128.json".
The immutable qualification record keeps its earlier closeout-pending checkpoint;
the later native completion receipt establishes WORK-170 Complete. All executable
leaves are Complete or Cancelled; provenance parents remain Decomposed. No
successor is queued. The approved closeout source/controller/all-agent effort is
conservatively recorded as one additional shared hour; exact native and CIS
metadata time remains additive. Prior costs, two used WORK-110 logical attempts,
original authorization history, storage and restoration are preserved.
