---
title: "WORK-166 Deliver scoped event/run/attempt history and worker-provenance details"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-166
parent_id: WORK-100-BACKOFFICE
category: frontend
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-100-BACKOFFICE"
instance_key: "outcome:f5c5f08e782f4687a8187346f71e23f4"
depends_on: ["WORK-160","WORK-161","WORK-162","WORK-173","WORK-175","WORK-172","WORK-156"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["portal","scheduler","integration"]
authorization_scope_basis: "sha256:d9b8e56ea39a37c8a214b7c5c486fd5f1cfad24f8233163ff8359def1da6a855"
---

# WORK-166: Deliver scoped event/run/attempt history and worker-provenance details

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Deliver scoped event/run/attempt history and worker-provenance details

## Acceptance criteria

- [x] Replace unavailable history states only with actual authorized scheduler API records: separate task history, aggregate job history over the same logical runs, event detail and run attempt expansion/linked detail. Preserve exact application/environment/task/job/resource context and bounded filters/pages/cursors. Present captured configuration/revision/identity facts; configured actor, producer, optional requester, actual executor/profile and reported instance remain distinct. Each attempt shows actual release/build/handler and execution/recovery role, mixed-version transitions, NoCompatibleWorkerVersion, unknown original provenance and stale observed ages without desired-version substitution. Distinguish waiting, committed business outcome, unknown, cancel request and actual settlement. Do not reveal unauthorized result/input/detail references or invent task/event bindings/history samples. Owns RM09-AC04, RM09-AC05, RM09-AC06, RM09-AC10, RM09-AC14, RM09-AC15, RM09-AC16, RM09-AC18, RM09-AC19, RM09-AC20 and RM10-AC22, RM10-AC23, RM10-AC24, RM10-AC29, RM10-AC30, RM10-AC36, RM10-AC38, RM10-AC40.

## Targeted validation

- [x] Test exact projections, same-run Task/Job identity, mixed-build/recovered original attribution, unknown and stale labels, bounded paging and protected result links. Reuse real authenticated scheduler store/API fixture and desktop checks for history/run/attempt navigation, hidden-target/session-loss/late-response cases and keyboard/focus at approved desktop layout. Broader executed worker recovery evidence remains with native integration owner, not fabricated by this UI fixture. Include meaningful focused native/unit or browser checks for this implementation, affected documentation, and proportionate independent review; preserve failures and actual joined cleanup. Do not turn authored tests or reused evidence from different source bytes into a pass. Use only the canonical prerequisites (WORK-160, WORK-161, WORK-162, WORK-173, WORK-175, WORK-172, WORK-156); decomposed provenance containers are not additional early completion gates. Preserve accounting ancestry and historical consumption. A recorded shared resource amendment adds capacity once at the resolved owner, not separately to every child or agent.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |

| Qualification |54 pure checks and1 complete real native case passed; strict report and parent SQL/Audit checks pass | `.cis/local/scheduler-intake/work166-final-results-20261128.json`. Shared44 pure checks overlap165; failed original batches retained. |
| Privacy, provenance and continuity | Exact run/attempt/event scopes, independentpages, realfilterapply/reset, originalproducer/resolver separation, redaction and actualsession retirement verified | Currentthree screenshots visually inspected; actualjoined host/service cleanup and independent reviews clear. |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=4205; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:3d1eba38a62ffa7af628d8d9e5fd84f6319d292c413d1d291f18193bf997e350 |

