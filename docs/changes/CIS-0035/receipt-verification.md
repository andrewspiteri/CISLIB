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

## Candidate implementation and safety boundary

The provider change at `6002a42d6aac9d3afb0938a217b42e873b5d2f3b`
keeps one processing update with one installed marker check. A version-one
completion without a reply rechecks `handoff_id IS NULL AND reply_id IS NULL`
and leaves both columns untouched. It no longer binds a reply ID or mentions
outbox in that statement. Attached replies and later versions retain the entire
linked-reply proof, including the owner, original key, role, XID and ordinal.

A legitimate version-one Ready row cannot contain either anchor. The original
insert validates both as null. Retry scheduling, terminal disposition, retry
acquisition, redrive and terminal reply attachment all advance the version.
Merely staging a reply creates its outgoing row. It does not set the inbox
pointer. If arbitrary handler SQL changes either anchor under version one,
the receipt now fails closed and the original owner rolls back. The initial
claim, application handler, completion, final commit and broker acknowledgement
remain separate. No migration, physical schema, package resource, deployment
grant or public signature changed.

The [focused native tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageCompletionTests.cs)
compare original delivery with retained retry and exercise altered anchors,
owner XID, generation, ordinal, operation binding, duplicate suppression,
and cancellation before and after the handler. Five preliminary cases on the
old implementation produced three expected failures. Two proved that a
version-one owner could complete after an unexpected anchor was attached.
One observed the unnecessary outbox reference. The other two passed. Two
native cancellation cases were then added.

## Physical comparison

The [same observation profile on the candidate](assets/receipt-candidate.json)
again passed both native cases and all 288 rollback proofs. The unlimited
200-row automatic plan before statistics fell from 37 shared hits and 200
sequential outbox rows to eight hits and zero scanned rows on completion. Claim
still took 40 hits and scanned 200 rows. At 600 analyzed rows completion took
eight hits in both versions. Median completion WAL remained 166 bytes. The
conditional budget charge remained three hits and 72 bytes. The two separate
Windows sessions had different elapsed times. At 600 rows the unchanged claim
rose from 626 to 785 µs and completion rose from 574 to 708 µs. Those times
alone cannot establish a speedup.

The [paired comparison](assets/receipt-paired.json) addresses that variation.
A stale version selects and captures the retained generic statement, then
the probe restores the original version argument. It reuses the same claim
statement and the same original values on one session. Each pair alternates
which completion runs first. Every owner executes under rollback and must
prove the exact receipt and retained budget. Each of four groups has six
warm-up pairs and 32 measured pairs, with the original five custom-plan
attempts included in warm-up. The forced custom mode also affects nested
trigger planning. The two statements keep the same durability boundaries in
the product. The probe does not execute a measured commit.

| Retained rows and mode | Generic planning / execution, µs | Specialized planning / execution, µs | Median paired execution change, µs | Faster pairs |
| --- | ---: | ---: | ---: | ---: |
| 200 before statistics, automatic | 47 / 1,195 | 46 / 879.5 | −270.5 | 26 of 32 |
| 200 before statistics, custom | 483 / 1,180 | 448.5 / 641 | −564 | 31 of 32 |
| 600 analyzed, automatic | 41 / 788.5 | 39.5 / 563.5 | −199.5 | 27 of 32 |
| 600 analyzed, custom | 445.5 / 1,129.5 | 427 / 649.5 | −415.5 | 31 of 32 |

The specialized statement avoided one anchor trigger call per completion in all
four groups, with zero sequential outbox visits and the same median 166 WAL
bytes. It ran faster in 115 of 128 measured pairs. The old and new medians
are computed independently. Paired changes use each adjacent pair's difference.
These observations support a narrower provider statement. Actual consumer
throughput, CPU and end-to-end effects require a separate matched workload.

## Native safety checks

The [quality evidence](assets/receipt-quality.json) records overlapping test
selections. Counts are separate runs and cannot be summed.

- The unchanged control passed 104 neighboring inbox, storage, dispatch and typed
  request tests. The candidate passed 332 offline Messaging unit tests.
- 122 native candidate cases passed across claim return, continuation, original
  completion, storage, linked replies, general store and online migration suites.
  The migration selection included fresh setup and adopted v3. It excluded the
  historical external worker build. No installer resource changed.
- The first RabbitMQ run passed 21 of 23. Conditional fixture cleanup of an
  in-use private reply exchange raised RabbitMQ 406. The resulting retained
  client lease also failed assembly cleanup. No disposable service remained
  after the test runner exited. This attempt remains a failed run.
- A fresh 76-case native coverage run included both affected RabbitMQ cases
  alongside the original, retry, reply and store tests. All passed, including
  service cleanup. No conditional deletion, client drain or TRX check changed.
  The other RabbitMQ selections exercised redelivery, restart, native authority,
  unknown-after-commit, shutdown, changed input, response ownership and typed
  request recovery. These provider cases cannot qualify a Ledger host's strict
  ordered predecessor and retry custody.

The coverage run imported `DataCollectionRunSettings` from the repository's
shipping profile into the strict service settings. It used the real Core
assembly and the PostgreSQL 18.7 and RabbitMQ Testcontainers. The changed span
covered all 35 lines and 10 branches. `CompleteProcessingAsync` covered 57 of
58 lines and 17 of 18 branches. Across the entire pre-existing processing
file the selected cases covered 299 of 313 lines and 130 of 160 branches.
The broader file branch result is below the 90% release threshold. This
focused pass does not establish a release result.

The pinned Stryker 4.16.0 runner selected the changed span at character
offsets 16132 through 18638 in this checkout, using the Complete mutation
level and one VSTest session. The seven focused PostgreSQL cases ran alongside
the existing linked-reply store test. Initially 12 of 14 mutations were killed.
Both survivors removed the reply assignment. The existing generic-path test
now reads back the committed row from a fresh owner and asserts its Handled
state and exact reply record ID. The same selection then killed **14 of 14**
with no survivor, timeout, missing coverage or compilation failure in scope.
Both runs ignored one duplicate block mutation under the standard block
filter. Stryker rolled back compilation errors elsewhere in Core before its
span filter. Those rollbacks earn no credit and carry no release conclusion.

## Plan and page sensitivity

A later integrated observation showed high completion buffer visits and WAL.
The v3 anchor query ran once per original in that cohort, down from twice.
Its measured activity therefore cannot explain the extra completion work.
The workload collected statement counters, without per-command plans or
per-table heap-only tuple (HOT) update counts. The narrow predicate alone
cannot identify the physical access.

Ten [isolated provider diagnostics](assets/receipt-heap.json) used disposable
PostgreSQL 18.7 Testcontainers. Each issued the captured typed claim and
completion SQL against a fresh schema with unique keys, 200 committed setup
pairs and 400 measured pairs. The probe retained synthetic body bytes at a
controlled width and varied database identities independently. It exercised
physical receipt storage only. The probe used no broker or application
authentication and provides no replay, durable consumer or financial proof.
The three private probe variants and their raw reports stay outside the package.

| Width in bytes | Statistics after setup | Other session | Indexed completions | HOT updates | Mean shared hits | Mean WAL bytes |
| ---: | --- | --- | ---: | ---: | ---: | ---: |
| 1,912 | Empty table only | None | 0 | 400 | 206 | 191.04 |
| 1,912 | Analyze | None | 400 | 400 | 8 | 162.03 |
| 1,576 | Analyze | None | 400 | 400 | 8 | 194.02 |
| 1,576 | Vacuum and analyze | None | 400 | 375 | 8.5 | 301.69 |
| 1,576 | Analyze | Retained read snapshot | 400 | 320 | 9.6 | 516.21 |
| 1,576 | Empty table only | Retained read snapshot | 0 | 320 | 167 | 516.02 |

The provider issues neither maintenance command during receipt handling.
These are disposable sensitivity controls. Each trial checked the resulting
handled count and sampled database statistics after both cohorts. In the
last two rows, the same old read snapshot held 80 updates off the HOT path.
Refreshing statistics changed scans to primary-key probes while WAL stayed
close to 516 bytes. A non-HOT update can also require maintenance of the
processing key and unique record ID indexes. In the first two rows, both
were fully HOT and changing the plan alone greatly reduced shared hits.
Neither mechanism proves the exact cause of the integrated WAL observation.

Repeat measurements should collect per-table HOT, new-page update, scan,
index fetch, analysis and live/dead tuple counters, relation pages and sizes
at both boundaries. Match all preparation and maintenance across the two
revisions. No fill factor, schema, transaction isolation, durability or
statistics policy was changed in the provider.
