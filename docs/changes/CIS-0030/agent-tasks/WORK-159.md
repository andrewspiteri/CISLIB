---
title: "WORK-159 Implement authoritative calendar evaluator and bounded replicated production"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-159
parent_id: WORK-090
category: backend
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-090"
instance_key: "outcome:280a9dcb3dde4be79a9d574792477a64"
depends_on: ["WORK-157","WORK-158"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["scheduler","integration"]
authorization_scope_basis: "sha256:863de17fd48f27a908f1eba856cac69a92a5a59b5b2824eb3eac640d7c236270"
---

# WORK-159: Implement authoritative calendar evaluator and bounded replicated production

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Implement authoritative calendar evaluator and bounded replicated production

## Acceptance criteria

- [x] Implement one pure BCL evaluator shared by authoritative preview and Management calendar production for FixedDelay/Daily/Weekly. Validate IANA zone, Skip invalid local times and OnceAtEarlierInstant repeats, explicit missed policies/defaults and bounded chronological catch-up. In one qualified transaction atomically arbitrate due instant/event/run set/progress across replicas, with canonical instant identity independent of revision. Active boundary changes supersede unadmitted old backlog honestly; unchanged pause/resume retains cursor. FixedDelay has exactly one designated TaskId/predecessor/successor, completion-relative timing, explicit immediate/Continue choices and default terminal pause; unresolved predecessor never advances and manual runs never advance it. Use existing sequential Management readiness/lifecycle with at most100 due records per yielding batch; no self-bootstrap cycle, per-trigger thread, unbounded ticks or poll history. Owns RM10-AC04, RM10-AC05, RM10-AC06, RM10-AC07, RM10-AC13, RM10-AC34. Completion of this leaf requires WORK-160 authoritative predecessor outcome/attempt semantics for FixedDelay; component work may progress in parallel but cannot close on substitute completion feedback.

## Targeted validation

- [x] Use controllable time for zone/unavailable zone/DST/preview, boundary edits, all missed policies/window/batch and FixedDelay retry/unknown/disabled-task/resume/delay edit cases. Reuse real two-root PostgreSQL arbitration and commit-boundary interruption proof for no duplicate/lost cursor progress. Document production policies and quiet bounded idle behavior. Include meaningful focused native/unit or browser checks for this implementation, affected documentation, and proportionate independent review; preserve failures and actual joined cleanup. Do not turn authored tests or reused evidence from different source bytes into a pass. Use only the canonical prerequisites (WORK-157, WORK-158); decomposed provenance containers are not additional early completion gates. Preserve accounting ancestry and historical consumption. A recorded shared resource amendment adds capacity once at the resolved owner, not separately to every child or agent. Before closure, use WORK-160 actual native outcome authority to prove FixedDelay predecessor/recovery/successor cases; pure evaluator or mocked feedback alone is insufficient.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Calendar component | 23 distinct passing checks: 9 pure and 14 native; current product binaries unchanged across test-only fixes, strict reports and owned cleanup retained | [Verification](../rm10-work159-verification.md); `.cis/local/scheduler-intake/work159-160-final-results-20261128.json` |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=3941; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:1cf2a2c40f3e5e5bc0988ff2dffb9aa3a75bb55cd8f1d64969f24ac1113183a3 |
