---
title: "RM-10 WORK-160 durable history and recovery verification"
type: verification
status: Draft
change_id: CIS-0030
task_id: WORK-160
native_evidence: seven-component-cases-passed-with-focused-reuse
---

# WORK-160 verification

WORK-160 supplies durable attempt admission, sequenced reports, authorized history,
original-result reconciliation and bounded retention under the existing WORK-090
owner and unchanged shared limits. Earlier completed work, accepted results and
accounting remain preserved. All seven selected WORK-160 native component cases
pass through focused reuse. Final result binding and current metadata reconciliation
are complete; CIS records WORK-160 Complete under the original shared limits.

## Completed checks

| Check | Actual observation |
| --- | --- |
| C# metadata compatibility | Ordinary pinned Unit build passed with zero warnings/errors. The affected contract, catalog and wire selection passed 164 cases, zero failed/skipped; the strict report guard passed. |
| C# public client | Ordinary pinned Unit build passed with zero warnings/errors. The affected client selection passed 37 cases, zero failed/skipped; the strict report guard passed. |
| TypeScript wire/reconciliation | Pinned workspace compilation and 160 affected Node cases passed, zero failed/skipped. |
| TypeScript public client | Nine distinct cases pass by focused reuse: the first run had eight passes and one failure caused by a test expecting `invalidResponse` instead of the existing public `protocolFailure`. Only that test expectation changed; the one affected test then passed. The original failed log and its cost remain retained. |
| Retry policy | Two pure retry cases passed within the combined 11-case Calendar/retry report. They check the captured initial delay, the first entered failure, doubling and the configured ceiling. The other nine cases belong to WORK-159. |
| Service compilation | The first Service build failed with three compiler errors: two assignments to a read-only detail collection and one missing Calendar import. These were corrected without making the public collection mutable. The subsequent ordinary Integration build compiled the current product and fixtures with zero warnings/errors. |
| Scoped formatting | The current source passed the pinned ordinary scoped whitespace formatting and verification gates before the Integration build. |
| Native component qualification | Seven distinct WORK-160 cases pass: five unchanged cases from native v1 and the two corrected fixture cases from native v2. Neither combined run is an all-green report. |

The C#/Node metadata and client selections establish 370 distinct passing cases:
201 C# and 169 Node. With two retry cases and seven native component cases, the
WORK-160 total is 379 distinct passing checks. Reuse is explicit: later
client-only changes do not alter the retained 164 metadata or 160
wire/reconciliation paths. No failed run is rewritten as a pass.

Current component result/input records are
`.cis/local/scheduler-intake/work160-core-results-20261128.json`,
`work160-typescript-results-20261128.json` and
`work160-client-results-20261128.json`. The combined frozen primary source and
assembly anchors are in `work159-160-native-source-20261128.json`. The pure report
is `WORK-159/rm10-w159-calendar-policy-v1/results/work159-calendar-policy.trx`
under the existing `.artifacts/management-portal/CIS-0030` root. Build, failed-run
and strict verification logs remain in that same existing artifact tree.

## Native component observations

| WORK-160 case | Actual passing observation |
| --- | --- |
| Native history authorization/paging | V2: one unchanged native reader session walks all three visible Run pages. Changed query or actor refuses its cursor; exact Task/Job/event grants filter history and captured content stays redacted without its separate grant. |
| Ordinary and late reporting | V1: a live Report-only worker settles normally. Late-only authority cannot enter, a closed original registration needs distinct late authority, and another native owner cannot borrow it. |
| P14 original-result reconciliation | V1: 63 before-entry settlements and one 64th admitted execution retain real typed original-result evidence. A different compatible resolver fills only the reserved terminal record; replay, original build attribution, bounded detail continuation and protected cleanup assertions pass at the component boundary below. |
| Lower terminal sequence | V1: identical terminal replay is idempotent, conflicting or obsolete reports refuse, newer progress/summary/settlement facts survive, and retained summary contracts remain usable after current catalog retirement. |
| Retention and quota | V1: an unresolved attempt pins its old registration. Unrelated settled detail compacts, an aged daily aggregate releases exactly its charge, and compact Run/receipt/provenance bytes remain unchanged. |
| Version-13 migration | V2: the real previous physical layout is reconstructed; ordinary validation refuses version 13 without repair. Explicit migration preserves pending/cancelled Run bytes, capsules, receipts, settings references, reservations and quota, then validates version 14. |
| Captured retry timing | V1: the first entered safe failure waits the captured initial five seconds, increments the actual business count once and transfers existing reserved capacity without a second quota charge. |

Combined native v1 finished with 6 passed, 15 failed and 0 skipped in 6 minutes
2 seconds. Five passes belong to WORK-160; the sixth is the WORK-159 no-supplier
case. The two WORK-160 failures were fixture errors: the paging test minted a new
JWT for an unchanged page walk, and the migration fixture retained the current
schema-version CHECK while reconstructing version 13. The Calendar fixture also
needed its declared nested-object default. These are three test-file corrections,
recorded with exact before/after hashes in
`.cis/local/scheduler-intake/work159-160-fixture-correction-v2-20261128.json`.
Core and Service product assembly bytes are unchanged.

Only the 15 affected failures ran in v2: 13 passed, 2 failed, 0 skipped. Both
WORK-160 cases pass; the remaining failures are WORK-159 successor-waiter tests
and do not make the whole report green. The five unchanged WORK-160 native passes
remain valid without repeating the long P14 case. Original reports remain at
`WORK-160/rm10-w160-history-calendar-native-v1/results/work159-160-native.trx` and
`WORK-160/rm10-w160-history-calendar-native-v2/results/work159-160-native-v2.trx`
under the artifact root above. Both failed batch reports and their costs remain
retained.

Both runs exited after owned framework/container cleanup. The corresponding
`work159-160-native-v1-cleanup-20261128.json` and
`work159-160-native-v2-cleanup-20261128.json` records are retained in the existing
intake directory. No recorded service container remains; Docker returned to its
counted 1,622,988,608-byte baseline. Root will bind the final reports/source hashes
and accounting after the remaining Calendar-only qualification.

Independent review covered the actual store/schema/retention implementation by
the service author, Service authorization and transaction boundaries by the root
reviewer, and the Calendar/schema integration review. Required partial-history
projection and captured retry-delay findings were corrected before qualification.
Review and these component passes do not establish the later worker/process gates.

## Evidence boundaries

Management HTTP checks use genuine signed native callers, actual registration
ownership and exact resolved resource grants. Worker build labels and reported
ownership generations remain observations; they are not binary attestation,
native lease proof or evidence of callback entry. The durable admission surface
does not install the later dispatcher.

The P14 fixture uses the existing real PostgreSQL Operations participant to
exercise an original transaction, its registered typed result codec, exact
operation name/scope/key and a producer attempt ID persisted in that transaction.
It separately exercises native Management report/reconciliation authority. The
participant's canonical application/environment identity comes from the fixture
process (`cislib-rm04-tests`), whereas the captured Scheduler Job owner is
`managed-a`. This therefore does not establish the complete five-part
`OperationIdentity` binding of an actual managed-a worker, an end-to-end Jobs
callback, a killed/restarted dispatcher or process/artifact A/B execution.
Those integration and process obligations remain with WORK-161/162/169. No local
identity replacement or fabricated worker credential is used to close that gap.

Source review corrected partial-detail projection: a raw internal Run whose
logical attempt count exceeds retained attempt rows exposes compact Run and
provenance with unavailable detail; it does not return a misleading partial
history. Unauthorized content remains redacted, and zero never-attempted history
remains distinct. The passing P14 native regression first cleans one eligible
row, verifies unavailable detail and explicit expired attempt-page disposition,
then removes the remaining detail through a bounded batch.

Settled detailed history is eligible after 30 days; daily aggregate statistics
expire after 180 days. Protected compact Run/provenance and event receipt/duplicate
facts are separate. No safe replay cutoff is established for those compact facts,
so they retain their exact logical quota charge and apply backpressure to new
admissions at capacity. The passing 180-day check ages only the daily statistic
and releases its exact charge while Run/receipt bytes and unknown responsibility
remain protected. It does not introduce a compact-identity purge.

This component evidence does not establish release readiness, external deployment
qualification or completion of the later worker/process/security tasks.

## Controller closeout

The final input/result record is
`.cis/local/scheduler-intake/work159-160-final-results-20261128.json`, SHA-256
`b1ed272f1fda912dcc9c1aa9c8d52321a6bfd06efda0a3ac29519fbe87de0a9c`.
All 1,967 inputs match the retained snapshot plus four expected test-only changes;
product Core/Service bytes are unchanged. Strict guards passed the 164- and
37-case C# reports, the shared 11-case pure report and final two-case native report.
No passing subset of an original failed TRX was manufactured. The seven native
WORK-160 observations remain bound to their actual original reports and explicit
reuse assessment. All three native runs joined owned cleanup; no containers
remain and the counted Docker baseline is 1,622,988,608 bytes.

`work160-final-progress-20261128.json` and `work160-complete-20261128.json` in the
existing scheduler intake directory record the supported CIS closeout. Plan
validation reports no errors or warnings. External logical attempt 4 remains
counted; no direct-command CIS attempt was invented or closed. Cumulative shared
source/native/metadata consumption and historical results remain preserved.
