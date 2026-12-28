---
title: "WORK-161 Integrate durable attempt entry captured settings and exact execution contracts"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-161
parent_id: WORK-140
category: lifecycle
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-140"
instance_key: "outcome:b217ebe565d8440c926846b54989f5c3"
depends_on: ["WORK-151","WORK-152","WORK-157","WORK-158","WORK-160"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["capability-contracts","configuration-portal","intake-design","integration","portal","scheduler"]
authorization_scope_basis: "sha256:5fc37ab5dab47c5e5f3ed43230748abbdf1462432a62b121ba03fa56b6063787"
---

# WORK-161: Integrate durable attempt entry captured settings and exact execution contracts

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Integrate durable attempt entry captured settings and exact execution contracts

## Acceptance criteria

- [x] Integrate the optional durable scheduler attempt-entry gate into existing Jobs after actual workload scope/current authorization/RM05 grant and before effect-producing callback. Record admitted provenance and separately observe actual entry; unknown/refused admission never enters code. Recheck local/managed/drain/lease/compatibility after awaits and preserve exact stable-key occupancy, original operation and actual callback/scope settlement. Add typed detached captured business settings without replacing live Configuration roots, and explicit binding-owned start/recover/checkpoint compatibility; event-driven external occurrences need no fake calendar while legacy recurrence stays compatible. Changing profile aliases or release labels cannot reinterpret old admitted identity/settings/contracts. Owns runtime slices of RM10-AC03, RM10-AC11, RM10-AC12, RM10-AC13, RM10-AC14, RM10-AC15, RM10-AC17, RM10-AC18, RM10-AC23, RM10-AC29, RM10-AC31, RM10-AC32, RM10-AC36, RM10-AC39, RM10-AC40. Preserve exact scope ordering: initial trusted acquisition scope authorizes/acquires RM05 then disposes; independent native execution scope reauthorizes, resolves/verifies the actual handler once, records durable admission, checks final local gates and invokes that same instance through actual scope cleanup. No handler is retained from a disposed acquisition scope.

## Targeted validation

- [x] Extend existing Jobs unit/native owners for legacy external/calendar compatibility, both cancel/disable entry orders, gate rechecks after held awaits, actual native workload/scoped grant, detached old settings versus live root, unsupported contract and uncooperative held callback cleanup. Document precise entry/admission/business/settlement distinctions and review independently. Use only the canonical prerequisites (WORK-151, WORK-152, WORK-157, WORK-158, WORK-160); decomposed provenance containers are not additional early completion gates. Preserve accounting ancestry and historical consumption. A recorded shared resource amendment adds capacity once at the resolved owner, not separately to every child or agent.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Actual worker entry and compatibility | 128 distinct passes:125 Jobs and three native cases; zero required failures/skips | `.cis/local/scheduler-intake/work161-final-results-20261128.json` (SHA-256 `1429cdfe2ecee5adde2d8476bf55a72c3464a576747dd9d6f048492ac9044a15`); current pinned normal builds, scoped formatting, independent reviews, strict applicable reports and actual joined cleanup. Two unchanged native passes reused from the failed v3 full report; all original failures retained. |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=3992; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:b41c1bd81869fcdb13570fe9e2614191005fc7cffcc62a3efe3f9ef66fc4cd65 |

Supported canonical transition `work161-complete-20261128.json` exited0; WORK-161 is Complete. Managed rescan and delivery remain the separate existing WORK-162/169/170 owners.
