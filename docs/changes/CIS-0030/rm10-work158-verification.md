---
title: "RM-10 WORK-158 event and manual admission verification"
type: verification
status: Draft
change_id: CIS-0030
task_id: WORK-158
native_evidence: twenty-five-distinct-checks-passed-with-focused-reuse
---

# WORK-158 verification

WORK157 is Complete with its retained59 distinct passing checks. WORK158 is
InProgress under the same WORK090 accounting owner, approved outcome and unchanged
physical/time/attempt limits. Historical CISLIB adoption owners and RuleEngine
work remain preserved. No accepted historical test is rerun by this task.

The actual primary source now contains explicit schema13 admission storage,
source-keyed original receipts, immutable active captures, runtime mapping,
task-specific manual admission and pending cancellation. Six selected-only HTTP
handlers use native source/request/read authority. Audit and one payload-free
nonempty-work wakeup share the original existing Messaging transaction. This is
qualified task foundation. All25 distinct selected checks pass, including17
native cases. Later attempt/history and actual worker delivery remain separate.

## Current checks

| Check | Actual observation |
| --- | --- |
| Scoped production format/verify | Passed `rm10-w158-service-format-v1` and `rm10-w158-service-format-verify-v1`. |
| First production build | Failed two API uses: assigning a copied read-only receipt collection and calling a Core-internal JSON helper. Both are corrected without changing public DTOs or relaxing strict validation. |
| Integration scoped format/verify | Passed the33-file current source selection in `rm10-w158-integration-format-v1` and its verification phase. |
| First Integration build | Production compiled; the new manual mapper case had one missing parenthesis. Corrected; failed output/cost retained. |
| Corrected scoped format/build | Passed `rm10-w158-integration-build-v3`, zero warnings/errors, after resolving the test syntax and nullability annotations. Corrected scoped verification passed. |
| Eight pure mapper checks | Passed8/8, zero failed/skipped, `rm10-w158-mapping-v1`. |
| First seventeen native SQL/HTTPS/Messaging checks | Actual run `rm10-w158-native-admission-v1`:3 passed,14 failed,0 skipped. All accepted-write paths hit the same timestamp SQL parameter mismatch; the participant fault case exposed the exact exception. Failures and costs retained. |
| Native SQL correction | Original canonical timestamp string uses an explicit timestamptz cast, and nullable manual UUID uses a UUID cast. Parameter helper, stored body bytes, accounting and result facts are unchanged. Independently reviewed; `rm10-w158-integration-build-v4` and scoped verification passed with zero warnings/errors. |
| Focused native retry | `rm10-w158-native-admission-v2` passed14/14, zero failed/skipped. Three unchanged validation/refusal rows from v1 are reused, giving17 distinct native passes. No unresolved failure remains. |
| Strict report verification | Existing unchanged verifier passed8/8 mapper and14/14 retry reports in `rm10-w158-mapping-report-v1` / `rm10-w158-native-report-v2`. The original failed17-case report is preserved as failed. |
| Owned cleanup | Four PostgreSQL/RabbitMQ containers are absent, reports unchanged, no run-level infrastructure/cleanup warning, and Docker returned to its counted1,622,988,608-byte baseline. |
| Independent source review | DB/schema/mapper reviewed by the service author; service/mapper/native cases reviewed by the DB author, excluding their own production code. Required findings below were corrected; runtime acceptance remains pending. |

SDK10.0.401 and .NET/ASP.NET10.0.12 remain pinned with roll-forward disabled.
Existing MSTest, real owned PostgreSQL18.7/TLS RabbitMQ4.4.1 and the ordinary
Integration project provide the checks. There is no new test harness or provider.

## Required findings addressed in source

- Audit/Messaging callbacks run sequentially outside native SQL callbacks while
  the same original transaction retains its locks; no reentrant ADO work.
- Complete per-run64 ordinary plus one terminal record budgets are charged once.
  A separate bounded mutable-run body reserve lets pending cancellation settle
  at full quota without acquiring fresh space. These are logical reservations,
  not synthetic attempts or a physical database-size promise.
- Protected original receipt target tuples remain independent of optional run
  detail/capsules. Replay uses the retained source revision and original complete
  selection, including zero. Disclosure is freshly all-or-nothing and omits both
  IDs and count when not fully authorized.
- Current source permissions are rechecked after awaited native work. Pending
  cancellation rechecks the exact RunCancel/OperationsRead bundle after the
  native control wait; denial rolls back before Audit and commit.
- Manual requests neither invent missing provider fields nor impersonate an
  executor. Constant-only compatible input works through an explicit trusted
  manual mapping path; required event-derived input refuses. Run-only operators
  retain a separate capability from configuration changes.

The first-source and Integration input inventories are retained in the existing
`.cis/local/scheduler-intake` directory. All failures and exact native/metadata
durations remain additive in the existing journals. The shared cumulative
WORK090 source estimate is9hours: retained WORK1577hours plus2hours for all
WORK158 controller/author/reviewer work so far. External logical attempt2 follows
WORK157 attempt1; zero native CIS counters are not free capacity. The separately
reserved CIS source-repair subset remains unchanged.

The1937-input current source/assembly snapshot is retained at
`.cis/local/scheduler-intake/work158-native-source-20261128.json`. It binds the
initial native execution; its subsequent SQL correction is confined to the
owned admission Writes file. The eight pure results and three unchanged native
validation/refusal results remain valid. The original failed report remains
failed; a later passing retry does not rewrite it.

The final result/reuse record is
`.cis/local/scheduler-intake/work158-final-results-20261128.json`, SHA-256
`efd1df00b4e2d655d36df2e1f849bd9a3bfbe160901d40f3ccac070a19e5662d`.
It binds the final build/assemblies, one expected source delta, all report hashes
and the three reused native cases. The corrected write is not reached by those
refusal rows. The four-container cleanup record is retained alongside it.
Final admission measured6,172,307,226 bytes in the unchanged physical pool,
leaving203,034,854 bytes above the64MiB reserve. Shared actual source/native/
metadata consumption remains additive; no counter or allocation was reset.

CIS records WORK-158 Complete. Final plan validation reports no errors or
warnings; controller progress retained the externally counted logical attempt.
Subsequent source changes and verification belong to their own existing leaves.

## Evidence boundaries

Native event/manual/cancel and receipt tests use actual signed native identities,
independent product roots and current exact resource grants. Fault rows use the
existing native commit boundary, real Audit and Messaging participants; their
selection callback is explicitly participant-level, not native authentication.
Control tests prove the actual retained SQL lock boundary without inventing a
WORK160 attempt or callback. One terminal-detail removal fixture checks compact
receipt dependencies; it does not qualify WORK160 age selection or quota pruning.

Actual attempt/history insertion, worker entry/credential checks, typed handler
result recovery, calendar production and RM04 dispatch remain with their existing
owners. An unavailable original business-result contract stays absent; a summary
contract or execution label cannot manufacture it. No release, external database,
full qualification campaign, push or merge is included.
