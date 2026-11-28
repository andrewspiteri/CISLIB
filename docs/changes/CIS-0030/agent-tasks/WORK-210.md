---
title: "WORK-210 Restore approved Scheduled Task navigation and editor interactions"
type: agent-task
status: Draft
task_status: InProgress
task_id: WORK-210
parent_id: none
category: implementation
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: null
instance_key: "outcome:d02fbd6356d846479465cd57fd50c63b"
depends_on: ["WORK-205"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["scheduler","portal","integration"]
authorization_scope_basis: "sha256:890bc48b574d1f4f16b73c257a15cb9d9fc40d45cb2ba1ece7315a20566b55bd"
---

# WORK-210: Restore approved Scheduled Task navigation and editor interactions

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Restore approved Scheduled Task navigation and editor interactions

## Acceptance criteria

- [x] Make ScheduledTasks application scheduler entry; move original instance-reported inventory into the correct Instance context, preserving provenance and diagnostic/history links. Restore agreed task-level selectors and exactlyTrigger/Jobtabs, collapsed input mappings with visible validation, primary Previewtask, separate History and truthful Save/Activate outcomes. Invalidate preview for relevant task/configuration changes and preserve exact scoped drafts.

## Targeted validation

- [x] Extend existing navigation/editor unit+rendered native browser checks for instance provenance, two tabs, mapping disclosure, selection changes/draft preservation, side-effect-free preview, Configuration adoption vs Task activation and uncertain original-command recovery. Use approvedscreens with no new design gate.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Navigation, scoped editor and current preview | Passed | Scheduled Tasks is the application entry; reported inventory remains in its exact Instance context. Focused lifecycle/form models: 86 passed; final preview/session/owner: 15 passed; Calendar request/form: 19 passed, including actual-ready-only preview freshness and unchanged sixteen-owner bound. Selections overlap and are not additive. |
| Actual rendered Task interactions | Passed | Current v7 native selection: 2 passed, 0 failed/skipped (Weekly Calendar and original Task editor). Both contextual tabs, retained drafts during parent refresh, collapsed mapping errors, side-effect-free native preview, Configuration Save/Deploy/adoption, uncertain original Task Save recovery and separate activation completed. Native report: `.artifacts/management-portal/CIS-0030/WORK-211/rm10-corrections-rendered-browser-tests-v7/results/scheduler-rendered.trx` in the primary authority checkout. |
| History and current build | Passed | Independent populated History: 1 passed in each of the first two rendered selections, retaining attempt/executor/build and captured-content permission facts. Current production portal build v9 and portable Management SDK 14/0/0 passed. See [the isolated correction verification](../rm10-focused-correction-verification.md) for separate counts, retained failed attempts and commands. |

Implementation acceptance and focused validation are satisfied. `task_status` remains `InProgress` while foundation closure is held; broader platform, release and external deployment qualification remain separate.
