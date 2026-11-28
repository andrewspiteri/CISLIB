---
title: "WORK-208 Resolve original worker admission retention and portable artifact builds"
type: agent-task
status: Draft
task_status: InProgress
task_id: WORK-208
parent_id: none
category: implementation
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: null
instance_key: "outcome:c83e25997b74446785ff3622b49e2a9c"
depends_on: ["WORK-205"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["scheduler","integration"]
authorization_scope_basis: "sha256:9a0afa559a40625a83b24aad4b55a783f760ea367036606145781afa0836f345"
---

# WORK-208: Resolve original worker admission retention and portable artifact builds

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Resolve original worker admission retention and portable artifact builds

## Acceptance criteria

- [x] Correct sections3and5: original authoritative no-entry acknowledgments resolve retained admission uncertainty without callback entry, one-shot guard reset, lease/identity replacement or discarding unresolved handles. Readiness returns only through existing control/authorization/stopping gates. ArtifactB uses selected host and repository pinned SDK via correct global.json working directory.

## Targeted validation

- [x] Reproduce ConfirmedNoEntrySettlementsReleaseUnknownAdmissionRetentionAndRestoreReadiness with100distinctunknownhandles and0callbacks, bounded cleanup, fresh reconciliation and ineligible/unresolved/replay boundaries. Preserve actual native artifactB compilation/hash/build assertions and process ownership. State Windows-only observations and unverified platforms.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Worker retention and readiness | 37 passed, 0 failed, 0 skipped. Includes `ConfirmedNoEntrySettlementsReleaseUnknownAdmissionRetentionAndRestoreReadiness`: 100 distinct uncertain admissions, zero callbacks, authoritative original acknowledgments and bounded cleanup/fresh reconciliation; unresolved, closed and stopping gates remain covered. | `.artifacts/management-portal/CIS-0030/WORK-208/rm10-corrections-worker-tests/results/worker-retention.trx` and sibling `native.log` |
| Actual distinct artifact-B process and retained delivery | One real process case passed on Windows: `NativeDistinctWorkerArtifactsDrainRecoverKilledCommittedProducerAndContinueOnlyTheGuardedCompatibleCheckpoint`. Retains actual pinned-host/SDK artifact-B compilation and distinct artifact/build assertions, killed committed-producer recovery, guarded compatible checkpoint continuation and owned process drain. | `.artifacts/management-portal/CIS-0030/WORK-208/rm10-corrections-retained-process-v3/results/retained-process.trx` and sibling `native.log` |
| Shared-result accounting and limits | That retained-process receipt is 4/0/0 total: 1 process case plus the 3 current WORK-207 HTTP authority rows, not four process cases. Earlier failed process receipts/costs remain retained. Linux and other unavailable lanes remain unverified; no release/deployment qualification is claimed. Canonical lifecycle remains InProgress under the separate foundation closeout hold. | `../rm10-focused-correction-plan.md`; `../rm10-focused-cis-closeout.md` |
