---
title: "WORK-172 Qualify Scheduler Task action and recovery grants"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-172
parent_id: WORK-153
category: security
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-040"
instance_key: "outcome:0726210d042c4a67b2c6279e299d2712"
depends_on: ["WORK-151","WORK-152","WORK-157","WORK-158","WORK-160"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["capability-contracts","portal","integration","scheduler"]
authorization_scope_basis: "sha256:837bde8c8dced6e60d69db080d43f0a1a2792f57ba6ca0c6bbb0073c45494e34"
---

# WORK-172: Qualify Scheduler Task action and recovery grants

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Qualify Scheduler Task action and recovery grants

## Acceptance criteria

- [x] Preserve the unfinished WORK-153 Scheduler Task/manual/cancel action eligibility and exact native resource authorization obligations: current stored target checks, same-resource write plus original-result recovery bundles before submission and replay, independent recovery reauthorization, hidden target/count/cursor protection and truthful unsupported optional backends. The user-approved RM10 implementation now owns these native obligations; qualify them against the real admission/history backends after they exist. Preserve RM10-AC02/08/14/21/24/29/30 and related original RM09 action obligations without claiming delivery.

## Targeted validation

- [x] The real selected Scheduler backend must establish exact Task/manual/cancel grant behavior, wrong-resource or revoked recovery refusal, original result and native Audit/transaction facts, and unsupported-discovery honesty through existing native fixtures and independent review. Keep this leaf pending until its actual prerequisite backends qualify; CRUD-only checks are not completion evidence for manual/cancel/recovery obligations. Preserve the existing WORK-040 accounting ancestry; distribute only a recorded shared increment once, without resetting historical consumption or creating another pool.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Focused administration qualification | 493 distinct passes, including six real-provider cases; zero required failures/skips | [Existing route/grant record](../rm10-work172-route-grant-outline.md); `.cis/local/scheduler-intake/work172-final-results-20261128.json`; current pinned builds, scoped format, strict reports, independent review and actual container cleanup. |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=3974; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:976c7608b9aed37f81982e1f5cd1704abe44b531370d229d1c6877cecfa70a5b |
