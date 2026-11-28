---
title: "RM-10 WORK-159 calendar production verification"
type: verification
status: Draft
change_id: CIS-0030
task_id: WORK-159
native_evidence: "23 distinct passing component checks; bound and settled"
---

# WORK-159 verification

CIS records WORK-159 Complete under the existing WORK-090 accounting owner and
unchanged shared limits. WORK-157, WORK-158 and WORK-160 remain Complete. Nine
Calendar pure cases and 14 distinct Calendar native cases passed. The controller
verified the final input/report binding, strict checks and joined cleanup.
Historical adoption results and accounting are preserved.

## Current checks

| Check | Actual observation |
| --- | --- |
| Scoped format and verification | Passed the retained 45-production-file and 59-file Integration selections in the existing `work159-160-*-format-inputs-20261128.json` inventories. |
| First scoped service build | Failed three C# integration/API errors. The missing Scheduler import and copied read-only attempt collections were corrected; original failure output and costs remain retained. |
| Combined Integration builds | `rm10-w160-integration-build-v1` and the final `rm10-w159-integration-build-v3` passed with zero warnings/errors using pinned SDK 10.0.401 and runtime 10.0.12. |
| Pure policy checks | `rm10-w159-calendar-policy-v1` passed 11/11, zero failed/skipped: nine Calendar cases and two WORK-160 retry-policy cases. The native report retains the individual results. |
| Frozen source and assemblies | `.cis/local/scheduler-intake/work159-160-native-source-20261128.json` records 1,967 inputs and three actual assembly anchors. SHA-256: `1a2498a87c33d65f96de02700401b254d2022e15a212537b5fbd8d01914acef3`. |
| Native Calendar qualification | 14 distinct cases passed: one in native v1, 11 in v2 and the two successor cases in v3. Together with nine Calendar pure cases, WORK-159 has 23 distinct passing checks. WORK-160's seven native cases and two retry-policy cases are counted separately. |
| Retained reuse assessment | `.cis/local/scheduler-intake/work159-160-waiter-correction-v3-20261128.json` binds the four cumulative test-only source changes and assembly anchors. SHA-256: `ce4a1b49dade772e13ccde7da78a203ebc4d9f98b31d5f10dc96971b55ae6dd7`. |

The snapshot binds `CIS.Core.IntegrationTests.dll`, `CIS.Core.dll` and
`CIS.Management.Service.dll`. Core and Service assembly hashes are unchanged
across the three native qualification builds. The Integration assembly changed
only for the four recorded test corrections. Previously passed cases keep their
actual report observations; no report was rewritten and no repeat is counted as
another distinct passing check. Shared source, native and metadata consumption
remains additive. Final strict report verification, cleanup and current metadata
binding are pending controller closeout.

## Qualification corrections and retained reports

The original combined native run completed with six passes and 15 failures.
Calendar's missing-supplier refusal passed; its other 13 cases stopped in fixture
setup because the trusted manifest lacked explicit nested Configuration
`ObjectDefaults`. The fixture now declares defaults for its actual calendar
variant, preserving Configuration validation and avoiding Daily fields leaking
into FixedDelay. The two WORK-160 fixture corrections remain in their own scope.

The 15-case retry passed 13 cases. Its two remaining Calendar failures shared a
test waiter that returned as soon as any historical event existed, before the
successor was due. The corrected waiter checks the exact source's retained
seven-fraction `next_due_text` against actual database time. It does not supply a
future clock. Only those two failed successor cases were retried; both passed in
23 seconds. The other 19 combined native passes remain reusable under the
recorded unchanged production binaries.

All original failures and their costs remain retained:

| Report under `.artifacts/management-portal/CIS-0030/` | Actual result | SHA-256 |
| --- | --- | --- |
| `WORK-159/rm10-w159-calendar-policy-v1/results/work159-calendar-policy.trx` | 11 passed, zero failed/skipped; nine belong to WORK-159 | `a9f66b326aedbd605fc21e2ec9466c39a65632d3b6227a188a7e7b3df64da181` |
| `WORK-160/rm10-w160-history-calendar-native-v1/results/work159-160-native.trx` | Six passed, 15 failed, zero skipped; one Calendar pass retained | `c12ff88f19cab29876678c7e705b3f977f8394c5f380d53ad1668338fa82022b` |
| `WORK-160/rm10-w160-history-calendar-native-v2/results/work159-160-native-v2.trx` | 13 passed, two failed, zero skipped; 11 Calendar passes retained | `5b6006ff607de05ff37f3b0e9cdffe2f9793fb009f7815a1854fe58fe9341ef0` |
| `WORK-159/rm10-w159-successor-native-v3/results/work159-successor-v3.trx` | Two Calendar passes, zero failed/skipped | `81b59a5add3b5eb59fea46c8cfac77c33dd673523cb7815272fae3116cedb0e1` |

## Implemented policies and evidence boundaries

The same pure BCL evaluator serves preview and production. Daily/Weekly use an
available explicit IANA zone, skip nonexistent local times and select the earlier
UTC instant for repeated wall times. Stored missed policy and chronological
catch-up bounds survive unchanged pause/resume; activation records its effective
boundary in the original database transaction.

One joined Heartbeat owner wakes every five seconds and considers at most 100
sources per callback. At the 1,024-trigger ceiling, a nominal full sweep takes
55 seconds. A shared database scan gap longer than two minutes applies the stored
missed policy to an overdue occurrence. This declared observation tolerance does
not establish process death. A new replica uses the retained shared observation;
explicit pause/resume applies its retained policy immediately.

The cursor preserves canonical seven-fraction intended due/last-admitted UTC
strings. PostgreSQL's microsecond timestamps provide authority time and coarse
candidates. Exact 100 ns intended instants remain available for event identity,
including a one-tick FixedDelay. Canonical occurrence identity excludes process
and revision. Original event/run selection, actual Audit/work outbox intent and
cursor progress share one transaction.

Management's exact trusted built-in Calendar validates its selected immutable
Configuration release/payload locally. The sealed component-acceptance fact
retains selection, binding, digest, evaluator version and acceptance time, with
no invented RegistrationId or self-registration. External sources and Job
settings retain actual managed-owner adoption. Producer credentials are checked
separately through the code-only native supplier and existing host security
projection, mapping and current source capability.

The passing native cases distinguish manually controlled bounded callback scans
from the separate actual Heartbeat/lifecycle case. The 200-enabled-future-source
case passed paging and absence of event/outgoing/poll-history growth checks.
Two actual native roots contended at an observed SQL barrier before first
admission. Actual Heartbeat-owned SQL work joined before dependency teardown;
the healthy-replica and genuine all-producer two-minute-gap cases passed. The
commit-boundary case used the existing native fault source with real service,
Audit and Messaging participants. Native checks also passed the no-self-registration
boundary, missing-supplier refusal and actual mapped-source capability denial.

FixedDelay retains one designated Task/predecessor/successor, preserves accepted
active source facts during a pending desired move, and holds unresolved outcomes
or unavailable targets. The native cases passed WORK-160's authoritative
predecessor transitions, including actual committed-original lookup and typed
recovery followed by exactly one successor, default cancellation pause, explicit
resume, disabled-target hold, handled-predecessor delay edit and a pending desired
source move. The one-tick case retained its exact intended instant. Reported
builds, registrations and acquisition fields keep their actual evidence scope.
Full worker entry, application workload/lease enforcement, process interruption
and delivery remain with WORK-161/162/169; this draft claims none of those gates.

Independent source review identified and corrected the nullable no-next boundary,
retained active designation, exact-instant storage and joined-owner cleanup
issues. The focused qualification has no remaining failing Calendar case.

## Controller closeout

The final record is `.cis/local/scheduler-intake/work159-160-final-results-20261128.json`,
SHA-256 `b1ed272f1fda912dcc9c1aa9c8d52321a6bfd06efda0a3ac29519fbe87de0a9c`.
All 1,967 frozen inputs were checked against the four expected test-only changes.
Product Core/Service bytes remain unchanged. The existing strict guard passed
the 11-case pure report and final two-case successor report. Original failed
batch reports remain failed; their unchanged passing cases are explicitly reused.
All observed owned service containers are absent, with no running containers
and Docker restored to 1,622,988,608 counted bytes.

Supported CIS progress and transition records are
`work159-final-progress-20261128.json` and `work159-complete-20261128.json` in the
existing scheduler intake directory. External logical attempt 3 remains counted;
no direct-command CIS attempt was invented or closed. Shared source estimates
and actual native/metadata costs remain additive under the original limits.
