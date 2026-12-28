---
title: "WORK-165 Deliver real whole-ScheduledTask editing, preview and operational commands"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-165
parent_id: WORK-100-BACKOFFICE
category: frontend
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-100-BACKOFFICE"
instance_key: "outcome:4283ad0acf844d78aec8ff2d3f060d44"
depends_on: ["WORK-157","WORK-158","WORK-159","WORK-161","WORK-162","WORK-179","WORK-190","WORK-168","WORK-172","WORK-155","WORK-156"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["portal","scheduler","configuration-portal","integration"]
authorization_scope_basis: "sha256:8236f17adedf5a1548e3bc7e18af8baab8538de53a03fec57112641778ac442d"
---

# WORK-165: Deliver real whole-ScheduledTask editing, preview and operational commands

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Deliver real whole-ScheduledTask editing, preview and operational commands

## Acceptance criteria

- [x] Deliver the accepted ScheduledTask main settings/name/enablement/trigger/job/resource/mapping/identity selectors above exactly Trigger and Job contextual configuration tabs, with separate history action. Selection changes update exact owner/schema/contract/identity context immediately and keep per-definition drafts isolated; incompatible mappings block publication. Distinguish shared configured trigger, job defaults, task input/overrides and affected-task impact. Whole-task preview from either tab uses authoritative calendar evaluator/time zone/next instants or truthfully event-driven behavior. Compose native RM08 publication/release/assignment/adoption and guarded task activation sequentially with exact independent original keys, completed/outstanding step facts and old active revision preserved while pending/rejected. Show inherited real workload identity and supported contract/build compatibility only; unsupported delegation cannot fall back. Add supported enable/disable/retire/run-now/cancel with fresh permissions and original operation recovery; cancellation does not claim physical settlement. Owns RM09-AC07, RM09-AC09, RM09-AC10, RM09-AC11, RM09-AC12, RM09-AC14, RM09-AC16, RM09-AC17, RM09-AC18, RM09-AC19, RM09-AC20 and RM10-AC21, RM10-AC26, RM10-AC27, RM10-AC28, RM10-AC29, RM10-AC35, RM10-AC40.

## Targeted validation

- [x] Use approved two-tab design and exact uncovered preview approval; test selectors/per-definition drafts/mappings/identity, authoritative DST preview and no fake next time, shared setting scope/revalidation, whole-task conflict/partial/unknown operation recovery. Reuse actual scheduler/Configuration service and desktop fixture for create-preview-publish-adopt-activate and one selected manual command, with session/grant/outage and keyboard/focus checks. Document task versus trigger/job ownership and actual runtime gates. Include meaningful focused native/unit or browser checks for this implementation, affected documentation, and proportionate independent review; preserve failures and actual joined cleanup. Do not turn authored tests or reused evidence from different source bytes into a pass. Use only the canonical prerequisites (WORK-157, WORK-158, WORK-159, WORK-161, WORK-162, WORK-179, WORK-190, WORK-168, WORK-172, WORK-155, WORK-156); decomposed provenance containers are not additional early completion gates. Preserve accounting ancestry and historical consumption. A recorded shared resource amendment adds capacity once at the resolved owner, not separately to every child or agent.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |

| Qualification |51 pure and2 actualnativecases passed; strictreports/parentSQL/Audits andindependentreview clear | `.cis/local/scheduler-intake/work165-final-results-20261128.json`; shared44 casesoverlap166, all originalfailedbatches retained. |
| WholeTask andoriginalcontinuity | ActualsettingsSave/Deploy/typedowneradoption, nativepreview, onePOSToriginalrecovery, draft/discardgate, manualadmission, nativeCAS/oldactive andsession/focus checks passed | Current2screenshots inspected; actualservice/hostcleanup joined. |
| Retainedsettingsproof | Compatibleduplicates admit; conflictingbinding/content/nativeidentity refuseswithnoextrawork andunchangedcaptures | Oneexistingcomposednativefixture; no writerrewrite/newframework. |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=4229; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:989fdfbf18dca5ff59c56dc6a6fce9f77df232f58b9dcc8d52408f1deb2c9a60 |

