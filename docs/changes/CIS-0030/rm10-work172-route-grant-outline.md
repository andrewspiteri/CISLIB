---
title: "WORK-172 native Scheduler routes and grants outline"
type: implementation-outline
status: Draft
change_id: CIS-0030
task_id: WORK-172
execution: complete
---

# WORK-172 routes and grants

WORK-172 is admitted under the existing WORK-040 owner and unchanged shared
limits. WORK-157, WORK-158 and WORK-160 supply the real catalog, original
operations, admission and history backends. Their qualified results remain
accepted; this leaf adds administrative exposure and focused grant checks.
The focused qualification below is now complete. Canonical CIS completion is recorded separately; this document remains a draft implementation record, not another human approval.

## Current implementation

The selected HTTP application adds the twelve missing Trigger/Task
administration routes and two capability-definition reads. The Task original
lookup already supplied by WORK-158 is reused. Fixed native adapters retain
UUIDs, closed queries, bounded strict JSON, exact create/replacement headers,
original keys and the existing Operations/Audit owner. No schema version,
worker dispatcher or new transaction framework is introduced.

Trigger and Task lists read finite candidate IDs first, authorize each exact
composite object, and only then materialize its body and compute its current
action hints. Hidden bodies cannot consume visible byte capacity or fail a
visible page. A second native read check follows awaited read/projection.
Only disclosed IDs become cursor positions; hidden trailing rows do not create
a public next page. Actual encoded visible rows include action bytes within
the existing whole-page bound.

The existing cursor binds namespace/authority/recovery epoch, endpoint/order,
application, exact filters, size and the full validated caller claim scope.
A credential refresh with changed claims requires a new page walk. Definition
pages retain their exact five-part key tuple as their signed position.

Task, Trigger and Run responses optionally carry finite existing
AdministrativeAction items. Omission preserves old bytes and constructors.
Hints distinguish implemented operation, present native bundle and known state
eligibility; they remain advisory and are never persisted. Manual eligibility
uses the retained active definition, current source and trusted mapping support,
without borrowing the operator's business-handler or Configuration privileges.
Cancellation currently advertises only the real pending zero-attempt path.

Submission and replay require the same exact object write/request plus
OperationsRead bundle; creates also require current parent permission.
The service rechecks after awaited native work and arbitration before commit or
result disclosure. Lookup independently requires current exact OperationsRead
after its read. Current stored source, Job and settings associations remain
checked by the existing locked handler. Safe stop does not demand a new
association, and a retained original result precedes new association checks.

The optional backend reports a fixed SupportedSchedulerOperations set, defaulting
to empty for retained substitutes. Complete discovery consumes the actual
selected companion's implemented set. It advertises neither portable declarations
nor unsupported defaults. The legacy-v1 discovery projection remains unchanged.

## Focused checks authored

Existing native Management fixtures now contain six selected cases:

- Three Task-state/manual/cancel rows require current same-resource recovery for
  new submission and replay, refuse another object's grant, and recover the
  original committed result after write permission is removed. Journal and
  outgoing rows remain unchanged on denial and recovery.
- Mixed visible/hidden Task pages include a retained oversized hidden pair,
  inspect the readable cursor for hidden IDs, and reject changed size/duplicate
  query fields. Exact Trigger grants work without an application read shortcut.
- Actual definition and Trigger/Task administration checks exercise fixed
  routes, current associations, a known audited association rejection, original
  replay before new association checks and safe stop.
- Selected, retained optional and unselected companions exercise truthful
  discovery, legacy action omission and explicit unsupported manual behavior.

The authored files are
`ManagementSchedulerAdmissionTests.Grants.cs` and
`ManagementSchedulerAdmissionTests.Administration.cs` in the existing Integration
Management directory. Root owns serial formatting/build/native execution,
strict report checks and final accounting/closeout. Passing evidence must be
recorded only after those checks actually complete.

## Retained boundaries

Reuse WORK-158's one-Task manual admission, original-key result/redaction,
pending-control lock orders and original Audit/transaction fault results.
Reuse WORK-160's history privacy, genuine native registration authority,
late-report distinctions and protected receipt/cleanup results. Do not repeat
the long P14 case or completed adoption tests for this administrative leaf.

Actual Jobs callback/lease admission, application-bound original transactions
and process/build A/B proof remain with WORK-161/162/169. Administrative actions
and discovery establish no execution permit or release qualification.


## Qualification completed, 2026-11-28

The pinned normal Release builds completed with zero warnings or errors. Scoped ordinary whitespace formatting and verification passed. All six new native cases passed with zero skips; all Docker containers are absent after joined cleanup. C# wire checks passed 166, TypeScript wire checks 169, and canonical schema checks 152: 493 distinct checks in total. Strict TRX checks passed. Independent source reviews are clear after correcting current-authority rechecks. The first schema run failed because the existing limited evaluator did not support the canonical `dependentRequired` keyword; that small evaluator correction passed review and all 152 cases. The original failed report remains retained.

Compact current results: `.cis/local/scheduler-intake/work172-final-results-20261128.json`, SHA-256 `2fbf1e8d369ae2434759c518f6b497a756e94949079d9807aa537ab4f243304f`. All 1,983 input files and five compiled assembly anchors match the frozen snapshot. Existing WORK-158/160 results were reused for their unchanged responsibilities. WORK-040 retains its previous 3.5 hours plus two hours of shared source/review/controller effort, with actual native/metadata journals additional and logical attempt 4 still counted. Limits and completed adoption results remain unchanged.

Canonical CIS transition: `work172-complete-20261128.json` exited 0; WORK-172 is Complete. The supported plan validation passed with no errors. WORK-161 native qualification continues separately.
