---
title: "WORK-160 Implement durable run/attempt history, report reconciliation and protected retention"
type: agent-task
status: Draft
task_status: Complete
task_id: WORK-160
parent_id: WORK-090
category: backend
complexity: medium
task_type: core.legacy
task_type_version: 1.0
work_owner_task_id: "WORK-090"
instance_key: "outcome:55e7bbd056944d628353b47355356168"
depends_on: ["WORK-157","WORK-158"]
assignee: null
authority: derived-outcome-authorization
outcome_authorization_id: "cislib:CIS-0030:outcome:1bd0878814134335b822d2827a100e02"
authorization_scope_ids: ["scheduler","integration","portal","intake-design"]
authorization_scope_basis: "sha256:92e627726e1142d256acd21b5705184a4ff5deee7c9d38288b4003f0eaace0ae"
---

# WORK-160: Implement durable run/attempt history, report reconciliation and protected retention

[Shared outcome, constraints and limits](../proposal.md); organized by Codex.

## Objective

Implement durable run/attempt history, report reconciliation and protected retention

## Acceptance criteria

- [x] Persist/query the same durable logical runs and meaningful attempts for task/job/event views, with separate admission/entry/business-outcome/settlement and occurred/received observations, exact original operation and captured settings references. Authorize actual application/resource/run/attempt and every page/filter/detail; producer admission grants no target-history disclosure. Authenticate immutable sequenced reports: identical replay idempotent, conflicting same sequence refused, older progress cannot overwrite, late authorized original completion evidence may resolve unknown without reviving ownership. Retain actual immutable per-attempt release/build/handler and execution/recovery role; recovering build never steals original effect attribution. Coalesce ordinary progress5seconds, validate16KiB summaries/protected references, bound milestones/diagnostics and state growth. Use existing bounded cleanup/cached metrics-health owners: terminal details30days, aggregates180days, never prune unresolved/unsettled responsibility or needed compact receipts; quota reserves completion/recovery headroom and refuses new work. Owns RM10-AC16, RM10-AC17, RM10-AC22, RM10-AC23, RM10-AC24, RM10-AC25, RM10-AC30, RM10-AC34, RM10-AC36, RM10-AC38, RM10-AC40; this also supplies actual API and acceptance references for the approved history UI. Approved P14 distinguishes64 ordinary execution/continuation records from one pre-reserved bounded terminal-only Recovery record. At ordinary cap, fresh authorized read-only original lookup and late terminal evidence remain possible; preserve all original history and actual resolving-worker provenance, permit no unrecorded callback/continuation or new business start, and do not reuse an old attempt identity.

## Targeted validation

- [x] Use real native store/auth fixtures for duplicates/conflicts/lower/late reports, mixed-version recovered outcomes/unknown provenance, exact original-result evidence, task/job same-row totals, hidden filters/totals/cursors/details, progress/result bounds, protected history pruning/replay and settlement quota. Coordinate schema solely with WORK-157. Document logical versus physical quota, replay horizons, stale/unknown states and source/attempt authority. Include meaningful focused native/unit or browser checks for this implementation, affected documentation, and proportionate independent review; preserve failures and actual joined cleanup. Do not turn authored tests or reused evidence from different source bytes into a pass. Use only the canonical prerequisites (WORK-157, WORK-158); decomposed provenance containers are not additional early completion gates. Preserve accounting ancestry and historical consumption. A recorded shared resource amendment adds capacity once at the resolved owner, not separately to every child or agent. Test63/64 capacity, interruption of the64th worker after actual commit, and a different compatible resolver filling only the reserved terminal record without a65th business start; repeated unknown polls add no rows. User adopted the profile; storage and owner admission still precede native work. This leaf proves63/64 reservation and terminal recovery at store/client plus real application-original-transaction boundaries. Full dispatcher/actual A-B replacement and worker-process interruption acceptance belongs to162/169 after161; do not make the later worker integration an implicit completion prerequisite for160.

## Completion evidence

| Check | Result | Evidence |
| --- | --- | --- |
| History component | 379 distinct passing checks: 201 C#, 169 Node, 2 retry and 7 native; explicit unchanged-result reuse, independent review and owned cleanup retained | [Verification](../rm10-work160-verification.md); `.cis/local/scheduler-intake/work159-160-final-results-20261128.json` |
| CIS tool-usage snapshot | `.cis/local/feedback/tool-usage.jsonl` | Recorded | invocations=3938; failed=408; possibleTokenSavings=591; ledgerDigest=sha256:04482cfaa3ed38cd8ad752e11fe0e3fdbff1a9e980697822579f494541670e14 |
