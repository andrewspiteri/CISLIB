---
title: "WORK-207 Repair Scheduler attempt authority and unknown-entry retry accounting"
type: agent-task
status: Draft
task_status: InProgress
task_id: WORK-207
parent_id: none
category: implementation
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: null
instance_key: "outcome:190d72317c8a474393c6c9786173c564"
depends_on: ["WORK-205"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["scheduler","integration"]
authorization_scope_basis: "sha256:9a0afa559a40625a83b24aad4b55a783f760ea367036606145781afa0836f345"
---

# WORK-207: Repair Scheduler attempt authority and unknown-entry retry accounting

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Repair Scheduler attempt authority and unknown-entry retry accounting

## Acceptance criteria

- [x] Correct request sections1and2: late original noncommitted settlement/progress updates attempt facts without overriding its successor or scheduling retry; preserve valid late committed original evidence. Unknown callback entry consumes captured retry responsibility conservatively; explicit false alone gets the no-entry exemption, with monotonic clarification and no terminal reopening.

## Targeted validation

- [x] Existing real PostgreSQL fixtures cover late failed/cancelled/progress after successor, successful successor commit, stale retry suppression, valid late commit, retry None/max2 with unknown entry, explicit no-entry exemption, replay and later clarification. Include docs/scoped formatting/review and actual counts under shared approved limits.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| PostgreSQL persistence/history selection | 38 passed, 0 failed, 0 skipped. Covers successor authority, captured retry/backoff, unknown/false/true clarification, original producer/resolver provenance, bounded 64+1 history, retention and paging. This shared selection includes the two WORK-212 inventory cases and two earlier HTTP authority rows. | `.artifacts/management-portal/CIS-0030/WORK-207/rm10-corrections-persistence-tests-v2/results/focused-persistence.trx` and sibling `native.log` |
| Later closed-original authority and exact replay | All 3 current HTTP rows passed: fresh live entry denied, accepted sequence-2 receipt replay before/after closure, and first retained entry after explicit native closure. Checks changed-digest/wrong-owner refusal, native report cursor 0 versus admission body sequence 1, one business charge and interrupted/outcomeUnknown projection. | `.artifacts/management-portal/CIS-0030/WORK-208/rm10-corrections-retained-process-v3/results/retained-process.trx` and sibling `native.log` |
| Shared-result accounting and limits | The later receipt has 4 passing cases: these 3 HTTP rows plus WORK-208's one real process case. It supersedes the earlier HTTP rows; these overlapping selections are not additive distinct coverage. Failed predecessors, costs and source-review history remain retained. No full platform or release qualification is claimed. Canonical lifecycle remains InProgress under the separate foundation closeout hold. | `../rm10-focused-correction-plan.md`; `../rm10-focused-cis-closeout.md` |
