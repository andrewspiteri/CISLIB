---
title: PostgreSQL original delivery and receipt verification
type: verification-record
status: draft
change_id: CIS-0035
---

# CIS-0035 receiver SQL investigation

This record covers the shared PostgreSQL inbox provider for Ledger CIS-0045 F07.
The receiver owns the financial event's durable processing evidence. The application
still owns handler work and its transaction. The baseline uses CISLIB
`25b4a828ce5f0d2f5ad968e350ff073e712cccb8`.

## Control before the SQL change

The [native fixture](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageProcessingPlanTests.cs)
captures command text, values and native argument types from a successful original
claim and completion, then rolls that owner back. Each disposable v3 schema has
one established budget owner, either unlimited or capped at 2,000,000 bytes.
It receives 200, then 600 handled records and published outbox records with
900-byte synthetic bodies. The same backend first fills processing while outbox
is empty. It then fills outbox, so a cached trigger plan can span the initial
growth. Each size is observed before and after explicit `ANALYZE`. At 600 the
before case still has statistics from 200.

The [control results](assets/receipt-same-session.json) include both storage
modes, automatic, forced custom and forced generic plans, and the 24 groups'
server statistics. Twelve `EXPLAIN (ANALYZE, BUFFERS, WAL, FORMAT JSON) EXECUTE`
trials per group give 288 rolled-back owners. The medians below use executions
6 to 12, after the automatic planner's initial five custom plans. Each trial
checks the handled row's XID, state, version, both null anchors and the actual
budget. The observer separately samples `pg_stat_xact_user_tables.seq_tup_read`
around each command to identify sequential outbox visits, including nested work.
Each profile output and TRX is hashed in the results. Raw plans stay local.

| Unlimited automatic control | Claim hits | Completion hits | Outbox rows scanned in each command | Completion trigger µs | Completion execution µs |
| --- | ---: | ---: | ---: | ---: | ---: |
| 200 before statistics | 40 | 37 | 200 | 81 | 543 |
| 200 analyzed | 11 | 8 | 0 | 67 | 519 |
| 600 before refreshed statistics | 12 | 8 | 0 | 78 | 602 |
| 600 analyzed | 12 | 8 | 0 | 74 | 574 |

The automatic plan switched to generic on execution six. The processing update
used `processing_pkey`. Its conditional reply subplan used
`outbox_handoff_identity` with **zero loops**. The outbox work instead ran in
`processing_finite_source_anchor` on insert and again on update because the
generic completion assigned `reply_id` even when it was already null. A separate
exploratory control populated from another session and saw no initial scan.
This is a plan-sensitive cost. It need not occur on every installation.

The installed marker and established owner each occupied one scanned page.
An unlimited original needed two commands. A finite original added the required
conditional budget update after a successful insert. That update took three
shared hits and 72 WAL bytes at the median in each automatic group. No redundant
initialization was observed. Both accounting and first-use arbitration stay intact.

## Proposed bounded change

For a fresh version-one completion with no reply, recheck both null anchors in
the guarded update and leave both columns untouched. Keep the claim insert,
marker, binding, identity, transaction, ordinal, generation and retention checks.
All later versions and attached replies keep the generic checks. This targets
the second trigger only. It leaves the insert cost and both logical stages
in place and needs no schema change.

## Reproduction and limits

From `implementations/csharp` with the locked dependencies restored and Docker
available, run the focused integration profile with the pinned SDK.

```powershell
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-restore --settings tests/CIS.Core.IntegrationTests/service-tests.runsettings --filter "FullyQualifiedName~PostgresMessageProcessingPlanTests" --logger "trx;LogFileName=receipt.trx"
```

Both control cases passed with the PostgreSQL 18.7 Testcontainer on Windows.
A preliminary reader expected an integer where PostgreSQL returned decimal
row counts. That attempt failed before measurement and was excluded. The
instrumented execution times include nested trigger work. They exclude driver,
broker, handler, transaction commit and acknowledgement waits. The profile
isolates database work and establishes no throughput, CPU or release result.
