---
title: Finite publisher PostgreSQL baseline
type: verification-record
status: draft
change_id: CIS-0035
---

# Finite publisher baseline

## Scope and hypothesis

CISLIB `25b4a828ce5f0d2f5ad968e350ff073e712cccb8` provides the finite
store used by Ledger `522410de0d13cd39d6936df43daa261fba439e70`. This record
isolates the PostgreSQL provider using a synthetic finite event. Ledger's
ordered reservation, authority and association checks and the transport
must be measured separately in the consumer harness.

The [reader](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.ExpiryAdmission.cs)
locks a finite row with the schema and activation guards. It observes
database time after the lock, checks the immutable identity, deadline,
lease and confirmation, then reads the same row again by primary key.
One dispatch could return the exact eligible body without returning
any bytes on a mismatch. A benefit would be reduced driver wait and
one fewer lookup. The server still needs the schema gate, row lock,
post-lock time, payload eligibility check and exact byte validation.

[Admission](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.ExpiryAdmission.cs)
and [settlement](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.ExpirySettlement.cs)
both lock, classify and conditionally write. Each write checks the
finite identity and evidence constraints and fires the
`outbox_expiry_immutability` row trigger. Folding either into a guarded
write must preserve duplicate, expired, displaced, unknown, conflicting
and late evidence decisions and propagate any missed expected mutation.
A normal confirmation alone cannot establish that equivalence.

The [publisher](../../../implementations/csharp/src/CIS.Core/Messaging/Runtime/MessageOutboxPublisher.cs)
requires clean completion of the finite read owner before allowing admission.
The rollback path requires an observed clean rollback. Admission must be
known committed before a native call. No database owner spans broker I/O.
The native observation requires a separate settlement commit.

## Local measurement

Windows Docker Desktop, Testcontainers, PostgreSQL 18.7, two-CPU quota,
512 MiB server limit, fsync, synchronous commit and full-page writes on.
Each fresh v3 fixture staged 200 or 600 finite events, then ran ANALYZE.
The private C# test captured the provider commands on a real transaction,
including their parameter types and values. It rolled back the operation
under inspection and replayed those commands in order in disposable,
rolled-back transactions. Each plan used PREPARE and EXPLAIN with ANALYZE,
BUFFERS, WAL, TIMING OFF and JSON, once per prepared statement. For each
cardinality and plan mode there were five trials per statement, 160 plans
in total. Plan times include PostgreSQL execution under instrumentation.
Warm plan reuse was outside this screen. No database changes from EXPLAIN
were committed.

Medians at 600 rows. Times are milliseconds. Hits and WAL bytes are the
top-level counters. Custom and generic plans picked the same indexes.
All statements in this table had zero median shared read blocks.

| Command | Custom plan | Execute | Generic plan | Execute | Hits | WAL bytes | Trigger calls |
|---|---:|---:|---:|---:|---:|---:|---:|
| Generic reserve version | 0.118 | 0.106 | 0.117 | 0.131 | 2 | 0 | 0 |
| Generic reserve one | 1.030 | 1.389 | 0.918 | 1.376 | 24 | 1,280 | 1 |
| Read lock | 0.617 | 0.381 | 0.566 | 0.382 | 6 | 54 | 0 |
| Read envelope | 0.255 | 0.119 | 0.236 | 0.129 | 3 | 0 | 0 |
| Admission lock | 0.579 | 0.344 | 0.525 | 0.358 | 6 | 54 | 0 |
| Admission update | 0.300 | 1.032 | 0.347 | 1.178 | 7 | 285 | 1 |
| Settlement lock | 0.640 | 0.401 | 0.587 | 0.401 | 7 | 54 | 0 |
| Confirmed update | 0.295 | 1.183 | 0.356 | 1.221 | 14 | 598 | 1 |

The version read used `schema_version_pkey`. The generic reserve update
used `outbox_admission` and `outbox_pkey`. Each finite lock used
`schema_version_pkey` and `outbox_pkey`. Each follow-up used
`outbox_pkey`. At 200 rows, the read lock and envelope visited five and
two shared blocks respectively. The admission and settlement updates
visited six and twelve. Their custom-plan execution medians were 1.363
and 1.402 ms. Neither cardinality showed a scan explaining the owner waits.

A separate serial sample from the same fixtures, ten warmed calls per
stage and size, recorded the median awaited provider call and completion
time in milliseconds. There were two provider commands per stage.
Completion is a distinct rollback for the read and a commit otherwise.
Each sample started after opening the owner. The test injected a confirmed
outcome to exercise the native SQL and did not publish to a broker.

| Stage | 200 call | 200 completion | 600 call | 600 completion |
|---|---:|---:|---:|---:|
| Generic reserve one | 8.178 | 6.475 | 9.366 | 6.724 |
| Read | 6.444 | 1.905 | 7.517 | 1.997 |
| Admission | 7.630 | 6.486 | 8.851 | 6.821 |
| Settlement | 8.319 | 6.358 | 9.316 | 6.387 |

Driver awaits include client work, transport and scheduling. A commit
await does not measure isolated WAL sync time. These local medians do
not predict integrated throughput or concurrent publication cost.

## Verification and custody

The pinned Release integration run passed 24 expiry cases and one private
probe. Two additional [read-fence tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageDeliveryExpiryTests.ReadFence.cs)
passed on the original provider. They inspect returned PostgreSQL columns
before the public API classifies the read. A changed identity or fence,
a sub-microsecond lease mismatch, or waiting past expiry must return no
envelope bytes. The exact live fence must return the original wire bytes.

The initial diagnostic failed to parse a fractional EXPLAIN row count.
It was excluded. An unsupported test CLI switch stopped another invocation
before tests. After correcting the parser and invocation, both completed
runs reported zero failed or skipped cases. The temporary probe was linked
only into the integration test project. The shipping source, release pin
and installer were unchanged.

| Private local artifact | SHA-256 |
|---|---|
| Probe.cs | `d01ab969cad0bebd6c00cb17615c956423176de06b3b7c67a8c8fa1ca9d9d4d4` |
| probe.targets | `ccbbf11f60fbe529b9db9e84c5b0f7a39c37255e44bf0a2c9db60df97c08f07d` |
| base3.json | `f83a0a01a15ce579bffb4d8d64ee7d3936b363633ae4a4934a703f95699d971a` |
| base3/run.trx | `2886ab3870e09c247ac490039f52eb2b54b520d14a02e997ec88f812b9477cf1` |
| fences/run.trx | `f332e086a47c7ff76bc27aa777cbb357350f792a1bef39ef0549c942224ea369` |

This is provider attribution and pre-change regression evidence. A matched
consumer comparison and failure-path qualification are required before
selecting a change. L050 remains open.
