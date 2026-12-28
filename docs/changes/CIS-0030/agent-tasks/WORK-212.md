---
title: "WORK-212 Provide bounded exact Instance inventory selection"
type: agent-task
status: Draft
task_status: InProgress
task_id: WORK-212
parent_id: none
category: implementation
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: null
instance_key: "outcome:4f70e97c23d24a12a507163036cbed5b"
depends_on: ["WORK-205"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["integration","scheduler","portal"]
authorization_scope_basis: "sha256:890bc48b574d1f4f16b73c257a15cb9d9fc40d45cb2ba1ece7315a20566b55bd"
---

# WORK-212: Provide bounded exact Instance inventory selection

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Provide bounded exact Instance inventory selection

## Acceptance criteria

- [x] Supply the missing native exact-instance read necessary for usersection4: optionalclosedcanonicalregistrationId query on existinginventoryGET, compatibledefaulttypedbackendoverload, PostgreSQLapp/registrationequality, onecompleteboundedreport/no continuation,404absent,501unsupported; originalpaging/auth/provenance unchanged.

## Targeted validation

- [x] Use existing native fixtures for500-job exactreport beyondfirstpage, replicas/closedregistration, authority/malformed/mixedqueries/absence andwholebody byte refusal. UpdateexistingOpenAPIquerymetadata and docs; no newframework/interface orscopeauthorization.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Exact native inventory selection | Both `ManagementInventorySelectionTests` cases passed within the shared 38/0/0 PostgreSQL selection. Exercises the complete 500-job selected report beyond page one, replicas and closed registrations, preserved provenance/paging, native app authority, closed query validation, absence and whole-body byte refusal. These are two cases already counted in WORK-207's receipt, not another native execution. | `.artifacts/management-portal/CIS-0030/WORK-207/rm10-corrections-persistence-tests-v2/results/focused-persistence.trx` and sibling `native.log` |
| Typed SDK selection and transport | 14 passed, 0 failed, 0 skipped. Includes exact-registration request/one-whole-matching-page unwrapping and refusal of wrong registrations, extra reports or continuation, alongside existing authority/transport/cleanup cases. OpenAPI metadata documents the existing endpoint's optional selector and compatible unsupported-adapter response. | `.artifacts/management-portal/CIS-0030/WORK-210/rm10-corrections-exact-inventory-sdk/native.log`; `contracts/management/v1/openapi.json` |
| Scope and evidence limits | The SDK receipt is the Node client test selection, not rendered Instance-view acceptance. Portal integration/rendered evidence belongs to WORK-210/211. No full platform or release qualification is claimed. Canonical lifecycle remains InProgress under the separate foundation closeout hold. | `../rm10-focused-correction-plan.md`; `../rm10-focused-cis-closeout.md` |
