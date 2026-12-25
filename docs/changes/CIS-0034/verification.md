---
title: Atomic operation persistence on PostgreSQL
type: verification-record
status: draft
change_id: CIS-0034
---

# CIS-0034 verification and adoption evidence

25 December 2026. Local engineering evidence for the [owner brief](source-v1.0.md)
and [integration contract](integration.md). No release, general provider,
Ledger performance or production recovery qualification is implied.

## Review corrections for b4ae332b

The [integration contract](integration.md) records the opt-in v2 signatures,
v1 compatibility, concurrent owner matrix, mutation envelope and family
inventory at the reviewed Ledger commit. The provider remains independent
of financial schemas and Npgsql. All runs here used a local C# Release build,
the repository SDK and PostgreSQL Testcontainers where applicable.

### Native evidence

* C01. Under the runtime login the final proof reads the actual finalized
  original, membership, terminal closure, stage and budget before recording
  domain evidence. Receipt-only and one-event cases commit once. Stale, null
  and throwing seals roll back all writes. An INSERT trigger changes the
  actual receipt identity, which aborts the transaction. Missing EXECUTE on
  the seal prevents installation. A duplicate runs neither conditional work
  nor seal.
* C02. A legacy holder updates the native group gate. A backend observer
  confirms that v2 is blocked by that holder. A different group within the
  same resolved resource can progress while the holder claims the original.
  Commit, rollback and deactivation are distinct cases. Additional concurrent
  v2 writers test a stale revision and the same original. The gate does no
  financial work. Both contract versions exercise online activation and
  shared-header closure.
* C03. The synthetic upper bound is 25,165,824 bytes. The domain proof records
  the exact size after staging. An additional byte, cancellation during encode,
  a one-byte shortfall for mutation plus result, abandonment and successful
  completion exercise admission and release. This is a byte-bound fixture.
  Qualification still needs Ledger's real worst-case framing, lowered-limit
  transitions, retained actual custody and recovery.
* C04. With all 32 MiB of ordinary admission reserved, exact intent replays,
  changed intent conflicts and an absent key stays inconclusive. A mismatched
  new protection also fails before classification. Independent result lookup
  still succeeds. The test encoder throws if invoked on the independent read.
  Additional cases cover expired results, unsupported comparators, malformed
  stored payloads, rejection, a transient database failure, cancellation,
  capability loss during a read and caller change during decode.
* C05 and C06. Reviewed the pinned Ledger sources and confirmed via GitHub
  that `codex/ledger-retail-jsonb-optimistic-persistence` points at
  `bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be`, with CISLIB at
  `a4276edfe4aaf354ba5e5f231cc449e87f8f81a2`. Local merge `f4c9e397`
  preserves both that ancestry and the six reviewed atomic commits. No
  Ledger edits, product approval, release or change to the publication
  schedule was made for this review.

### Counter observation

The same local harness warmed each case with five owners and measured 100
successful fresh owners. All three checked totals for the domain, journal,
membership, protection, outbox and debit. V2 additionally checked 105 domain
proofs. Other test jobs were active. The observation establishes the provider
dispatch shape. Timing and allocation figures are illustrative.

| Per 100 owners | Existing handler | V1 | V2 |
| --- | ---: | ---: | ---: |
| Provider command activities | 600 | 100 | 100 |
| Whole-owner elapsed ms | 2040.09 | 1244.36 | 1348.91 |
| p50 / p95 / p99 ms | 18.95 / 33.68 / 38.60 | 11.94 / 15.79 / 16.60 | 13.09 / 16.67 / 19.50 |
| Client process CPU ms | 1359.4 | 781.2 | 578.1 |
| Client allocated bytes | 11,695,616 | 4,124,144 | 4,059,936 |
| Top-level PostgreSQL calls including transaction and other | 900 | 400 | 400 |
| Top-level execution ms including nested work | 212.69 | 440.93 | 577.12 |
| WAL bytes | 314,751 | 314,548 | 343,446 |

V2 adds a separate group guard, evidence checks and a proof write. Those costs
show up in server execution and WAL. The counts exclude the application's
initial snapshot and physical wire packets. No inference about Ledger
throughput, network loss or production cost follows from this fixture.

### Reproducing the combined dependency

The package source is `d0cfcfd146ad0f8113316ce3ad2533a2616378a9`.
Both `b4ae332b` and `a4276edf` are ancestors. With a clean checkout of this
pin, use the repository SDK (10.0.401), restore the solution as described in
the C# guide and run the following from `implementations/csharp` into an
empty directory.

```powershell
dotnet pack src/CIS.Core/CIS.Core.csproj -c Release --no-restore -p:UseSharedCompilation=false -nr:false -m:2 -o ../../.artifacts/CIS-0034-final
```

The local, unpublished archive has the same development version as earlier
builds. Verify the nuspec repository commit and archive identity. Use an
isolated local feed with an empty NuGet packages directory for the consumer.
These SHA-256 values describe this build. Archive metadata may vary on repack.

| Artifact | SHA-256 |
| --- | --- |
| `CIS.Core.0.1.0-dev.1.nupkg` | `d50766ca553840c16403ec08f360b9c5fd444c96cf6f663478ac6ce2b7b0fd6c` |
| `contentFiles/any/any/CIS.Operations/PostgreSql/atomic-v1.sql` | `b21b7745a65634bd78c435bef9b628853f24174dfb04424557d1a9f2db6eb95e` |
| `lib/net10.0/CIS.Core.dll` | `a6ddb34035778f0e6faa8a9b127b059d7a932c2a6f8ac1eeec9ef55bfd603826` |

The package above supersedes the earlier `9d7e565a` archive. The lookup
timer now uses the approved `incompatible` label for changed intent while
the caller retains `KeyConflict`. This was reproduced on both successful
and rejected originals. The SQL template is unchanged and matched the
source byte for byte. The public package consumer
checks both keyed registrations, generated installation SQL and refusal of an
unsupported provider. The PostgreSQL execution evidence uses the source
fixture. The application still has to install and exercise its own functions
on both native layouts before adoption.

### Verification scope

* The combined dependency at `9d7e565a` passed 269 selected integration
  cases including online activation, migration lock order, publisher behavior,
  historical fixtures and the package consumer. The full Core unit run passed
  7,873 tests. Another selection passed 28 architecture and compatibility
  checks. The subsequent classifier change passed 70 atomic and public
  package cases. The expanded 173-case PostgreSQL run overlaps these cases.
* The interim Microsoft Code Coverage report covered 586 of 591 distinct
  source lines (99.15%) and 330 of 358 branches (92.18%). This covers
  `PostgreSqlAtomicContract`, `PostgreSqlAtomicContracts`,
  `PostgreSqlAtomicPhases`, both `PostgreSqlAtomicOperation` files,
  `PostgreSqlOperationJournal.Atomic` and `.Fresh`, and
  `PostgreSqlMessagingStore.Atomic` and `.Stage`. The classifier accounts
  for 48 of 54 and the main operation for 132 of 150 branches. Managed
  coverage does not count PostgreSQL statements.
* Stryker 4.16 at Complete level killed 74 of 74 tested mutations in
  `PostgreSqlAtomicContract.cs` and `PostgreSqlAtomicPhases.cs`, including
  the three v1 phase fallback mutations that initially survived. No selected
  mutant survived, timed out or errored. The
  [atomic profile](../../../implementations/csharp/verification/mutation/atomic-operation-config.json)
  checks the managed deployment contract. Native SQL and the rest of Core
  require separate evidence.

### Library coverage and Stryker baseline

The Windows Release solution built with zero warnings and zero errors. The
ordinary project runs used the pinned SDK and the
[shipping settings](../../../implementations/csharp/verification/coverage/shipping.runsettings)
with the integration service identity where needed. Performance observations
and extended stress cases have separate selections. All seven projects passed.

| Test project | Passed |
| --- | ---: |
| CIS.Core.UnitTests | 7,969 |
| CIS.Core.ArchitectureTests | 646 |
| CIS.Core.BusinessCases | 25 |
| CIS.Core.CompatibilityTests | 179 |
| CIS.Core.IntegrationTests | 3,289 |
| CIS.Security.IntegrationTests | 141 |
| CountryData.UnitTests | 65 |

The table combines separate runs. Targeted reruns overlap the table. The
3,289-case integration run used `7a797cef` and took 47.76 minutes. The
only subsequent product file change was the original classifier. Its
earlier contribution was discarded and covered again using the corrected
source. Core unit and architecture tests ran in full at `6287c3c7`.
The TypeScript portable suite passed 423 cases and the portal's static response tests
passed seven. The browser check and portal build succeeded. Neither
TypeScript nor PostgreSQL statements contribute to managed branch coverage.

For the estimate, group Microsoft Code Coverage Cobertura class lines by
repository-relative path, type and line. Keep the highest number of covered
branches observed for that location across runs with identical branch
counts. A second test may exercise a different edge on the same line, so
this approach can undercount the union. Count lines once per source file.
Include Core and the packaged Type Manager build helper, including generated
code. Normalize worktree roots and the path-specific generated regex type
prefix. Historical child fixtures with their own source trees are separate
products of their original builds and contribute no current-source hits.

The original `b4ae332b` selection covered 24,065 of 29,543 branches (81.46%).
The combined selection at `65743c19` reached 25,807 of 29,675 branches
(86.97%) and 40,567 of 43,096 lines (94.13%). The 15 native classification
cases include resolution, cancellation, authority changes, read cleanup
and a caller synchronization context. These brought the classifier to
53 of 54 branches and the atomic selection to 335 of 358 (93.58%).

The final ordinary rerun at `6287c3c7` passed 235 PostgreSQL cases covering
Operations, online migration, storage budgets and the message store. It
includes the 32-case selection for classification, invalid normalized
input, target and caller changes, and inconsistent imported membership
and retention evidence. The 235 cases overlap the earlier full suite.

At this pin, taking the maximum per source line gives 25,866 of 29,675
branches (87.16%). The native XML also identifies individual jumps.
For a line consisting only of indexed binary jumps, check that each
index is present in order, two branches per jump, and that the observed
counts sum to the line total in each report. Take the highest observed
count per jump across reports. Two half-covered observations still count
as only one edge. Use the line maximum for switches or ambiguous shapes.
With the same rule applied to both selections, the estimates are as follows.

| Windows shipping C# | Reviewed base | Revised |
| --- | ---: | ---: |
| Branches | 24,087 / 29,543 (81.53%) | 25,885 / 29,675 (87.23%) |
| Additional observed branches needed for 90% | 2,502 | 823 |
| Distinct source lines | 39,622 / 42,868 (92.43%) | 40,575 / 43,096 (94.15%) |

The revised estimate includes 19 branches beyond the per-line maximum.
It is 367 lines short of the separate 95% line requirement. Management
(677 unobserved branches), Messaging (671), REST (383) and Operations
(347) account for the largest remaining counts. Unobserved branches
need individual review to determine reachability.

The nine atomic files reached **341 of 358 branches (95.25%)** and
587 of 591 lines (99.32%). The main operation reached 138 of 150
branches (92%) and the independent classifier 53 of 54 (98.15%).

The first Core mutation baseline exposed 257 failing tests. Direct VSTest
had omitted the IntegrationTests service identity. With the embedded
fixture settings and the initial-failure guard from `782adc36` applied to
the original review tree, Stryker discovered 11,785 tests. All four initial
test sessions completed in 56 minutes 10 seconds and the runner advanced
to mutation generation. The run was stopped during generation, before the
unbounded sweep. That baseline verifies the fixture repair on the original
source. It supplies no whole-Core mutation score. The release profile
repeats the serialized test suite for each viable mutation, including the
child-process cases.

The separate Type Manager build helper run killed 94 of 103 tested mutations
(91.26%). Nine survived. There were 20 compiler rollbacks, 24 redundant
block mutations ignored by Stryker and no timeouts. Scores use killed
divided by killed plus survived, uncovered and timed-out mutations.

The [bounded classifier profile](../../../implementations/csharp/verification/mutation/atomic-classification-config.json)
first killed 41 of 54 tested mutations (75.93%) with 12 native cases.
At `65743c19`, 15 native cases killed **52 of 54 (96.30%)** with no
timeouts, errors or uncovered mutations. The two survivors change the
second authorization await to capture the caller context, or clear the
`denied` metric label when the caller changes during decode. They do
not remove the authorization checks. This score is separate from the
74 deployment mutations and the Type Manager helper.

The first classifier attempt without the
[diagnostic workaround](../../../implementations/csharp/verification/mutation/README.md)
produced no score. Replacing the sole bare cancellation rethrow created
a path without a return value (CS0161), causing Stryker to roll back
all mutations in the method.
Both scored runs temporarily suppressed only that statement mutation.
For the final run, the 77 candidates comprise 54 tested, 22 compiler
rollbacks and that one ignored statement. The source matched Git after
each run. The ordinary Release rebuild passed all 15 cases again. No
diagnostic suppression is present in the shipping source or release profile.

At `6287c3c7`, both library-wide 90% gates remained open.

### Windows shipping coverage after the merge

The follow-up to `81e12af7` adds 196 Core unit cases. Tests exercise
configuration handoff during cancellation, invalid store receipts, retry
and quarantine identity, scheduling, invalid operation bindings, and
recovery from malformed log rotation records. The shipping sources,
collection settings and standard test filters are unchanged.

The Release solution built with no warnings or errors. Six fresh runs
passed all 9,221 cases, including 8,165 Core unit tests. Architecture,
BusinessCases, CompatibilityTests, Security integration and CountryData
retained the counts above. Core integration uses the earlier 3,289-case
run with the same classifier replacement from the 235-case PostgreSQL
rerun. Focused test and timing reruns contribute no extra results.

The comparison matched all 7,970 branch locations and 43,096 executable
lines across both selections. These estimates cover the Windows C# shipping
code as a whole. Individual modules can have lower coverage.

| Measure | Merged baseline | After the test changes |
| --- | ---: | ---: |
| Branches using validated jumps | 25,885 / 29,675 (87.23%) | 26,749 / 29,675 (90.14%) |
| Branches by line maximum | 25,866 / 29,675 (87.16%) | 26,725 / 29,675 (90.06%) |
| Distinct executable lines | 40,575 / 43,096 (94.15%) | 40,956 / 43,096 (95.03%) |

Both counts clear the aggregate 90% branch target. The line estimate
clears 95%. The margins are 41 branches using validated jumps, 17 branches
using line maxima and 14 lines.

The 90% whole-library mutation requirement remains unverified.
The bounded Stryker results above apply only to their named scopes.
No deployment is authorized. The following sections describe earlier revisions.

## Follow-up verification on 25 December 2026

The [initial verification](#initial-source-and-artifacts) records the first
run, including the intermittent deadlock, 79.1% branch coverage and failed
mutation discovery. The following results supersede those three findings
for the local CIS-0034 change.

### Online Messaging migration

On the original runtime, [three lock-order tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageOnlineMigrationTests.Locking.cs)
each produced SQLSTATE `40P01`. A separate runtime transaction took a row
exclusive table lock and requested its second lock only after observing the
migration waiting on the first. The expansion raced writers going from
outbox to storage budget or from processing to outbox. The retention step
raced a writer going from storage budget to processing. The original
historical failure did not include a server lock graph to identify which
of those cycles occurred.

The two steps now acquire their required table locks with `NOWAIT` in a
PostgreSQL exception block. Contention rolls back the incomplete acquisition
before yielding to the writer. Success keeps all locks through the original
DDL, verification and history in the step transaction. The admission block
and original script share a single provider command. No installed SQL,
checksums, history or timeout defaults changed. The three overlaps passed.
A fourth case held a lock beyond a 200 ms budget, observed `Blocked` with
the step pending and no partial columns, then released it and verified
successful resumption. The unmodified historical publisher at
`3bf5973e6f42f1aceed37d063149bdbb8b3874bc` passed on three runs of
the updated implementation. The publisher recorded eight, seven and six
samples across the respective preparation windows. Each run also checked
that the retired publisher cannot re-enter an activated owner.

### Atomic operation coverage

149 of 149 selected cases passed against PostgreSQL using the shipping
collector and the same seven production files, without source exclusions.
The aggregate was 465/470 (98.94%) distinct lines and 262/284 (92.25%) branches.
The new migration helper in `PostgreSqlMessagingSchema.Online.cs` adds
four covered branches out of six, giving 266/290 (91.72%). Including the
entire migration file instead gives 332/358 (92.74%) across eight files.
For the three runtime files edited in this follow-up alone, the result
is 214/236 (90.68%). These are C# conditions. PostgreSQL behavior is
checked directly by the database tests.

| Added runtime file | Lines hit | Branches taken |
| --- | ---: | ---: |
| PostgreSqlMessagingStore.Atomic.cs | 37 / 37 | 40 / 42 |
| PostgreSqlMessagingStore.Stage.cs | 56 / 57 | 16 / 16 |
| PostgreSqlAtomicContract.cs | 67 / 67 | 18 / 18 |
| PostgreSqlAtomicContracts.cs | 30 / 30 | 7 / 8 |
| PostgreSqlAtomicOperation.cs | 153 / 157 | 126 / 144 |
| PostgreSqlOperationJournal.Atomic.cs | 76 / 76 | 39 / 40 |
| PostgreSqlOperationJournal.Fresh.cs | 46 / 46 | 16 / 16 |

The denominator changed because ordinal lookups replaced the generated
branches of a string switch for installer tokens and repeated tests for
the same refusal codes. The new tests also exercise captured finite retention, a foreign
store, missing and contradictory receipts, changed authority, missing
deployment, retry signals and [unverifiable first attachments](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresOperationProtectionTests.Fresh.cs).
[Receipt faults](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresAtomicOperationTests.Receipts.cs)
change the returned projection after the actual native write and check
that rollback leaves no committed effects.

To reproduce from `implementations/csharp` after the Release build,
add the shipping collector node to the service settings and run the
integration project. Keep the report directory separate for each run.

```powershell
[xml]$settings = Get-Content tests/CIS.Core.IntegrationTests/service-tests.runsettings -Raw
[xml]$shipping = Get-Content verification/coverage/shipping.runsettings -Raw
$collector = $settings.ImportNode($shipping.RunSettings.DataCollectionRunSettings, $true)
[void]$settings.RunSettings.AppendChild($collector)
$results = New-Item -ItemType Directory -Force ../../.artifacts/gapcoverage-final
$file = Join-Path $results.FullName 'native-coverage.runsettings'
$settings.Save($file)
$filter = '(FullyQualifiedName~PostgresAtomicOperationTests|FullyQualifiedName~PostgresOperationProtectionTests|FullyQualifiedName~PostgresMessageStorageBudgetTests|FullyQualifiedName~PostgresMessageStoreTests|FullyQualifiedName~PostgresMessageOnlineMigrationTests)&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress&TestCategory!=HistoricalRuntime'
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-build --no-restore --settings $file --collect "Code Coverage" --results-directory $results.FullName --filter $filter
```

The report is under `.artifacts/gapcoverage-final`. Group Cobertura classes
by source file, count each executed source line once and sum the covered
and total conditions from each class's line entries.

### Focused mutation testing

The pinned Stryker 4.16.0 initially used an MSBuild installation that
could not find the SDK when the target framework appeared only in shared
props. The product and test projects now expose the target at discovery
time. The inherited build target stays authoritative. Automatic Buildalyzer
discovery produced one successful `net10.0` result for each of the six
projects in the Core and Type Manager helper configurations. During the
first broad run that separate discovery check cleaned Release outputs
before the independent consumer could pack the Type Manager helper.
250/251 passed. Rebuilding restored the helper and Core binaries.
Keep discovery and mutation work separate from package verification.

The [focused configuration](../../../implementations/csharp/verification/mutation/atomic-operation-config.json)
uses the entire `PostgreSqlAtomicContract.cs` and
[15 unit cases](../../../implementations/csharp/tests/CIS.Core.UnitTests/Operations/PostgreSqlAtomicContractTests.cs).
An intermediate run scored 48/50 but missed the six SQLSTATE mutations
because of a line filter. The final selection includes the native refusal
map in the deployment contract. The registration tests check the argument
names on null failures. The generation uses the default hyphenated GUID
format, removing an equivalent format mutation.

The final report shows 55 killed, zero survived, zero uncovered, zero
timeouts and zero errors. All six refusal code mutations were killed.
This gives 55/55 (100%) at Complete level with the 90% break threshold.
In the selected file Stryker skipped five redundant block removals and
one noncompiling pattern that required a size both below 1 and above
20 MiB. No skipped mutant receives kill credit. The run first generated
mutations across Core. Its global totals include 48,023 outside the
selection and 7,659 compilation rollbacks across the assembly.

Use the [native Stryker instructions](../../../implementations/csharp/verification/mutation/README.md)
to repeat the check. The local reports are in
`.artifacts/atomic-stryker-final/reports`. The JSON report has SHA-256
`6cd15ddd821f8964ab65cb7988267d184791cae636ebcc9e61eb1290bcb92266`.
Whole-library qualification requires separate coverage and mutation runs.

### Follow-up build and package

The follow-up source is `db0933f440217ce21eb210bc118b6e8f2d2068f6` on
`codex/atomic-operation-persistence`. The updated unpublished development
package is in `.artifacts/CIS-0034-followup/CIS.Core.0.1.0-dev.1.nupkg`.
Its manifest names this commit. The original archive is preserved separately.

| Artifact | SHA-256 |
| --- | --- |
| Follow-up package | `e13db46ee36d06ef1a86ab47a42bcab9696c0d329a35a444c9f958a1110f45c0` |
| Packed and tested Core assembly | `19dc92db6b35cf798b0461b1e35612a588a88c9cfcd9c7ff1b535009f3f55a5e` |
| Unchanged packaged atomic-v1.sql | `8d186dcc53af86f62fe4376259890a5296754909a8ad7941ce7795809f3faa36` |

The Release builds for integration and business cases passed without warnings
or errors. SDK whitespace formatting and verification passed on all changed
C# files. The [initial reproduction commands](#reproduction) apply with
`-o ../../.artifacts/CIS-0034-followup` and `--no-build` for the post-build pack.
For integration, group the original expression in parentheses and append
`|FullyQualifiedName~PostgresMessageOnlineMigrationTests.PinnedPreExpiryPublisher`.
The separate filter `FullyQualifiedName~Coordination.PostgreSql.PostgresMigration`
passed all 12 shared migration cases, including interrupted step recovery.

The independent consumer passed in isolation after rebuilding. The Core
and Type Manager helper binaries matched their hashes in the follow-up
package. The sequential rerun passed all 530 unit tests, 28 architecture
and compatibility tests and 251 integration tests in the selection,
including the historical publisher and the independent package consumer.
The 149 coverage cases overlap the integration selection. The 100-owner
database command check again observed 600 commands
through the handler and 100 through the composed path. This verifies
command counts and leaves the original timing screen unchanged.

## Initial source and artifacts

| Item | Exact input or observation |
| --- | --- |
| CISLIB main at intake | `cb79ad06c591e479a8f5110a91b3a966d453368a` |
| Reproducible handler fixture on that Core | `7ae434715a19cae91ccb6e687244ab56ab03e2a7` |
| Implementation and package source | `f94aff29b69c63fbde1a2d69e1baaf8ea2668665` on local branch `codex/atomic-operation-persistence` |
| Unpublished CIS.Core package | `0.1.0-dev.1`, local `.artifacts/CIS-0034/CIS.Core.0.1.0-dev.1.nupkg`, SHA-256 `b553da1f326b46b25872b7cd810eba318b38be06052dbce1ee4385dbbe08064d` |
| Packed lib/net10.0/CIS.Core.dll | SHA-256 `2da2aee4dd79531d9567d71e774de473ea8ffdebe0a68dcac959fc5de9415e45` |
| Packed [atomic-v1.sql](../../../implementations/csharp/src/CIS.Core/Operations/PostgreSql/atomic-v1.sql) | SHA-256 `8d186dcc53af86f62fe4376259890a5296754909a8ad7941ce7795809f3faa36` |
| Ledger reference | `40f895c85ceaabe06d47d45517c5fe4c757733d6`, project reference via `src/Ledger.CisLib/Ledger.CisLib.csproj`, submodule `dependencies/cislib` at `a4276edfe4aaf354ba5e5f231cc449e87f8f81a2` |

The repository tool created CIS-0034 as Proposed, using the existing CIS
development build `a1c8a876e30f387a20e6690286e7a18a0abb22b8`. The creation
record includes in-progress work in this isolated checkout. No approval or
workflow state was changed. The existing scheduler checkout and main branch remain untouched.
The two publisher and health commits at the Ledger pin (`7fff7282` and
`a4276edf`) are ahead of this base. Operations and PostgreSQL Messaging were
identical across those starting pins. Reconcile the other Messaging changes
before adoption. Do not replace Ledger's dependency with an older publisher.

The brief identifies Retail-SQL.csv as
`cc9daecd9240fa4b7253ec74d4cfed798fe63cb46b1624a038dab1f627257b08`.
The original CSV was unavailable here. Its producing revision, pool profile
and on/off meanings remain unverified. Only the supplied aggregates motivated
the inventory. The 212 mixed originals are a different population.

## What moved and what stayed

The following counts are per fresh original after warmup. The fixture creates
one header, attaches the initial result and stages one ordinary event. Counts
assign each client command to exactly one row. The last column describes the
single composed command's work, including nested work.

| Inventory and owner | Before | Handler now | Inside the prepared submission |
| --- | ---: | ---: | --- |
| S33 Operations version | 3 | 0 | Check physical layout once. Online work additionally locks the scope and checks role and activation after the wait. |
| S34 Messaging version and guard | 1 | 0 | Check live layout and set the transaction marker for the installed guard only when staging. |
| S12 journal | 1 | 1 | One exact INSERT with conflict arbitration and native incarnation. |
| Consumer counter | 1 | 1 | One typed function checks the decision and conditionally updates the current revision. |
| S28 storage budget | 2 | 0 | One conditional debit or unlimited predicate. Missing mode alone enters initialization. |
| S10 Messaging | 1 | 1 | Stage the immutable envelope and return IDs, digest and any expiry binding. The handler includes S28 and S34 here. |
| S20 clock | 1 | 0 | Sample inside finalization. Separate after-wait and expiry observations keep their own meaning. |
| S41 journal | 1 | 1 | Finalize only the winning xid and incarnation, including exact base retention and membership count. |
| S45 original confirmation | 2 | 0 | No evidence reload for a new owned claim. The handler validates returned exact own-row evidence in S43. |
| S13 header creation | 1 | 1 | INSERT RETURNING supplies the owned header. A collision requires a fresh locked read. |
| S25/S26 header locks | 1 | 0 | Newly created rows are already owned. Existing attachment or closure locks follow the required ordinal order. |
| S43 participation | 1 | 1 | Insert the bounded membership set. The composed path avoids the extra journal count update. |
| S42 terminal close | 0 | 0 | Conditional on a requested closure. Separate tests include a final attachment with closure. |
| **Provider command activities** | **16** | **6** | **1** |

The six-command handler uses the offline lifecycle layout. On the prepared
online layout, lock, inventory and permission require distinct observations
before selecting compatible columns. A held shared fence can be reused only
on the same native participant and exact original. There is no global grant
cache. An ordinary first-use outgoing miss runs guard/admission, initialization
and a fresh checked attempt. A composed initializer stays inside its routine.
A composed matching conflict uses the initial invocation and two additional
commands for the journal lock and effective evidence. No automatic retry occurs.
Recovery, retained-result lookup, authentication dependencies and privileged
maintenance have their own distinct costs.

## Matched sequential screen

Windows, Docker Desktop Linux, SDK 10.0.401, .NET 10.0.12, Npgsql 10.0.4,
Testcontainers.PostgreSql 4.17.0, PostgreSQL 18.7 image
`postgres@sha256:68e33adb18d9962952f00d5e3b8644305e10e375f98dd652bf6ee6a1836314ba`.
fsync, full_page_writes and synchronous_commit were on. Each cell used its
own isolated installation, real non-owner login, logged Operations v2 and
Messaging v2 tables, two counter rows and the same finite 1,048,576-byte owner
budget. The after fixture also installs the invoker function. The application
source has pooling enabled, maximum four, reset on return enabled, auto-prepare
off, Enlist false, GSS and SSL disabled for this isolated fixture. The owner
uses ReadCommitted. No broker or extra domain read is in the timer. The caller
already has the expected revision. The resolver and authorization are local.

Five warmups preceded 100 sequential accepted originals in each cell. Timing
starts before scope and preparation and ends after the awaited commit and
disposals, including assertions. Each cell verified 105 journal rows, headers,
memberships and outbox records, revision 105, and exact retained bytes equal to
the sum of stored lengths. Driver activities were counted with an Npgsql
ActivityListener. PostgreSQL recorded only the runtime role's statements after
a reset, using pg_stat_statements with track=all, track_planning and
track_io_timing enabled. No request values or SQL arguments appear in this
report. Samples are from the same host at different times. Durations and
process-wide CPU and allocation deltas include local noise. There is no
uninstrumented comparison or percentile extrapolation.

| 100 owners | Original handler | Updated handler | Prepared |
| --- | ---: | ---: | ---: |
| Provider command activities | 1,600 | 600 | 100 |
| Whole owners, ms | 5,590.50 | 2,804.89 | 1,794.35 |
| p50 / p95 / p99, ms | 50.69 / 70.72 / 221.31 | 28.06 / 36.16 / 45.85 | 15.67 / 29.00 / 40.20 |
| Client process CPU, ms | 4,640.6 | 2,375.0 | 1,500.0 |
| Client process allocations, bytes | 16,286,024 | 11,393,088 | 4,104,152 |
| Top-level PostgreSQL calls including controls and other | 1,900 | 900 | 400 |
| Top-level planning / execution, ms | 267.94 / 452.50 | 151.36 / 352.56 | 8.87 / 755.46 |
| WAL bytes | 314,751 | 314,751 | 314,548 |
| Shared block hits / reads / dirtied | 8,501 / 0 / 19 | 6,793 / 0 / 19 | 5,476 / 0 / 20 |

The original run is recorded in `before.log`, the after pair in
`native-verified.log` under the local ignored `.artifacts` directory. A further
run after the source commit (`qualification.log`) recorded 2,304.55 ms
and 1,582.76 ms over 100 owners each, with p50 of 22.40 and 14.48 ms and
the same 600 and 100 activity counts. A prior independent handler run recorded 3,115.54 ms and a previous paired screen
recorded 3,320.76 / 2,542.11 ms. Repeat timings vary. The measured improvement
is in command count, client allocation, owner time and selected row work.
The routine took more inclusive server execution time in this pair. WAL was
nearly unchanged. Fewer client waits do not guarantee lower database CPU.

Each cell contained 200 transaction control statements and 100 other zero-row
top-level statements. The pooled provider's individual reset and checkout costs
were not separately attributed. Transaction commands can share a network
exchange with other work. No packet or protocol trace was captured. The
prepared cell had 1,000 tracked nested calls, including 200 version, 200
journal, 200 header or membership, 100 counter, 100 budget, 100 stage and 100
other. These overlap the parent time and WAL. Do not add them to the top-level
figures. The group label follows the first matching relation in a statement.

In a separate diagnostic, two samples on the same connection bracketed the new
write. Subtracting counters avoids including pending work from earlier pooled
use. With one and then 101 unrelated committed originals, each with a header,
membership and event, the target original used four inserts (journal, header,
membership, outbox), three updates (counter, quota, finalized journal), no
deletes, seven indexed tuple fetches, zero sequential tuples read and two HOT
updates. The probes rolled back and left the target unchanged. This small
screen cannot establish large-history performance or cost for large payloads.

### Runtime-role statement totals

Each category is aggregated from a normalized query shape. The handler's
combined staging statement matches the version category. Its three journal
commands include the membership write. In the routine the membership INSERT
matches the header prefix. A planned but unused clock branch has zero calls.
The rows column is the statement result or affected count, distinct from
physical writes. Timing is in milliseconds.

| Path | Level | Category | Calls | Rows | Plan | Execute | WAL B | Hits | Reads | Dirtied |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Before | top | budget | 200 | 200 | 17.69 | 21.07 | 7450 | 600 | 0 | 0 |
| Before | top | clock | 100 | 100 | 2.00 | 0.70 | 0 | 0 | 0 | 0 |
| Before | top | domain | 100 | 100 | 8.48 | 10.15 | 7904 | 400 | 0 | 0 |
| Before | top | header | 200 | 200 | 28.92 | 65.63 | 75503 | 1030 | 0 | 6 |
| Before | top | journal | 500 | 500 | 177.55 | 280.30 | 132553 | 5060 | 0 | 6 |
| Before | top | other | 100 | 0 | 0.00 | 2.42 | 0 | 0 | 0 | 0 |
| Before | top | stage | 100 | 100 | 5.21 | 40.06 | 91341 | 611 | 0 | 7 |
| Before | top | transaction | 200 | 0 | 0.00 | 0.95 | 0 | 0 | 0 | 0 |
| Before | top | version | 400 | 400 | 28.09 | 31.22 | 0 | 800 | 0 | 0 |
| Handler | top | domain | 100 | 100 | 7.45 | 6.78 | 7904 | 400 | 0 | 0 |
| Handler | top | header | 100 | 100 | 10.98 | 48.72 | 70103 | 622 | 0 | 6 |
| Handler | top | journal | 300 | 300 | 90.22 | 247.75 | 137953 | 4560 | 0 | 6 |
| Handler | top | other | 100 | 0 | 0.00 | 2.30 | 0 | 0 | 0 | 0 |
| Handler | top | transaction | 200 | 0 | 0.00 | 0.82 | 0 | 0 | 0 | 0 |
| Handler | top | version | 100 | 100 | 42.71 | 46.19 | 98791 | 1211 | 0 | 7 |
| Prepared | nested | budget | 100 | 100 | 16.31 | 12.96 | 7450 | 400 | 0 | 0 |
| Prepared | nested | clock | 0 | 0 | 1.08 | 0.00 | 0 | 0 | 0 | 0 |
| Prepared | nested | domain | 100 | 100 | 5.89 | 5.75 | 7904 | 400 | 0 | 0 |
| Prepared | nested | header | 200 | 200 | 10.85 | 108.59 | 112087 | 2023 | 0 | 7 |
| Prepared | nested | journal | 200 | 200 | 25.81 | 139.66 | 95766 | 1642 | 0 | 6 |
| Prepared | nested | other | 100 | 100 | 36.36 | 5.23 | 0 | 0 | 0 | 0 |
| Prepared | nested | stage | 100 | 100 | 9.82 | 37.76 | 91341 | 611 | 0 | 7 |
| Prepared | nested | version | 200 | 200 | 10.12 | 9.75 | 0 | 400 | 0 | 0 |
| Prepared | top | atomic | 100 | 100 | 8.87 | 750.70 | 314548 | 5476 | 0 | 20 |
| Prepared | top | other | 100 | 0 | 0.00 | 3.84 | 0 | 0 | 0 | 0 |
| Prepared | top | transaction | 200 | 0 | 0.00 | 0.92 | 0 | 0 | 0 | 0 |

## Acceptance boundaries

| Criterion | Status | Evidence and limits |
| --- | --- | --- |
| CB-AC01 capability | Passed for selected current layouts. Historical overlap open | Offline and online suites exercise live guard, activation, owner and scope. The atomic test uses both actual prepared layouts, rejects an inactive scope and rotates the deployment. Historical overlap is described below. |
| CB-AC02 compatibility | Passed in scope | Independent public package consumer, current Core dependency and architecture checks, normal Operations and Messaging fixtures, typed registration and unsupported-provider refusal. Other native providers have no new guarantee. |
| CB-AC03 composition | Passed for the v1 shape | Real counter CAS, journal, protected result and event on one connection and xid, checked native receipt and one Npgsql command per fresh owner across the measured sample. An independent observer sees no effects before completion. |
| CB-AC04 original | Passed in scope | Same and changed intent after domain access revocation, conflict winner or rollback, conditional refusal, one-microsecond expiry, incompatible version, malformed payload and independent authorized result lookup. |
| CB-AC05 failure and cleanup | Passed in scope | Denied, stale, foreign owner, deployment, quota, missing header, injected finalize, membership and outbox faults. Cancellation before apply, during a blocked claim and before commit. Real commit followed by a simulated acknowledgement or disposal exception. No live network-loss claim. |
| CB-AC06 lifecycle | Passed in scope | Exact owned membership, generation mismatch, attach and close, retained tail and release observation, concurrent lock and cleanup, expired and malformed prior results. Existing multi-change and historical confirmation paths remain authoritative. |
| CB-AC07 Messaging | Passed for one eligible event | Finite and unlimited, first-use winner commit and rollback, mode mismatch and capacity, native expiry, actual digest and source receipt, publisher and existing reply-anchor tests. No external delivery test or extra transactional Audit in this profile. |
| CB-AC08 physical efficiency | Partially qualified | Native statement and row counts, WAL, shared blocks, process CPU and allocations, observed command activities and owner time above. Per-packet counts, server process CPU, full plans and lock timings, phase-by-phase checkout and recovery latency, TOAST attribution and a broad history curve remain unmeasured. |
| CB-AC09 concurrency | Passed for the selected cases | Observed actual PostgreSQL blocking and release, independent unlimited scopes, same key, different keys with the same revision, finite budget race and concurrent disposal. The finite owner budget deliberately serializes its own debits. |
| CB-AC10 provenance | Local handoff available, external verification deferred | Exact code, local package, installer and consumer guidance. Raw trace reconciliation, Ledger adoption, full quality campaign, release and production approval remain open. |

The historical `PinnedPreExpiryPublisherCoexistsAndCannotReenterTheActivatedOwner`
test failed twice with SQLSTATE 40P01 at the physical prepare step
(`PostgresMessageOnlineMigrationTests.cs`, line 63), then passed twice in
focused runs. The overlap uses the compiled pre-expiry publisher from
`3bf5973e6f42f1aceed37d063149bdbb8b3874bc`. The current outgoing stage had
not yet executed in that branch. No migration checksum, retry, timeout or
historical assertion was changed. The initial filter excluded HistoricalRuntime.
The [follow-up](#online-messaging-migration) reproduces three cycles and
includes the historical runtime.

## Reproduction

Use an isolated checkout of the source pin above and the pinned SDK from
`implementations/csharp`. The Docker tests use the maintained owned-service
fixtures. Run the package consumer while the output directory is stable.

```powershell
dotnet restore CisLib.slnx --locked-mode
dotnet build tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-restore -m:2 -p:UseSharedCompilation=false -nr:false
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-build --no-restore --settings tests/CIS.Core.IntegrationTests/service-tests.runsettings --filter "(FullyQualifiedName~IntegrationTests.Operations.Postgres|FullyQualifiedName~IntegrationTests.Messaging.PostgresMessage|FullyQualifiedName~CommonTestingPackageTests)&TestCategory!=ExtendedStress&TestCategory!=HistoricalRuntime" --logger "console;verbosity=detailed"
dotnet test tests/CIS.Core.UnitTests/CIS.Core.UnitTests.csproj -c Release --no-restore --filter "(FullyQualifiedName~.Operations.|FullyQualifiedName~.Messaging.|FullyQualifiedName~.Transactions.)&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress"
dotnet test tests/CIS.Core.ArchitectureTests/CIS.Core.ArchitectureTests.csproj -c Release --no-restore --filter "FullyQualifiedName~ShippingDependencyTests|FullyQualifiedName~OperationScope|FullyQualifiedName~RuntimeContractTests|FullyQualifiedName~CompatibilitySampleTests"
dotnet pack src/CIS.Core/CIS.Core.csproj -c Release --no-restore -p:UseSharedCompilation=false -nr:false -m:2 -o ../../.artifacts/CIS-0034
```

For the old measurement, use the test-only commit in a separate checkout with
the same restore and integration build, selecting
`FullyQualifiedName~PostgresAtomicOperationTests.MeasureSequentialOwnerAsync`.
For the after pair select `FullyQualifiedName~PostgresAtomicOperationTests.MeasureOriginalOwnerAsync`.
Keep the service settings and detailed console logger. The source-pinned
package was inspected for its repository commit, DLL and SQL template. It uses
the existing development version. A fresh archive can have a different hash
because packaging metadata and timestamps can vary. Use an isolated local
feed or package cache when evaluating another build with the same version.

## Initial scoped checks

The pinned source completed 219 of 219 selected integration cases in
`qualification.log`, including the independent consumer rebuilt against
the actual local assemblies. Its freshly packed archive is separate from the
handoff archive. Their DLL hashes agree. The Release build completed with zero warnings and errors. The changed C#
files passed the ordinary SDK whitespace formatter and verification. Focused
tests passed for 515 unit and 28 architecture and compatibility cases.
Earlier runs caught a quoted schema argument in the installer, a package hash mismatch during recompilation, an incorrect expectation of no secondary
rollback error after the simulated lost acknowledgement, and a pooled-counter
probe that included prior unflushed work. The installer uses a literal schema
name for the privilege check. The package check now runs after compilation.
The fixture expects the actual rollback diagnostic while retaining Unknown.
Physical counters are measured as same-owner deltas.

Stryker 4.16.0 was limited to the stale and protection classification lines
in `PostgreSqlAtomicOperation.cs` and their nine native cases, with the
repository thresholds unchanged. Project analysis returned no projects from
either the product or test directory, including with a resolved project path.
No automated mutation score was produced. A separate manual control mapped
CA001 to Capacity in an isolated build of Core. The real PostgreSQL
`StaleDeniedAbandonedRefusedAndWrongOwnerDoNotBecomeSuccessfulWork` case
failed with expected Stale and actual Capacity, and passed against the
unchanged Release DLL. The deliberate faulty outputs were removed and the
package digest rechecked. This single control does not satisfy the 90%
release mutation gate.

### Initial additional coverage and limits

The [admission cases](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresAtomicOperationTests.Admission.cs)
at test-only commit `4901157fa8267adcd2e1bd8f62c10edbb259cdc4` add six
cases after the implementation pin. They include actual runtime UPDATE
revocation, a server-raised serialization signal for classification, lock
timeout under a real blocker, incorrect original binding, unregistered
provider, result decode refusal and pressure before and during event admission.
The producer assembly and deployment script are unchanged.

All 66 selected cases passed with the shipping collection settings plus
the service run configuration. This overlaps the 219 cases above. In the
last Cobertura report the seven added runtime C# files accounted for 447/464
distinct executed lines (96.3%) and 280/354 taken branches (79.1%). Per-file
line counts deduplicate the same line across generated classes. The scoped
run exercised 7,159/81,891 lines and 2,942/56,128 branches across Core.
A selective sample cannot establish release-wide coverage. Branch coverage
in the added files is below 90%. Full release thresholds of 95% lines, 90%
branches and 90% mutation are unchanged and unqualified.

| Added runtime file | Lines hit | Branches taken |
| --- | ---: | ---: |
| PostgreSqlMessagingStore.Atomic.cs | 36 / 37 | 36 / 42 |
| PostgreSqlMessagingStore.Stage.cs | 55 / 57 | 15 / 16 |
| PostgreSqlAtomicContract.cs | 56 / 57 | 53 / 74 |
| PostgreSqlAtomicContracts.cs | 30 / 30 | 7 / 8 |
| PostgreSqlAtomicOperation.cs | 155 / 161 | 130 / 158 |
| PostgreSqlOperationJournal.Atomic.cs | 73 / 76 | 30 / 40 |
| PostgreSqlOperationJournal.Fresh.cs | 42 / 46 | 9 / 16 |

Reproduce from the test-only commit with the integration project, the
repository's `verification/coverage/shipping.runsettings` collector and the
service settings' environment, timeout and MSTest elements. Use
`--collect "Code Coverage"` with
`(FullyQualifiedName~PostgresAtomicOperationTests|FullyQualifiedName~PostgresMessageStorageBudgetTests|FullyQualifiedName~PostgresOperationProtectionTests)&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress`.
The merged local settings and report are in `.artifacts/native-coverage.runsettings`
and `.artifacts/coverage-final` at the worktree root.

The local CIS graph build returned partial status, zero errors and 146
warnings. The subsequent repository doctor returned zero errors and 317
warnings. The imported source deliberately retains its exact bytes and
therefore has no YAML front matter. The local graph snapshot predates the
last test file and verification edits. It is advisory and does not establish
a closed change. Relative links were also checked against the working tree.

No workflows were changed or dispatched, and no release, external handoff,
broker campaign, large workload, production rollout or Ledger integration was
performed. The [follow-up](#follow-up-verification-on-25-december-2026) addresses the
historical overlap and focused quality results. Raw trace provenance, physical
measurements and whole-library release qualification remain open.
