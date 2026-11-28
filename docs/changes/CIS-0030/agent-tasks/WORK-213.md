---
title: "WORK-213 Register maintained CountryData cache refresh as an explicit scheduled capability"
type: agent-task
status: Draft
task_status: InProgress
task_id: WORK-213
parent_id: none
category: implementation
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: null
instance_key: "outcome:2bb744ec74584670ae72f7816fd13396"
depends_on: ["WORK-205"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["integration","scheduler"]
authorization_scope_basis: "sha256:9a0afa559a40625a83b24aad4b55a783f760ea367036606145781afa0836f345"
---

# WORK-213: Register maintained CountryData cache refresh as an explicit scheduled capability

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Register maintained CountryData cache refresh as an explicit scheduled capability

## Acceptance criteria

- [x] Provide the actual maintained Refreshcountrycache capability required by usersection4/WORK211; previouslyonlya diagnosticlabel existed. Add smallest explicitopt-in ordinaryJobs adapter to realCountryCatalogrefresh, typedinput/settings/nativebinding andtrustedform duration. Preservedefaulttutorial/dormancy-onlyselection, actualapplicationownership and honestlocalnontransactionalcompletion; no inventedjournalcommit/recoveryframework.

## Targeted validation

- [x] ReuseCountryCatalogExample/CommonTesting foractualpublication/failure/cancellation, exactcodec/settings/form andpassive/default-unselectedboundaries; compiletheactualapplication. WORK211renderedcalendarjourneyconsumesthisregistereddefinition. No replacementapplication/harness/package/pin.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| Maintained CountryData behavior and explicit recipe | 10 passed, 0 failed, 0 skipped in the targeted ordinary MSTest selection. Covers actual catalog publication/failure, cancellation with joined cleanup and no late publication, exact input/settings/trusted duration metadata, original recipe/bootstrap/enrollment preservation and default-unselected ownership. Local refresh completion supplies no fabricated transaction/journal result. | `.artifacts/management-portal/CIS-0030/WORK-213/rm10-corrections-country-tests/results/country-refresh.trx` and sibling `native.log` |
| Actual application/test compilation | CountryData and its affected test project built successfully with 0 warnings and 0 errors. The shared native build contains the actual CountryData assembly build; the WORK-213 build contains its test project. The existing WORK-211 fixture consumes the maintained `CountryCacheRefreshScheduler` definition and real typed settings; its rendered calendar result is recorded separately by that owner. | `.artifacts/management-portal/CIS-0030/WORK-207/rm10-corrections-native-build/native.log`; `.artifacts/management-portal/CIS-0030/WORK-213/rm10-corrections-country-test-build/native.log` |
| Scope and evidence limits | These 10 cases are the selected CountryData tests, not ten external-provider or browser journeys. No new application, harness, package or pin was introduced. No full platform or release qualification is claimed. Canonical lifecycle remains InProgress under the separate foundation closeout hold. | `../rm10-focused-cis-closeout.md` |
