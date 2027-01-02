---
title: Receipt permissions and pooled plan qualification
type: verification-record
status: draft
change_id: CIS-0037
cis:
  stable_id: cislib:change:cis-0037:qualification
---

# Receipt permissions and pooled plan qualification

This continues the [original experiment](verification.md) under the 2 January 2027 corrective brief, SHA-256 `d2d4205aad675b9443a1829e9da159c17d2ce5f047b709ffefb60bceeb845945`. The [existing proposal](proposal.md) remains proposed. The accepted guard in [PR 29](https://github.com/andrewspiteri/CISLIB/pull/29) is common to all arms.

## Provider identities

| Arm | Source revision | Behavior |
| --- | --- | --- |
| stock | `1a15b811bcfcaa95a7d02e5f5f9691771bba4149` | One unconditional command identity for completion. |
| review | `2c193c57dbb7cc42148a29e7116c6b36865305fb` | Every successful claim or retry requests heap size. |
| candidate | `16e45c49ad5e0e209eba03be702e1e69f466de86` | Default off. Check the actual role once before ownership to enable separate plans. |

The controls were Git source exports. Only the ten measurement sources were copied to their test projects. All referenced providers built from their own sources, and the loaded DLL hash was checked against the corresponding build. The [run manifest](qualification-runs.csv) gives individual report hashes, build hashes, times, revisions and counts. Absolute times use the local Windows clock. This is diagnostic work on synthetic Messaging receipts with PostgreSQL 18.7. No broker, Ledger account or authoritative financial effect participated.

## Permissions and correctness

The [startup preflight](../../modules/messaging/postgresql.md) must run with the effective receiver role and database for the store. A missing heap-size grant leaves the ordinary query available. In a dedicated cluster an actual login with only schema usage, version read and runtime table grants completed original and retry paths. The test removes and restores processing SELECT before ownership, warms both paths, revokes both public heap-size signatures, rechecks the store and confirms the same backend can process both kinds of work. A new session also succeeds. The test checks current and session role, absence of superuser and RLS bypass, a moved physical row and durable redelivery. No production grant changes. Owners must still drain and recheck on privilege changes. This cannot protect an entered transaction against concurrent DDL. It must fail normally, without a fallback attempt in an aborted transaction.

The marker is weakly keyed by participant inside one store. Missing and stale observations cannot authorize the write. Tests cover two stores on one participant, two owners, rollback, disposal and reuse, concurrent independent claims, suppressed retry, bindings, versions, ordinals, generations, exact key, staged reply, journal-side test effect and replay. No locator or extra query is used in the conditional UPDATE. No schema, financial commit, acknowledgement, capacity, receipt-retention or delivery change.

### Rejected alternatives and test corrections

- PostgreSQL rejected both a conditional size call and the same expression inside a conditional scalar subquery on a role without EXECUTE. Checking SQL privileges inside CASE cannot safely replace preflight.
- A discarded prototype used only whether the freshly inserted tuple occupied page 16 or later. Despite passing the ordinary tests and the denied-grant experiment it kept scanning 2,200 rows in the rollback group. In the v3 automatic pool one backend still filtered 12,000 rows while the other used the index. A fixed TID range was also planned as a sequential scan in a separate disposable control, reaching 3,429 shared hits after updates. No locator participates in the retained change.
- The first two test project builds encountered incomplete test partials while the probes were being written. The first page-location matrix also overshot one exact size when two simultaneous inserts allocated different pages. The final matrix holds both connectors, serializes just the three exact boundary measurements and records before and after heap size. Other pool phases run concurrent work. No failed collection contributes to the matched results.

## Reused plans

The [300 batch observations](qualification-growth.csv) contain 100 batches and 1,288 timed rollback pairs per revision. The first study starts with zero or one sampled row. The second warms two physical connectors on eight sampled rows, grows through 15, 16 and 17 pages, then 2,200 and 12,000 synthetic rows. It includes a fresh pool, churn, expired-history removal, VACUUM, normal sampling, automatic eviction after 136 distinct commands and logical copy into a matching fresh schema. Tests compare restored records before running the measurements. The two schema and width profiles are deliberately paired, so differences between those profiles cannot be attributed to either variable independently.

| Automatic planning, reused | Stock full completion hits | Reviewed | Corrected |
| --- | ---: | ---: | ---: |
| Initial zero sample, 2,200 rows | 322 | 9 | 9 |
| v2, 128-byte synthetic envelopes, 12,000 rows | 562.67 | 9 | 9 |
| v3, 1,344-byte synthetic envelopes, 12,000 rows | 2,839 | 10 | 10 |

The reused connection in the v3 automatic pool discarded 12,000 rows on the stock build. Neither corrected connector discarded an unrelated row at that size. Of 80 groups per revision from the boundary onward, 36 stock groups and all 80 groups for each size-aware revision used point access on every sampled connector. Earlier sequential scans are present in the file. The forced-generic cases are private diagnostic sessions. No automatic analysis occurred inside the observed growth windows. Physical reuse included blocks 0 and 1 following cleanup.

The CSV gives total calls, buffer hits and reads, WAL bytes, planning and execution milliseconds per batch. Divide by pairs for per-receipt work. The separate post-batch actual plans contain estimated and actual rows, rechecks, discarded rows and scan-level block counts. A slash separates connectors and normalized statement or plan fingerprints. Prepared-plan counters are cumulative per session. The startup pair in the original growth study is separate. Its first claim initializes the budget and retries. Trigger counts for all ordinary empty-anchor probes remained zero. Neither group averages nor overlapping counters can substitute for end-to-end payment results.

## Committed work


The [committed observations](qualification-committed.csv) cover 4,032 timed durable receipt transactions across twelve fresh schema fixtures. Each fixture starts with a sampled empty heap, commits 16 originals, adds 2,184 nonfinancial history rows and commits another 64 on the same connection. It takes normal sample statistics and uses an independent connector for two groups of 96 indexed receipts surrounding 32 retries and 32 replies. The 384 separate retry setup commits and 384 staged replies are accounted for separately. No retries belong to a financial benchmark. Each fixture verifies all 336 committed receipts and their test effects by duplicate delivery. Post-window plan sampling is outside the commit clocks.

These are individual launch means over both schemas, with equal counts per schema. Each launch has 672 timed completions. Healthy includes both indexed groups, 384 completions. Reused has 128 and retries have 64. Times and CPU are milliseconds per completion. The last two columns include each window's first sample. The CSV separates first-use and subsequent calls. PostgreSQL CPU comes from the disposable container. Application CPU and allocated bytes cover the process and include any background work.

| Order | Revision | All elapsed | Reused elapsed | Healthy elapsed | Retry elapsed | Healthy PostgreSQL CPU | Healthy process CPU | Healthy claim through completion | Healthy commit |
| ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | Stock | 13.732 | 13.833 | 11.617 | 19.047 | 2.503 | 5.900 | 4.930 | 5.138 |
| 2 | Review | 13.240 | 11.491 | 11.953 | 19.154 | 2.540 | 5.330 | 5.017 | 5.346 |
| 3 | Candidate | 17.135 | 12.510 | 15.484 | 26.125 | 3.107 | 7.528 | 6.424 | 7.125 |
| 4 | Candidate | 15.220 | 12.434 | 13.559 | 23.687 | 3.019 | 8.341 | 6.069 | 5.675 |
| 5 | Review | 14.218 | 12.727 | 12.009 | 18.962 | 2.562 | 7.528 | 5.221 | 5.187 |
| 6 | Stock | 13.460 | 12.010 | 12.536 | 15.043 | 2.552 | 6.551 | 5.116 | 5.794 |

The next table combines the two orders to show where work changed. Each cell gives stock followed by the candidate. SQL time includes planning and execution. Transaction time includes the test role, test handler, commit and disposal, with startup preflight outside the timer. Statement times and nested work are already inside the elapsed window.

| Window | Claim SQL ms | Completion SQL ms | Transaction ms | PostgreSQL CPU ms | Process CPU ms | Allocated bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Tiny | 0.567 / 0.684 | 0.542 / 0.628 | 19.43 / 21.86 | 5.75 / 6.28 | 12.94 / 11.23 | 69,180 / 69,709 |
| Reused, stale | 0.350 / 0.373 | 0.871 / 0.331 | 12.92 / 12.47 | 3.26 / 2.72 | 7.87 / 5.31 | 44,120 / 45,207 |
| Indexed | 0.402 / 0.485 | 0.340 / 0.395 | 13.45 / 16.08 | 2.86 / 3.33 | 6.84 / 8.22 | 47,930 / 48,945 |
| Retry | 0.270 / 0.386 | 0.322 / 0.437 | 17.05 / 24.91 | 3.44 / 5.17 | 8.67 / 9.28 | 48,520 / 48,373 |
| Reply | 0.347 / 0.481 | 0.384 / 0.498 | 17.70 / 21.95 | 4.44 / 5.72 | 11.72 / 15.14 | 71,605 / 72,373 |
| Indexed repeat | 0.321 / 0.430 | 0.263 / 0.346 | 10.70 / 12.97 | 2.20 / 2.80 | 5.62 / 7.65 | 43,369 / 44,320 |

### Decision

Retain the accepted provider at `1a15b811`. Do not advance this candidate to integrated testing or adopt its runtime option. The reused connector fell from 193 shared hits per completion to 8.60 in each order. The benefit in committed wall time reversed direction in the second comparison. Healthy elapsed time increased by 33.3% in the first order and 8.2% in the reverse order. Both orders show higher PostgreSQL CPU on the healthy path and additional allocation of about one KiB per indexed receipt. The original unconditional version also fails the least-privilege case.

The Windows lab used local Docker, separate processes and sequential clusters. Time-varying host contention, service scheduling and commit variance affect these small windows. Other offline checks overlapped part of the first stock launch. The fact that both the claim and unmodified downstream timings vary prevents assigning the whole difference to the size expression or the weak table. Two orders cannot establish a production penalty or guarantee a winning threshold. A subsequent experiment should isolate planning from durable waits with interleaved identical controls, with a specific comparison between default-off and enabled behavior on the same tested provider. Keep a separate permission check for any revised query.

The tested populations do not reach a multi-segment heap. The disposable storage limit does not support a multi-GiB study. Matching logical copies and fresh connectors do not simulate process failure, physical restore, live grant changes mid-transaction or a production failover. Long-term planner choices outside these fixtures, a managed service's role policies and integrated Kafka throughput remain unqualified.

## Verification and reproduction

The Release build succeeded with no warnings. The ordinary Messaging regression passed **525 distinct cases** with no skips. The 355 unit cases, 167 PostgreSQL cases and 3 consumer cases had TRX SHA-256 values `4016a0b0be276e1228ca118e511e141affe137900ba0b67bd129350ba7e35628`, `f883daf495cf6bfdf12dd7b7489e57745a4d41620e2484e8d96feec15699d9a0` and `bc7372c1fe4d9a44aa1b3bd35853ef40faaf30841a1c56c5318eb26aa493775e`. Both service reports passed the strict checker. The separate 19-test focused runs overlap this count.

Run the [ordinary build and test commands](verification.md) on the candidate, including the package consumer. Under `implementations/csharp`, run the three native probes separately with the same project and service settings. Supply a fresh evidence directory. Keep each container disposable.

```powershell
$native = 'tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj'
$settings = 'tests/CIS.Core.IntegrationTests/service-tests.runsettings'
$env:DOTNET_PROCESSOR_COUNT = '4'
foreach ($name in 'ReceiptCompletionPlan','ReceiptPlanMatrix','ReceiptCommitCost') {
    dotnet test $native -c Release --no-build --no-restore --settings $settings --filter "TestCategory=$name" --results-directory $out --logger "trx;LogFileName=$name.trx"
    if ($LASTEXITCODE) { throw $name }
}
```

For controls, export each exact Git tree to an isolated local directory. Add only the test files matching `ReceiptPlanSelection.cs`, `ReceiptCompletionPlanTests*.cs` and `ReceiptCommitCostTests*.cs` from the candidate's Messaging integration tests, then restore and build each independently. Require two, four and two passing tests, respectively. Extract the JSON after `CIS_RECEIPT_PLAN`, `CIS_RECEIPT_MATRIX` or `CIS_RECEIPT_COMMIT` from each test's standard output. Require the emitted core hash to match the provider build in the corresponding tree and the copy in the test output. For the last group, repeat in reverse order. Time and CPU counters are milliseconds, allocations and WAL are bytes. Columns prefixed with first are one delivery, and the timing quantiles exclude that delivery. The elapsed, CPU, allocation and statement totals include it.

Coverage with the shipping collector and 19 tests covered 35/35 reported changed executable lines and 8/8 branch outcomes against `1a15b811`. Cobertura SHA-256 was `50159b3ec85d6a8200f5600b87d888e19da4a4b877bb5fcb1a65b10289a2fd31`. Stryker 4.16.0 with the same tests killed 24/24 scoreable mutants. None survived, timed out or lacked coverage. Six compile errors and twelve filtered mutations were excluded. SHA-256 was `cc62636b295fc585adeef14c8ab6b80e1891eecdd8c422f45f50c26285d85587` for the report and `cf1649c7324759f1f3628dbae7f5b63caca48850fa4b2cd8516c480cd90d5b5e` for the summary. These checks cover only the changed C# code. The native assertions are necessary for the embedded SQL.

Use the [previous mutation commands](verification.md) with one worker, Complete mutation level, coverage analysis off, no bail, an extra 10 seconds, and a 90% break threshold. Filter the completion, cache, claim continuation and receipt permission test classes. The twelve UTF-16 ranges for the processing store are `45..84`, `232..3225`, `5884..5948`, `7490..7548`, `7701..7815`, `7833..8168`, `8186..8187`, `8648..8755`, `11308..11529`, `12486..12586`, `19395..19714` and `19968..20094`.

The supplemental graph registration still describes an earlier source revision. The historic CIS-0028 input remains missing. This experiment provides neither full release coverage nor a new graph certification.
