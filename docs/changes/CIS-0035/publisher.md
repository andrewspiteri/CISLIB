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

## Guarded body candidate

The [projection and parameters](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.ExpiryRead.cs)
at `574c22be632a0f5370600fa253cb4e05ce922924` extend the read owner only.
PostgreSQL projects the body from the same materialized locked tuple,
avoiding a second lookup under an earlier statement snapshot. One
post-lock clock observation governs both the returned metadata and CASE
expression. Caller shape, lease precision, binary digest, immutable lifetime,
route, contract, store, state, authorization fence and lack of prior
confirmation must all agree before PostgreSQL returns the envelope.
The store checks exact metadata, length, decoded bytes and digest.
The v2 path and the acquisition and completion of each owner remain
unchanged. No migration, DDL, package version, index or dependency pin changed.

The statement still carries the version and activation guard and uses
the original migration fallback. Admission and settlement retain their
metadata-only locks and guarded writes. Combining those statements
would require reproducing the current duplicate, expiry, retry,
uncertainty and late evidence classifications while verifying exactly
which mutation happened. Both retain a primary-key lookup, trigger and
independent commit. No equivalent single-dispatch write was demonstrated
in this experiment.

### Local comparison

Each run used the same five rollback trials per statement and plan mode
and ten sampled owner calls per stage and size. The candidate needed 140
plans after the body lookup was removed. Results below include all three
local screens. The intermediate implementation still relied on the validated
reservation and length equality for the size check. The final implementation
also validates the declared length immediately before materializing bytes.
In the intermediate run even the unchanged 600-row generic reserve took
41.793 ms and its commit 28.344 ms, compared with 9.366 and 6.724 ms on
the baseline. This host variability prevents interpreting the local
client medians as a causal throughput effect.

| Rows | Version | Read commands | Shared hits | WAL bytes | Custom plan / execution ms | Generic plan / execution ms | Call / rollback ms |
|---|---|---:|---:|---:|---|---|---|
| 200 | Pinned | 2 | 5 + 2 | 54 + 0 | 0.709 + 0.312 / 0.479 + 0.144 | 0.616 + 0.242 / 0.498 + 0.151 | 6.444 / 1.905 |
| 200 | Intermediate | 1 | 5 | 54 | 0.775 / 0.533 | 0.752 / 0.536 | 10.803 / 7.063 |
| 200 | Final | 1 | 5 | 54 | 0.695 / 0.402 | 0.691 / 0.417 | 5.084 / 2.904 |
| 600 | Pinned | 2 | 6 + 3 | 54 + 0 | 0.617 + 0.255 / 0.381 + 0.119 | 0.566 + 0.236 / 0.382 + 0.129 | 7.517 / 1.997 |
| 600 | Intermediate | 1 | 6 | 54 | 0.862 / 0.569 | 0.783 / 0.571 | 14.808 / 19.290 |
| 600 | Final | 1 | 6 | 54 | 0.751 / 0.522 | 0.728 / 0.423 | 5.065 / 2.554 |

The plus signs separate the medians of distinct statements. At 600 rows
the custom execution time alone did not improve. Planning and shared
buffer visits declined. Both plan modes kept the schema and outbox
primary keys, with zero median physical reads. Neither read invoked a
trigger. The reservation, admission and settlement writes retained their
trigger, command counts and WAL medians. PostgreSQL CPU time and the cost
of each individual constraint were not independently measured here.
An integrated decision requires matched Ledger observations.

### Candidate verification

The Release build completed without warnings and the scoped whitespace
verification passed. Both versions passed the 92 offline publisher and
expiry cases. The intermediate PostgreSQL run passed 26 expiry cases
and the probe. The final provider passed 28 expiry cases and the probe.
This includes the injected zero and oversized native result length
before decode, invalid alias claims, lease rounding and post-lock expiry.

| Private local artifact | SHA-256 |
|---|---|
| candidate1.json | `4214dddbb43d3c0147749eaf4ebdfd8285842a4eeaa7ffb43cd45b28306e62f9` |
| candidate2.json | `c7836ca3c5c7907e00fd2f18e2a113c64f01743046e413847fde23e06c7fd699` |
| candidate2/run.trx | `34126cdf8d89d861ee5c171f10359129336ac72a96de4b5f759d1dc1ad7d861f` |
| final-unit/run.trx | `440e0690cfdc3415b2d73dab23e7d777851d58d159b5d88b448ef3794750de99` |

### Safety and quality checks

The first combined collector run passed its 32 PostgreSQL cases. Seven
TLS RabbitMQ tests stopped before publishing because selecting only
the shipping collector bypassed the ordinary service-test identity.
The rerun imported the unchanged shipping collector into the existing
strict service profile. The identity guard and all production settings
stayed in place. The complete rerun passed the repository service
report check with 42 passed, zero failed, zero skipped. It covered
31 expiry cases including two real lock waits for confirmed and rolled-back
settlement, three migration cases, a private native guard mutation probe
and seven TLS RabbitMQ cases. The latter exercised ordering, stop,
requeue with preserved bytes and ordinal, acknowledgement, unroutable
publication and broker application restart. These are native provider
checks, separate from a funded Ledger run.

An additional [activation check](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageOnlineMigrationTests.cs)
extended the fresh runtime login case. The deployed role claimed the actual
finite event, denied a mismatched fence and read the exact digest from a
new owner. Its focused repeat passed the native report check. The original
application and security settings were retained.

Scoped shipping coverage used the repository Cobertura collector and
the provider revision above. The full new projection file reached 55/55
executable lines and 28/28 branches. Read and lock change ranges in
`PostgreSqlMessagingStore.ExpiryAdmission.cs` (27–28, 47–52, 185–199,
201–204, 218, 274) reached 27/27 and 8/8. The shared decoder ranges
in `PostgreSqlMessagingStore.cs` (472–494) reached 9/9 and 6/6.
The combined 91/91 and 42/42 apply to those ranges only.

The private native SQL probe changed one predicate at a time in a
disposable PostgreSQL read owner. For 20 mismatched bindings the original
projection returned no bytes and removing the corresponding predicate
exposed the exact original bytes. For five live eligibility predicates,
the normal projection returned the exact bytes and negating the tested
predicate suppressed them. All 25 mutations were detected. The test
rolled back the read owner and kept real locking and schema validation.
These SQL controls do not replace C# mutation testing.

| Private local artifact | SHA-256 |
|---|---|
| SqlMutants.cs | `2122690bb2fac57c4acc4ad66fcf1d8a419ab36f2581e15c437f6290cf57524e` |
| mutation.targets | `dbc7f7b80d3f2220bf5814294f9fe155a5f6b95aaa570c2d2d5b79ed1f93614f` |
| coverage.runsettings | `9995d5f9f6d5cbc792627e298852647067e90f6ce78986970b9b64e00fc77ce8` |
| coverage2/run.trx | `5fcc7fe1984d9d8ad767f9a6192757870512c7364bbd40fc0984f6c227bf36b5` |
| coverage2 Cobertura XML | `7495183ae6e0561baacc272f85a2c4cf2a9961506225d3809f258d5e440cf365` |
| activation/run.trx | `eb27bcb923fa17bc49abcc1ebc71dacbd6483b25acbf87b93c6aef1771d7dd2d` |

### C# mutation checks

Stryker 4.16.0 ran from `implementations/csharp/src/CIS.Core` with
`CisMutationTesting=true`, Release, VSTest, Complete mutation level,
per-test coverage, one worker and the normal 90% break threshold. The
first selection used eight integration cases and the provider ranges
listed above, expressed as character spans for the pinned files.
The entire new projection file was included. The report classified
91 of 96 eligible mutants as killed (94.79%), with five survivors, zero
timeouts and zero errors. This is scoped evidence. Stryker also
instrumented unrelated code while compiling. The global rollbacks for
non-compiling mutations do not count as kills. Within the projection
file nine generated mutations failed to compile and one enclosing block
was ignored by Stryker. None was credited to the score.

| Source | Killed / eligible | Survivors |
|---|---:|---|
| ExpiryRead | 62/64 | Two printable-character boundary substitutions on the store alias. Space and tilde are outside the installed alias grammar. |
| ExpiryAdmission | 19/20 | One continuation-context Boolean on the read await. The broader suite separately exercises the caller synchronization context. |
| Shared reader and decoder | 10/12 | Two inclusive length boundaries. |

The initial decoder result exposed a test gap. A malformed native result
can claim a representable size different from the expected one. The new
cases inject exactly 1 and 1,064,960 bytes as the declared size without
altering the database. Those values must reach the immutable fence check
and return StaleFence. The existing zero and oversized cases still require
InvalidDataException and rollback-only ownership.

The focused rerun covered the same twelve shared decoder mutations
with ten native cases. All 12 were killed, with zero survivors, zero
timeouts and zero errors. The full 96-mutant selection was not repeated.
A standalone no-dependencies test invocation during the Stryker rebuild
could not find the Core reference assembly and did not execute. After
the mutation run, the ordinary build with project references restored
the native test assembly. All four boundary cases passed the strict
service report check. The test-only follow-ups left shipping sources
unchanged.

| Private local artifact | SHA-256 |
|---|---|
| stryker2.json configuration | `689d3d18d620e8bf429ed0e6b19dd790e2a2fc22683b8516363fac6f2a3363d1` |
| First Stryker report | `139b81a557b3ed8c1a5453a0571288d7048b5285fec771b5119a605b3e6b7316` |
| decoder.json configuration | `63034dba91f2a5eeb0977c160bc78de5bd0ca5764a5b77b3001f69da52dbd9bb` |
| Focused decoder Stryker report | `49b041cac5c43d1dcd7ed323b96c6f32ba7463c9caca48d2cf746a69331b558b` |
| bounds-final/run.trx | `ce1e0f92e4edfd459d8a2b81d870290b1b6a1371e3b47c076d5efb9713e4199a` |
