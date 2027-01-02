---
title: PostgreSQL receipt completion plans after growth
type: verification-record
status: draft
change_id: CIS-0037
cis:
  stable_id: cislib:change:cis-0037:verification
---

# PostgreSQL receipt completion plans after growth

**Local result.** The stale scan was reproduced on both initial statistics populations. At 2,200 retained receipts the completion query used nine buffer hits instead of 322 and averaged 0.298 ms instead of 0.858 ms on the reused connection. On a connector already using the primary key, warm claim plus completion time increased by 0.043 ms on average. Keep the candidate isolated pending integrated verification.

## Scope and implementation

The baseline is CISLIB main `1a15b811bcfcaa95a7d02e5f5f9691771bba4149`. The [provider](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.Processing.cs), [study](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/ReceiptCompletionPlanTests.cs), tests and [operator notes](../../modules/messaging/postgresql.md) are at `f345d4421a585f3b9ad984fe24ec085a6a0c73af`. The [proposal](proposal.md) covers a local candidate only.

A prepared conditional UPDATE that began with a one-page heap kept reading the entire table after growth. On a new connection to the same data, the existing primary key already gave a point read. With automatic planning, the old connection recorded no new completion plans in the 2,200-row batch. Its sampled scan returned one row, discarded 2,200 and hit 316 buffers. The candidate returned the same one row through `processing_pkey`, discarded none and hit three buffers in the scan. These are scan counters inside the full statement totals below.

A successful claim or retry acquisition now reports whether the main heap has reached 128 KiB in its existing result. A weak association with that participant in that store selects one of two fixed UPDATE texts, distinguished by a table alias. This lets the driver prepare a new plan once the heap has grown. No additional application command, new index, migration, global planner change, runtime statistics refresh or change to retention or commit policy is involved. Both texts use the same schema check, receipt identity, owner transaction, Ready state, version ceiling, ordinal, generation, operation binding and staged reply predicates. A missing hint can only affect the plan.

## Matched PostgreSQL observations

Local Windows Release builds used the same three study files and PostgreSQL 18.7 Testcontainers fixture. The control was an export of main with only those measurement files added to the test project. The run order was main1, candidate1, candidate2, main2. Each run tested statistics sampled at zero and at one committed row. Each profile tested default automatic planning first and a separate forced-generic diagnostic on private test sessions. Runtime SQL executed under the writer role after setup by the fixture owner. Each physical connector used a separate one-slot Npgsql pool, 128 prepared entries and two uses before automatic preparation. The first connector was returned to its pool between transactions and reused across growth and churn. A second connector first saw the populated table. The test checked backend identity and observed no automatic statistics refresh during the measured phases.

The following averages use **automatic planning only**. Each cell covers two runs and both starting statistics samples. Time is summed PostgreSQL planning and execution time divided by the number of valid pairs. Buffer hits are inclusive shared hits per completion statement. The scan counts above and the sampled plan do not add to these totals.

| State | Pairs per revision | Hits main | Hits candidate | Completion ms main | Completion ms candidate | Claim + completion ms main | Claim + completion ms candidate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 retained | 32 | 46.56 | 46.56 | 0.620 | 0.602 | 1.045 | 1.059 |
| 40 retained | 64 | 14 | 14 | 0.247 | 0.242 | 0.531 | 0.546 |
| 95 at exactly 128 KiB | 64 | 22 | 8.44 | 0.282 | 0.362 | 0.573 | 0.683 |
| 200 retained | 64 | 37 | 9 | 0.358 | 0.238 | 0.704 | 0.561 |
| 2,200 retained | 64 | 322 | 9 | 0.858 | 0.298 | 1.176 | 0.663 |
| 2,200 on a new connector | 64 | 32.03 | 32.03 | 0.556 | 0.517 | 1.140 | 1.114 |
| Same new connector, warm | 256 | 9 | 9 | 0.259 | 0.270 | 0.587 | 0.630 |
| 2,200 after updating synthetic history | 64 | 648.88 | 9 | 0.936 | 0.312 | 1.277 | 0.672 |
| Same history, repeated | 64 | 651.69 | 9 | 0.935 | 0.318 | 1.265 | 0.711 |

The 2,200-row pair dropped from 1.223 to 0.579 ms in the first comparison and from 1.129 to 0.747 ms in the reverse comparison. The first large-table batch paid for seven completion plans per 16 pairs under automatic planning. Each later growth batch reused that choice. On the already well-planned warm connector, the first pair of runs improved slightly (0.591 to 0.571 ms) and the reverse comparison worsened (0.582 to 0.689 ms). The mean increase deserves investigation on a quiet host. The extra heap-size function and client-side marker have cost. This study cannot assign the whole variation to either one.

At 2,200 on the original automatic connection the completion statement fell 65.2% and the pair fell 43.6%. At the switch the pair rose 19.2%, and the warm comparison on the second connection rose 7.4%. All sampled completion scans estimated and returned one row, even when the stale plan had to examine the entire heap. At 2,200 the completion recorded about 183 WAL bytes per valid pair on both builds. After an update of synthetic history, the first churn window recorded 1,514 versus 171 completion WAL bytes per pair, then 180 versus 166 on repeat. Synthetic churn and rollback can change page-level work. Do not extrapolate these WAL totals to committed payments.

From the boundary onward, the candidate used indexed point access in 28 of 28 automatic and 28 of 28 forced-generic plan samples. Main used indexed access in 8 of 28 for each mode, all on the second connector. In the forced-generic control at 2,200 retained rows, the average pair went from 1.269 to 0.603 ms. Tiny sequential scans remain permitted. The separate automatic startup mean was 4.423 ms on main and 3.969 ms on the candidate. Forced-generic startup averaged 5.801 and 7.555 ms respectively. Startup includes two claim statements to initialize the missing budget and one completion. These counters omit other SQL and the commit wait.

## Measurement boundaries

The [observation file](observations.csv) contains 144 timed batches and 16 separately labelled startup rows. Each revision ran 736 valid timed pairs per planning mode. Each timed pair claimed a fresh synthetic identity, completed it once, checked the result and rolled back. Startup committed once per profile and mode. After each batch a separate rollback-only pair captured actual plans with session-local instrumentation. Each group checked retained processing and outbox counts, state, versions, empty references and budget. The trigger made zero nested outbox lookups for the empty anchors. Each timed pair used exactly one claim and one completion. The dedicated cluster reset statement statistics outside timing. Inclusive counters exclude the extra plan probes.

In the CSV, `sampledRows` is the starting statistics population. `history` counts prior retained receipts. `reused=1` identifies the original connector, including its initial use. Operation-prefixed call, plan, hit, read, timing and WAL fields are batch totals. The unprefixed access fields describe the sampled completion scan. Prepared custom and generic counts are cumulative per connector, including the sample. Command and plan columns are normalized client text and structural plan hashes. The startup rows have no separate plan capture. Candidate verdict requires successful tests **and** `boundedAtScale=true` on both profiles. The control deliberately returns false for that verdict.

Only eight shared reads per revision occurred across automatic timed statements. These mostly cached CPU and buffer observations do not measure storage saturation, process CPU, client wall time, fsync, financial latency percentiles, subscriber drain or end-to-end throughput. The Windows host was shared with other checks. This is a standalone synthetic Messaging v3 growth fixture, with functional tests on both supported schemas. It contains no Ledger financial traffic. No qualified conclusion follows for restored stores, multi-segment heaps, different plan caches, many concurrent owners or production layouts. A hardened runtime must permit `pg_catalog.pg_relation_size(regclass)`. The 128 KiB boundary is empirical and does not guarantee a particular plan.

## Reproduction and tests

Use `implementations/csharp` in each tree. Build the unchanged control integration project after adding only the three `ReceiptCompletionPlanTests*.cs` files from the implementation revision. Restore the solution for the candidate and build it in Release. Run the study once per listed run on a separate fixture. Keep each TRX distinct. The real PostgreSQL service, the pinned images and Docker must be available. The [test guide](../../modules/messaging/testing.md) explains the isolated fixtures.

```powershell
$native = 'tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj'
$unit = 'tests/CIS.Core.UnitTests/CIS.Core.UnitTests.csproj'
$settings = 'tests/CIS.Core.IntegrationTests/service-tests.runsettings'
$out = Join-Path $PWD 'TestResults'
$env:DOTNET_PROCESSOR_COUNT = '4'
dotnet restore CisLib.slnx
dotnet build CisLib.slnx -c Release --no-restore -m:2 --disable-build-servers -v:q
dotnet test $native -c Release --no-build --no-restore --settings $settings --filter 'TestCategory=ReceiptCompletionPlan' --logger trx --results-directory $out
dotnet test $unit -c Release --no-build --no-restore --filter 'FullyQualifiedName~Messaging&TestCategory!=RequiresDocker&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress' --logger 'trx;LogFileName=msg-unit.trx' --results-directory $out
dotnet test $native -c Release --no-build --no-restore --settings $settings --filter 'FullyQualifiedName~IntegrationTests.Messaging.PostgresMessage&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress' --logger 'trx;LogFileName=msg-pg.trx' --results-directory $out
dotnet test $native -c Release --no-build --no-restore --settings $settings --filter 'FullyQualifiedName~IntegrationTests.Messaging.MessagingPackageConsumerTests' --logger 'trx;LogFileName=msg-package.trx' --results-directory $out
foreach ($group in 'msg-pg','msg-package') {
    dotnet run --file eng/VerifyServiceTestReport.cs --artifacts-path "$out/service-check" -- "$out/$group.trx" 0
}
```

The solution built with zero warnings and errors. The service verifier accepted the PostgreSQL and package reports. The first six-case control trial used an incorrect assertion about independently sampled database times. The corrected test checks persisted before/after timestamps and expiry intervals. All six functional cases passed on the control. Early probes without the exact boundary, small statistics sample and warm second connection, and the final dry run were excluded from the matched results.

| Group at implementation checkpoint | Passed | TRX SHA-256 |
| --- | ---: | --- |
| Messaging unit | 355 | `6be6459147d9f510ce91786e3f0239ec19d096397c5ef590c6aa763e4bfba524` |
| PostgreSQL Messaging | 162 | `36ffb70a70fa01d148eebe0f864de4e674c7e04b97bd22ea55a7651340003184` |
| Package consumers | 3 | `c6f32cf8d5b6b0d74cd210b1d0c9ce6c6195d006f804b532bfb805ec65dca5d5` |
| main1 | 2 | `50de07b5b6201d15e8c1335e36b6afd86f080836a1cacce4f143951ea927363d` |
| candidate1 | 2 | `153d5c50bd937a275c647a59c0e6eb6282081fc7c670682172e7d297c80d4cbb` |
| candidate2 | 2 | `17e8af2fe875df041529d02fa81c45fadc1b75a35ff66ac5b1b9e9bf26be892f` |
| main2 | 2 | `59be16c569877c754b94dc36f9badfaac48f05a1a1be0ef70c0d590b2e932d69` |

Both repetitions verified the loaded CIS.Core assembly. The SHA-256 hashes were `0a29a0b6b365e0e6974562f94ab35072676eb417aa317ee187e4b7508f713ef5` on main and `aeb531440055e718c7da6a04ca3bf5458af39600c1bed1da8a7d5189e65dbab0` on the candidate. The normalized CSV hash with LF endings is `31b4685851be09f641e53444d5e6c66e23464016d349e1df63c4376bad06bf6e`. Raw reports stay local.

The nine new ordinary cases are included in the 162. They cover both schema generations, key and binding mismatches, ownership, the version limit, retained result and reply, rollback, replay, participant isolation, the exact size boundary and suppressed and successful retry acquisition. For coverage, combine the service settings with the data collectors from `verification/coverage/shipping.runsettings` and use `--collect "Code Coverage" --filter "FullyQualifiedName~PostgresMessageCompletion"`. Compare unique executable lines to the production file in `git diff --unified=0 1a15b811 f345d442`. All 21 of 21 reported changed lines and four of four reported branch outcomes were covered. The Cobertura report SHA-256 is `cd81b463e6945fe17561503a564178010ed2257d54e37fce6898258900f9f811`.

## Retry continuations and mutation

The initial nine-case mutation run killed 13 of 15 scoreable changes (86.67%). Two `ConfigureAwait(false)` changes escaped when the retry command or first data read completed synchronously. [Two additional delays](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageClaimContinuationTests.cs) in test commit `9ec270faf8b45ce5158295c7469420eb8e5f56aa` hold each boundary independently on a real scheduled retry. Both require the operation to suspend without posting back to the caller. Production code did not change.

The combined 16-case selection passed, with TRX SHA-256 `659781e47d3cd09e68a03695f82d670785c36760f5efba14592c678f39f39bc2`. Repeating the PostgreSQL command above after rebuilding the integration project passed 164 of 164 with no skips and passed the strict service verifier. The final TRX SHA-256 is `428c9fbc27cb8d4fe21e2a296217371d93958f73a48a4c8cf4a0242bff2b058b`. This replaces the 162-case row for the final count. There were 522 distinct ordinary cases across the unit, PostgreSQL and package selections. Separate probes, coverage and mutation runs do not increase that count.

Stryker 4.16.0 ran in an isolated Release export against the identical production and three test file hashes, using VSTest, .NET 10, one worker, Complete mutation level, coverage analysis off, no early bail, and the unchanged 90% break threshold. The test filter was `FullyQualifiedName~PostgresMessageCompletionTests|FullyQualifiedName~PostgresMessageCompletionCacheTests|FullyQualifiedName~PostgresMessageClaimContinuationTests`. The command from `src/CIS.Core` used the local tool and configuration with the integration test project in the export.

```powershell
$env:CisMutationTesting = 'true'
dotnet $strykerCli --config-file $config --msbuild-path $msbuild --skip-version-check --output $output
```

Each mutate entry targets `Messaging/PostgreSql/PostgreSqlMessagingStore.Processing.cs` with one brace-delimited UTF-16 range. The ranges in both runs were `45..84`, `232..1232`, `3891..3955`, `5497..5626`, `5779..5893`, `5911..6246`, `6264..6265`, `6726..6833`, `9386..9678`, `10635..10735`, `17544..17863` and `18117..18243`.

The rerun killed **15 of 15 scoreable mutations** (100%). None survived, timed out or lacked coverage. Six noncompiling enclosing-block changes and ten ignored overlapping candidates were outside that score. The tool does not verify individual SQL predicates inside a string. The database tests exercise those directly. The local summary SHA-256 is `ad11cb646665e16535f25c6c766001da5aaa120555dbb674657fadafb3a893a5` and the mutation report SHA-256 is `984495e46c3e7a3144a36b3c0a8c8c9784d700028a2f6779a895dbb284e9782f`.

## Registration and release limits

CIS registered this change against the clean implementation revision on 2 January 2027. The graph matched one provider class. It has 69,111 nodes and 414,791 edges. Strict documentation validation covered all 685 catalogue entries and Markdown documents with zero warnings and errors. The local graph build completed within the 15-minute limit, with sampled peaks of 1,733,701,632 bytes of process memory and 1,455,045,822 bytes under the local CIS directory. Sampling can miss transient peaks. Graph build status was partial because a historical native result referenced from [CIS-0028](../CIS-0028/rm08-traceability.md) was missing. Validation was fresh at registration, with zero errors and 58 warnings. These comprised the missing historical result, 56 lifecycle warnings and one identity warning concerning 4,043 symbol or test nodes. The graph predates registration documents and the two supplemental retry continuation cases.

This evidence covers changed code and the selected local tests. Whole-package coverage and mutation, independent provider selection, a new exact Ledger pin, fresh manifests, matched end-to-end runs on both layouts and cross-strategy qualification are still outstanding. The existing Ledger dependency stays at the baseline. Gate 3 remains open, Gate B and the family extensions remain pending, and L050 and its thresholds are unchanged. The separate Ledger documentation refresh is still pending. No new GitHub workflow, merge or deployment was requested by this experiment.
