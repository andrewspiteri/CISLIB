---
title: "Configuration obligation reconciliation"
type: contract-reconciliation
status: draft
change_id: CIS-0030
cis:
  stable_id: cislib:change:cis-0030:configuration-obligation-reconciliation
---

# Configuration obligation reconciliation

Prepared 27 November 2026 from the canonical plan, retained source and sanitized
evidence. The preparation snapshot below preserves the proposed dispositions;
the final checked record is appended after supported lifecycle operations.

The user requested reconciliation of older canary/adoption requirements with
the approved simplified Configuration screens and closure of completed records.
The [bounded continuation](configuration-followup-plan.md) retains the existing
120-hour/128-attempt shared allocation, restoration reserves and physical
6 GiB ceiling. This reconciliation adds no runtime pin change, execution pool,
Scheduler implementation, push, merge, release or new approval record.

## Accepted replacement and retained semantics

The [R09 decision](r09-user-approval.json) approves a single Configuration page:
immutable saved versions, a clear deployed marker, Save version, and explicit
Deploy of any retained version, including rollback. The user's later instruction
that the diff must be against the deployed version is retained in completed
WORK-191. It supersedes only WORK-190's earlier arbitrary-comparison phrase.
The comparison remains collapsed by default and read-only.

This replaces the normal canary/promotion/publication/release/assignment screen
sequence. It does not assert that the old complete-map canary wizard passed its
authored acceptance. The native whole-map contract remains authoritative:
Deploy reviews replacement of targeting, uses exact references and fresh
preconditions, preserves distinct original operations, and advances generation
for rollback without changing immutable history. Targeted maps are not silently
presented as one universally deployed release.

The [Instance status decision](instance-status-user-approval.json) changes
presentation, not the meaning of observations. The approved table has Instance,
Configuration version in use, and Status, with the existing panel and collapsed
diagnostics. Actual desired, currently applied and historical successful
references remain distinct. Fresh supported observations may establish Up to
date, Pending, Needs restart or Failed. Stale, offline, missing or unsupported
observations remain explicit and cannot establish current convergence. A loaded
page is never a full-fleet success claim. Existing `/adoption` paths remain
compatible. No status read grants execution, restarts an instance or performs
business adoption.

## Canonical record dispositions

The preparation states below were read from `plan.json`; proposed terminal states are
conditional on their stated evidence and checked transition. Started contracts,
scope bindings, task identities and consumption are not rewritten.

| Record | State when prepared | Proposed disposition and required basis |
| --- | --- | --- |
| WORK-181 | InProgress | Cancelled as the superseded canary/pin-preserving wizard. Link the explicit R09 replacement, WORK-190/191 and this reconciliation. Retain failed native attempts and all source/evidence; do not call the original wizard Complete. |
| WORK-180 | Complete | Preserve its completed bounded binding-history/adoption-read contract, results and costs. Cancellation of its historical parent does not invalidate this useful delivered child. |
| WORK-167 | Decomposed | Cancelled after recording child dispositions: WORK-180 remains Complete and WORK-181 is superseded. Its whole-map wizard acceptance is not satisfied merely because its children have terminal dispositions. |
| WORK-168 | InProgress | Remains eligible for completion of compatible truthful observation semantics, independently of the removed wizard. Complete only after the current mixed-state, paging, desired/history, session/map/delay evidence, documentation and independent review are accepted. |
| WORK-190 | InProgress | Complete only after current R09 behavior and required correction evidence are accepted, review ownership is settled, and the expired manual fixture's actual cleanup/accounting are recorded. Preserve the started contract and reference WORK-191's narrower comparison replacement. |
| WORK-191 | Complete | Preserve its completed deployed-only comparison contract, supporting evidence and automatic tool-usage snapshot. Do not reopen it or manufacture a second human decision. |
| WORK-150 | Decomposed | Cancelled as the historical rollout container after its children have honest dispositions and its remaining execution/accounting ownership has drained. Its original canary-bearing criteria must not be reported Complete. Retain its original pool and consumption. |
| WORK-192 / WORK-193 | InProgress | Native diagnosis/coverage outcomes remain pending in this proposal. Neither authored tests nor earlier passing reports establish their completion. |
| WORK-194 | Draft | Start only through the supported lifecycle after its declared WORK-192/193 prerequisites are resolved. Complete only after the actual reconciliation, checked dispositions, current verification/review and snapshots are recorded. |

This is scoped Configuration closeout. It cannot complete the overall RM-09/RM-10
portal, Scheduler runtime, whole acceptance catalogue or external deployment.

## Evidence retained and current qualification boundary

[Configuration testing](configuration-testing.md) records the preceding
131 focused checks and four successful guarded native reports containing
12 distinct selected cases (3+2+6+1), zero skipped. These include exact Save
originals, release conflict continuation, Deploy/pin replacement/conflict/lost
delivery/rollback, metadata-only versus readonly authority, original first
version, host/backend boundaries, and the read-only historical Instance status
case. Their C# parents checked native state and actual cleanup; they are separate
executions, not one invented green suite.

The exact older candidate and handoff manifests remain separate from the
accepted [follow-up qualification](configuration-followup-verification.md). Earlier failed batches, native `0xC0000409` terminations,
Next close-wait red evidence and interrupted target journeys remain failures.
The supported Next response-close correction does not diagnose the distinct
Windows serving failure. WORK-192 must retain its actual result and current
runtime identity; this document changes no pin or failure policy.

WORK-193 adds current browser qualification for predeployment creation,
Shared-reference-only differences and storage/session boundaries. Its status
continuation uses real native registration/session/report admission, actual
wall-clock stale residence, current fresh mixed reports, two bounded pages,
desired versus accepted/history details, controlled delivery boundaries and
read-only Configuration/native-report fingerprints. All four current native
cases passed, with strict report guards and independent source/hash/evidence
review. Existing backend and
pure checks remain separately attributed; they cannot be relabelled browser
results. No new UI controls or fabricated production rows are introduced.

## Expired review ownership

The latest review control directory is
`.artifacts/management-portal/CIS-0029/WORK-006/rm09c-configuration-review-20261127-011840`.
Its actual execution owner is CIS-0030/WORK-190. Reading its sanitized receipts
establishes:

| Receipt | Actual observation | SHA-256 |
| --- | --- | --- |
| `status.json` | Closed; stop reason expired; visible browser closed; host exited/stopped, stdout/stderr/IPC/native join, issuer close and issuer-socket drain all true. | `5c2ca4156facb6e8b1db4e63f01d0261b7e92870c898ad8676a5aa623507ebd5` |
| `fixture-cleanup.json` | `fixtureOwnersDisposed=true` at `2026-11-27T01:49:20.9815557+00:00`; records per-test Management/schema/role/private-key owner settlement. | `a6a81de28a786bb98ca596cd8ca7e424dab36fe2b873e52fc2a5d3fbf2932bcc` |
| `runner-complete.json` | Exit 0 at `2026-11-27T01:49:22.8887673+00:00`; `testProcessAndAssemblyCleanupJoined=true`, including the assembly-owned integration service lifetime. | `69e8ee6bdb307dc176966394ef12d04fe48da7275e1c1979439e4d7075b86c00` |
| `test-results/manual-review.trx` | Total/executed/passed 1; failed/error/timeout/aborted/not-executed 0. | `1c4609aaf0edc3f9c728f4161e56a44372e63acfdedc5b064eab9b01300fe46f` |

The Node-written `fixtureCleanupComplete=false` predates parent disposal; use
the later C# and runner receipts for final parent/assembly settlement. The
separate authenticated continuity read passed after 131,168 ms without taking
over the user's session. It is a bounded continuity observation.

At preparation, both local live-session pointers still said `ready`. They now
say `closed`, derived only from the exact verified receipts. Their original
snapshots/hashes and owner/cost references remain in
`.cis/local/testing/rm09-completion/manual-closed-reconciliation-20261127.json`.
The `02:49:17.869+01:00` expiry is the same instant
as `01:49:17.869Z`; do not introduce a fictitious timezone correction or change the
lease. The review URL is closed. No new live review or credential access is
needed for this administrative action.

## Supported Draft dependency updates

Only WORK-165 and WORK-170 are proposed for executable-contract updates; both
remain Draft. The complete supported inputs are
[`configuration-closeout-WORK-165.json`](task-inputs-supported/configuration-closeout-WORK-165.json)
and
[`configuration-closeout-WORK-170.json`](task-inputs-supported/configuration-closeout-WORK-170.json).
They derive from the current canonical plan rather than older reconciliation
inputs that still refer to decomposed WORK-177.

Each input replaces only the obsolete WORK-167 dependency with WORK-190 and
changes that same reference in validation prose. Existing WORK-168 remains once.
Every other exact dependency, title, scope, path, acceptance criterion, category,
complexity and assignee is retained. Historical references to WORK-164/WORK-163
elsewhere in validation prose are outside this narrow update; these inputs do
not rewrite other Scheduler decomposition history. Draft update preserves the
existing task ID, parent, instance key and work owner through the supported
command. It does not start, complete or cancel any Scheduler work.

All other future Scheduler drafts and accepted R07 designs remain intact,
including WORK-157/158/159/160/161/162/165/166/170/172/175. The
[Scheduler reconciliation](scheduler-contract-reconciliation.md) and its genuine
backend/history/activation/compatibility gaps remain applicable.

## Controller sequence after evidence is ready

The current source supports `Draft`, `InProgress`, `Complete`, `Cancelled`,
`Deferred` and retained `Decomposed`; it has no `Superseded` status. Use
`Cancelled` with replacement provenance for the superseded work. Historical
cancellation validates retained scope without granting new execution or
pretending current completion gates passed. A nonmetadata update of a started
task is rejected; completed contracts are preserved.

From the repository root, the delegated controller can apply the two inputs:

```text
cis plan task update CIS-0030 WORK-165 --input docs/changes/CIS-0030/task-inputs-supported/configuration-closeout-WORK-165.json --actor Codex --reason "Replace superseded canary-wizard prerequisite with approved R09 Configuration delivery; retain Instance status and all Scheduler scope" --format json
cis plan task update CIS-0030 WORK-170 --input docs/changes/CIS-0030/task-inputs-supported/configuration-closeout-WORK-170.json --actor Codex --reason "Replace superseded canary-wizard prerequisite with approved R09 Configuration delivery; retain Instance status and all Scheduler scope" --format json
```

Run `cis plan validate CIS-0030 --format json` before and after actual changes.
Once each record's evidence, dependencies, native ownership/accounting,
documentation and independent review are settled, use
`cis plan task transition CIS-0030 <task-id> --status <state> --actor Codex --reason <record-specific-reason> --summary --format json`:

1. Resolve WORK-192/193 on their actual outcomes; start WORK-194 only when its
   prerequisites permit. A passing unrelated run is not diagnosis completion.
2. Apply the two eligible Draft dependency updates. Record explicit replacement
   reasons when cancelling WORK-181, then WORK-167; keep WORK-180 Complete.
3. Complete WORK-168 and WORK-190 only after their compatible current evidence
   and ownership obligations are accepted. Preserve WORK-191 Complete.
4. Cancel WORK-150 after the retained children and parent accounting have their
   stated dispositions. Do not complete it as a delivered canary wizard.
5. Complete WORK-194 only after validating the actual final canonical states,
   dependency updates, evidence/remaining-work record and independent review.

Ordinary Complete transitions snapshot actual sanitized CIS tool-usage counts
into the task and `verification.md`; do not hand-author those snapshots. Existing
engineering-default applicability is retained, with no invented retrospective
coverage, mutation, provider-run or review campaign. Required current UI,
checklist, source, evidence and readiness gates still apply. Stop a refused
transition and resolve its real error; do not edit canonical status fields or
self-approve human design records to bypass it.

## Final checked reconciliation —27November2026

Supported CIS operations have now recorded these actual states:

| Record | Checked state | Disposition |
| --- | --- | --- |
| WORK-168,WORK-190 | Complete | Compatible status and R09 acceptance qualified; actual finite review owners settled. |
| WORK-180,WORK-191 | Complete, preserved | Useful delivered native read and deployed-only diff contracts retained. |
| WORK-181,WORK-167,WORK-150 | Cancelled | Superseded wizard/containers, with explicit R09 replacement provenance; original unmet criteria are not marked delivered. |
| WORK-192,WORK-193,WORK-195 | Complete | Current diagnosis/approved runtime mitigation and browser boundaries accepted with actual tests, strict reports and independent review. |
| WORK-165,WORK-170 | Draft | Only obsolete167prerequisite and same validation reference replaced by completed190;168retained once and every other future Scheduler contract/dependency preserved. |
| WORK-194 | Complete | Supported final transition passed after reconciliation, checked dispositions, pointer receipts, validation and independent review; CIS recorded the actual tool-usage snapshot. |

The final plan validation passed after these changes. Both manual pointers are
closed and their original ready snapshots/hashes remain preserved. An independent
read-only review verified every state/dependency, all four unchanged source
receipt hashes, both pointer histories and the retained future Scheduler drafts,
with no required finding. Neither cancelled container was rewritten as Complete.

The separate Node-only exception was explicitly approved, recorded and
conditionally applied under its own scope. It does not change the reconciliation
history or broaden remaining Scheduler implementation. See the
[actual verification](configuration-followup-verification.md) and
[bounded runtime conclusion](windows-node-fastfail-diagnosis.md).

The ordinary resource snapshot at
`.cis/local/testing/rm09-completion/configuration-followup-resource-snapshot.json`
retains6323636569 counted bytes including Docker, beneath6442450944 with the
67108864-byte reserve protected and51705511bytes of additional headroom.
Logical attempts92remain below128with3protected for restoration; old failures,
costs and reservations were not reset. All agents, source estimates, metadata,
native work, documentation and review share the same limits.

Future Scheduler tasks157–162/165/166/170/172/175remainDraft. The whole RM09/RM10
outcome remains open. No push, merge, release, new live review, policy adoption,
test framework or infrastructure deployment was performed by this continuation.
