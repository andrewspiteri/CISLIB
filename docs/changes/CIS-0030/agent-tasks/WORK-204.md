---
title: "WORK-204 Reconcile RM10 v1.1 portable contracts and bounded compatible discovery"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-204
parent_id: none
category: contract
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: null
instance_key: "outcome:4c4db269bc7349ff9f81641faa5fe5aa"
depends_on: ["WORK-151","WORK-152"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["capability-contracts","scheduler","integration","portal"]
authorization_scope_basis: "sha256:837bde8c8dced6e60d69db080d43f0a1a2792f57ba6ca0c6bbb0073c45494e34"
---

# WORK-204: Reconcile RM10 v1.1 portable contracts and bounded compatible discovery

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Reconcile RM10 v1.1 portable contracts and bounded compatible discovery

## Acceptance criteria

- [x] Own the additive contract delta identified in rm10-contract-reconciliation.md without rewriting completed WORK-151/152. Preserve old v1 clients and their64-entry responses; agree and implement explicit bounded extended discovery rather than truncation or an SDK-only limit raise. Specify complete installed-handler inventory, exact active task snapshots, business outcome and occurred/received report facts, captured instance labels, original-effect provenance, and authorized inherited identity metadata. Preserve all existing API/constructor/substitute contracts. Implement only after the shared approved RM10 profile and recorded resource amendment are admitted; this Draft task grants no execution authority. Covers RM10-AC32, RM10-AC35, RM10-AC36 and supports the full40-case map. Approved P14 distinguishes64 ordinary execution/continuation records from one pre-reserved bounded terminal-only Recovery record. At ordinary cap, fresh authorized read-only original lookup and late terminal evidence remain possible; preserve all original history and actual resolving-worker provenance, permit no unrecorded callback/continuation or new business start, and do not reuse an old attempt identity.

## Targeted validation

- [x] Include compatible old-client and new-profile discovery tests, false support advertisement, exact bounded pages/cursors/current principal, denied/malformed/lossless CSharp/TypeScript/conformance cases and useful public CommonTesting substitutes. Keep implementation/tests/docs/review together; no new runtime package/framework or claim of native scheduling from codec tests. Task budget and whole-outcome checkpoints are proposed in rm10-implementation-plan.md. For P14, test only the portable65-record representation, bounds, distinct business-attempt count, terminal-reconciliation role/provenance and lossless compatible codecs in this leaf. Actual63/64 store/commit/interruption/resolver proof belongs to160 and full worker integration162/169; those dependents are not completion prerequisites for204. User adopted the profile; storage and owner admission still precede native work.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |

| Compatible contracts and real discovery | Passed | [371 C# cases,302 TypeScript cases,15 native discovery cases; scoped formatting, review and retained failures](../rm10-work204-verification.md). Native Scheduler store/calendar/worker proofs remain with dependent tasks. |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=3685; failed=389; possibleTokenSavings=591; ledgerDigest=sha256:f96e7a4db50cbcfb06545cbfe8bb852e6c1131aa5309386a8a8b8121ac2b0f33 |
