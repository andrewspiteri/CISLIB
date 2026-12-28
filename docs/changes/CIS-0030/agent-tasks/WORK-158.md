---
title: "WORK-158 Implement atomic event fanout, manual admission and protected receipts"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-158
parent_id: WORK-090
category: backend
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-090"
instance_key: "outcome:fcf04f4afa97440cbe4d020f4da12964"
depends_on: ["WORK-157"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["scheduler","integration"]
authorization_scope_basis: "sha256:863de17fd48f27a908f1eba856cac69a92a5a59b5b2824eb3eac640d7c236270"
---

# WORK-158: Implement atomic event fanout, manual admission and protected receipts

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Implement atomic event fanout, manual admission and protected receipts

## Acceptance criteria

- [x] Implement authenticated programmatic event submission, authorized original receipt lookup and task-specific run-now over one original Management transaction. Check prior identity before new selection, compare immutable semantic digest, retain zero-run receipts and original selected run set across edits/pause/replay. Validate complete active task/mapping/resource/configuration capsules, deterministic trusted transformations including calendar-local-date, exact native source/target scope and all byte/fanout/quota/settlement reservations before commit. Commit every selected run, receipt and bounded existing outbox intent atomically or none; producer acceptance may redact unauthorized target identities/counts. Manual execution targets exactly one enabled authorized task, never shared trigger siblings. Serialize task disable/pending cancel with attempt admission; unknown never becomes noncommit or another-key work. Owns RM10-AC02, RM10-AC08, RM10-AC09, RM10-AC10, RM10-AC11, RM10-AC13, RM10-AC14, RM10-AC20, RM10-AC21, RM10-AC24, RM10-AC25, RM10-AC31.

## Targeted validation

- [x] Use two real Management roots/SQL authority to exercise identical/conflicting duplicate, zero-run replay after enable/edit, source pause, invalid selected mapping, exact64 fanout and combined-byte/capacity boundaries, known noncommit/uncertain commit recovery, both disable/cancel admission orders and redacted authorized receipt disclosure. Document source responsibility and original identities. Include meaningful focused native/unit or browser checks for this implementation, affected documentation, and proportionate independent review; preserve failures and actual joined cleanup. Do not turn authored tests or reused evidence from different source bytes into a pass. Verify this owner consumes the declared completed foundation prerequisite (WORK-157); real ingress and receipt native authority remain part of this owner and final WORK-172 cross-action qualification follows the actual admission/history backends. Do not use a fake backend to satisfy WORK-172 or weaken native authorization. Verify it and keeps the original parent accounting pool; broad provenance containers are not early completion prerequisites.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |

| Native event/manual foundation |25 distinct checks passed:8 pure and17 native; clean pinned Release build, scoped format verification and joined cleanup. Initial failures remain retained; valid unchanged cases reused. | [Verification](../rm10-work158-verification.md) |
| Independent source review | Cleared original transaction, native authority/privacy, reservations, protected compact receipts and explicit migration; later worker/history qualification remains separate. | [Focused review](../rm10-work158-review.md) |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=3896; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:8090fbb44ecd2074405ce1901244fcb28ef6a6c0dab6c768a7d224b01078e928 |
