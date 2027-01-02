---
title: "Independent current-slice implementation-plan review"
type: review-record
status: draft
change_id: CIS-0029
cis:
  stable_id: cislib:change:cis-0029:inspection-plan-review
---

# Independent current-slice implementation-plan review

Reviewed 2026-11-25. Read-only review of `docs/changes/CIS-0029/implementation-plan.md`, `authorization-request.json`, `.cis/local/testing/rm09/task-001.json` and `task-add.json`, against the R02–R06 user decisions, the approved R06 review package preserved at `ad2449d5`, the current design/reconciliation records and the delivered Management boundaries inspected during intake. No code, build, test, dependency installation or infrastructure operation performed.

Disposition: accepted for the current desktop inspection slice; no required findings remain. The one initial wording contradiction was corrected and the changed WORK-004/task text was read back. Normal supported activation/task eligibility remains with its owner; this review does not substitute for it or assert that it has completed.

## Resolved finding

**R1 — Separate health's no-I/O boundary from auth-session storage.** `implementation-plan.md:93` groups public health/login together and says they have no repository/database access. The same WORK-004 at line 96 explicitly permits a maintained adapter with an owned PostgreSQL session schema. Login/callback/sign-out and protected session validation need that store; the current wording makes the acceptance contract contradictory. Narrow the restriction: public health/liveness must perform no repository/database I/O; authentication routes may access only their explicitly owned session store through the maintained adapter, never Management/fleet tables or arbitrary existing databases. Keep credentials out of records and keep fresh isolated local PostgreSQL proof distinct from production deployment. `task-add.json` already limits public endpoints to no repository access without the conflicting database prohibition.

Resolution verified: current WORK-004 separates health's no-I/O condition, requires explicit public cache policy/authentication no-store, and permits authentication routes only through the maintained library's owned session adapter with no direct Management repository/fleet database access. The matching task acceptance was updated. This resolves R1 without broadening the data-access authority.

## Non-blocking implementation notes

1. `authorization-request.json:55` retains “production write-flow wiring” in a gate constraint although the outcome and final constraint expressly defer every write journey. Replace that stale wording with the current read-only production slice. The explicit deferral already governs; this does not expand authorization.
2. Read “No new auth/test framework” (`implementation-plan.md:27`, authorization integration description and task text) consistently with the explicit maintained adapter allowance: no bespoke framework/harness or broad campaign. Standard OIDC/session adapter adoption is a normal host responsibility needed for accepted server-only tokens and revocation. A prose clarification is optional, not a new approval or activation condition.
3. Before implementations freeze their contracts, record actual finite query length/scan limits, host concurrency/cache/poll bounds and session-store retention/capacity in their existing leaf docs/configuration. Current text requires bounded behavior and inherited wire/deadline limits, but does not yet pick these new host/query numbers. This belongs to normal task implementation; it is not a reason to create another planning or verification system.

## Approval and contract alignment

- The plan preserves the accepted Applications list/filter journey, four application tabs, quick panels and Job full Overview/local Configuration. R06 approval is correctly treated as a connected visual design decision, not proof that a scheduler/history/task/event backend exists.
- P2 is correctly widened only to the necessary bounded authorized applications/environments and exact application/environment definition query. SQL/query matching precedes pages; actual application/source authorization precedes disclosure. Cursor binding includes canonical filter and current actor/profile/policy while original-key actor identity stays unchanged. Optional backend query interfaces preserve old providers and omitted filters.
- Configuration remains descriptor metadata. Common definitions are not inferred application members; jobs retain exact execution/job/resource and registration/report scope. Per-registration reported versions and observation/source timestamps stay distinct from current deployment aggregates or authoritative ownership.
- Missing run history and typed Task/Event services remain unavailable, not successful empty data. P6/P7/P8 stay future RM-10 requirements; no logs, current inventories or Operations lookup substitute for them. Metadata/recovery/publication/assignment/adoption writes and mobile are deferred.
- Native human validation and independent Next OIDC/session ownership are legitimate prerequisites for real portal access. They preserve strict workload Entra behavior, target grants, request-scoped server transport and portable package boundaries. The ordinary maintained session-store adapter is a host responsibility, not copied fleet persistence.

## Responsibility and verification conclusion

The five coherent owners are suitable: retained design/reconciliation, native authority, discovery contracts/clients/persistence, independent host/session and the approved UI with connected proof. Tests, documentation, formatting and independent review remain attached to each outcome. “integration” is an authorization scope label, not a separate test campaign or harness task. WORK-005 owns the final connected native/browser evidence; WORK-002/003/004 can progress in parallel after the common gate with explicit file ownership and serialized shared native execution. Runtime startup remains sequential.

The proposed checks use existing signed-token/HTTPS/PostgreSQL and portable client fixtures, plus focused standard browser checks for real navigation/session/focus behavior. No generic verification orchestration, auth engine, DI framework, scheduler, history store, permission-introspection system or tooling platform is requested. Preserve historical costs and physical storage admissions before install/build. Scope completion must be reported as this desktop inspection increment, not full original RM-09 completion. Controlled issuer evidence must not be labelled live Entra deployment, and synthetic previews must never enter production data.
