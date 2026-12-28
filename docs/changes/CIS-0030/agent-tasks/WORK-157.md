---
title: "WORK-157 Implement qualified scheduler persistence, trusted catalog and coherent active revisions"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-157
parent_id: WORK-090
category: backend
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-090"
instance_key: "outcome:c54499a8c8cc4c4cbcf8dd3ddda3ab61"
depends_on: ["WORK-151","WORK-152","WORK-171","WORK-154","WORK-204"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["capability-contracts","configuration-portal","intake-design","integration","portal","scheduler"]
authorization_scope_basis: "sha256:5fc37ab5dab47c5e5f3ed43230748abbdf1462432a62b121ba03fa56b6063787"
---

# WORK-157: Implement qualified scheduler persistence, trusted catalog and coherent active revisions

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Implement qualified scheduler persistence, trusted catalog and coherent active revisions

## Acceptance criteria

- [x] Extend the one Management PostgreSQL authority through explicit versioned migration/readiness and optional scheduler backend companion. Persist trusted immutable definition/configured-trigger/task revisions, logical identities, desired/active references and bounded execution capsules with positive configured quota; normal startup does no DDL and unselected consumers stay compatible. Apply trusted catalog conflicts and guarded task preview/promotion using exact original Operations/Audit conventions and RM08 publication/release/assignment/owner-adoption. Prior active revision remains until coherent promotion/disable; shared changes visibly revalidate every affected task against current preconditions without overwriting edits. Definitions are passive; unsupported mapper/editor/identity/contract blocks activation. Preserve exact names/IDs and configuration ownership; no arbitrary executable handler creation. Owns RM10-AC01, RM10-AC02, RM10-AC03, RM10-AC11, RM10-AC12, RM10-AC13, RM10-AC27, RM10-AC28, RM10-AC29, RM10-AC31, RM10-AC35, RM10-AC40. RM10 continuation reconciliation: reuse the optional scheduler backend companion and explicit v4 migration; preserve exact active snapshot ownership, inherited identity and original-effect provenance under the reviewed204 contract delta. Protect scheduler settings/identity/capsule references from RM08 and registration cleanup. See rm10-contract-reconciliation.md; profile/resource amendment is approved; actual storage and eligible owner admission still precede native work.

## Targeted validation

- [x] Prove explicit migration from retained schema, startup read-only readiness, trusted version conflicts and exact target authorization. Run native guarded active-revision/shared-edit/adoption/ETag races and original operation replay/Audit rollback cases. Reserve shared schema edits to this owner; document options, transaction/lock order, adoption boundaries and migration. Include meaningful focused native/unit or browser checks for this implementation, affected documentation, and proportionate independent review; preserve failures and actual joined cleanup. Do not turn authored tests or reused evidence from different source bytes into a pass. Use only the canonical prerequisites (WORK-151, WORK-152, WORK-171, WORK-154, WORK-204); decomposed provenance containers are not additional early completion gates. Preserve accounting ancestry and historical consumption. A recorded shared resource amendment adds capacity once at the resolved owner, not separately to every child or agent. Reuse the approved layouts and existing fixtures; preserve old v1 discovery while the complete installed inventory uses the explicit compatible extended profile. Record real migration/authority/epoch/retention and false-support tests in this leaf.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |

| Qualified current-primary foundation | Passed59 distinct cases:16 pure,30 unchanged SQL,13 corrected Activation; zero unresolved failures/skips, clean pinned Release build and scoped format verification. | [Actual results, reuse basis, failures, cleanup and accounting](../rm10-work157-verification.md) |
| Independent review | Cleared primary composition, additive strict schema12 migration and Scheduler-only constant correction. | [Persistence/current-primary review](../rm10-work157-review.md), [service/original-operation review](../rm10-work157-service-review.md) |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=3872; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:594c4a34528f879e06490c7ded8c60c11281f6f1af83471d2540a05e766fa659 |
