---
title: "WORK-209 Render trusted owner forms and complete calendar configuration controls"
type: agent-task
status: Draft
task_status: InProgress
task_id: WORK-209
parent_id: none
category: implementation
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: null
instance_key: "outcome:088af4a6b5a84e9bbd6e140a97db0d6e"
depends_on: ["WORK-205"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["scheduler","configuration-portal","portal","integration"]
authorization_scope_basis: "sha256:c650ba8e2bebc59a7e1fb334d5c4a982f1737c071558e8e2b1c8473af9c0e164"
---

# WORK-209: Render trusted owner forms and complete calendar configuration controls

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Render trusted owner forms and complete calendar configuration controls

## Acceptance criteria

- [x] Carry registered form descriptions through shared existing Configuration components and honor declared metadata, grouping/order, units, readOnly, duration/calendar controls, exact values/omission/null and unsupported editors. Provide compatible trusted central calendar form without silently mutating an existing immutable definition identity. Weekly/Daily/FixedDelay controls use authoritative candidate previews and selected time zone.

## Targeted validation

- [x] Meaningful renderer/model/native tests plus actual rendered Weekly Europe/Malta and duration/unit journey with WORK211fixture. Preserve schema/version draft isolation and current Configuration save/deploy/recovery. Production build or models alone do not prove UI completion. No new dependency/framework.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Trusted forms and Calendar semantics | Passed | Registered metadata reaches the existing renderer; explicit Calendar v2 retains immutable legacy v1. Calendar evaluator/composition: 21 passed, 0 failed/skipped. Lifecycle/form models: 86 passed; final preview/session selection: 15 passed; Calendar request/form selection: 19 passed. These overlapping selections are not additive. |
| Actual rendered owner forms | Passed | Current v7 native selection: 2 passed, 0 failed/skipped. Weekly Monday-Friday 09:00 Europe/Malta, duration 30→45 seconds, exact scoped drafts, authoritative local/whole-Task candidate preview, second clean edit, Save/Deploy and actual owner adoption completed. Native report: `.artifacts/management-portal/CIS-0030/WORK-211/rm10-corrections-rendered-browser-tests-v7/results/scheduler-rendered.trx` in the primary authority checkout. |
| Current client/build checks | Passed | Portable Management SDK: 14 passed, 0 failed/skipped; current production portal build v9 passed. Full counts, prior failures and focused command boundaries are in [the isolated correction verification](../rm10-focused-correction-verification.md). |

Implementation acceptance and focused validation are satisfied. `task_status` remains `InProgress` while foundation closure is held; this record does not claim release, external deployment or Linux qualification.
