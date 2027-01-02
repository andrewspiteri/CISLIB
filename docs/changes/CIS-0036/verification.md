---
title: PostgreSQL receipt guard qualification
type: verification-record
status: draft
change_id: CIS-0036
cis:
  stable_id: cislib:change:cis-0036:verification
---

# PostgreSQL receipt guard qualification

[PR 29](https://github.com/andrewspiteri/CISLIB/pull/29) targets CISLIB main at `25b4a828ce5f0d2f5ad968e350ff073e712cccb8`. The [registered outcome](proposal.md) covers the provider guard and its standalone upgrade. Ledger integration is a separate fresh-install decision. Do not prepare an occupied Ledger store with the generic feature plan.

## Source and registration

| Revision | Scope |
| --- | --- |
| `30f3d734` | Fresh installation short circuit. Earlier timing experiments only covered this part. |
| `f1a12f5c7056ed6f62f792014ecc0430a7da314c` | Reviewed candidate with the appended standalone migration. Its original branch remains available. |
| `2e0954e6dc5d2c993ef2f1c3d77aadedc77f2b42` | Owner execution on fresh installation, predecessor checks and regression tests. |
| `ed39679f2f29b473468da726f869df1a06a374e4` | Documentation correction and clean Git baseline at registration. Same implementation tree as the previous revision. |

CIS registration followed testing. The provider had no local graph manifest at intake. On 2 January 2027 the approved local build used CIS `0.3.0+a1c8a876e30f387a20e6690286e7a18a0abb22b8-yaml1812` and completed in 302.24 seconds. The sampled peaks were 2,314,407,936 bytes of process memory and 1,568,038,636 bytes of local storage, within the 15-minute and 8 GiB limits for each resource. The graph and build logs stay local.

The build produced 68,964 nodes and 413,586 edges. It reported partial status with no errors and a missing CIS-0028 result from `rm08-traceability.md`. Validation before registration returned fresh with no errors and 58 warnings. These comprised the missing historical receipt, one component-identity warning covering 4,043 symbol or test nodes, and 56 lifecycle warnings. The graph matched the schema class exactly. The proposal records the full root, graph build ID and Git baseline. The graph predates the new registration files. No historical receipt or lifecycle decision was replaced.

## Native observations

- On dedicated PostgreSQL fixtures, nested statement counts showed one finite-source lookup on claim and one on completion before upgrade. Both were zero after upgrade and on fresh v3. Isolated insert and update checks also showed that the trigger no longer acquired an outbox `AccessShareLock` for two empty references. Independent reply validation can still access that table.
- An ordinary handoff, reply or both retained the lookup. Finite sources in either slot were rejected even when row security hid them from the caller. Missing targets failed foreign keys. Rejections retained their required handoff.
- Installation v2, expansion, owner gate, retention and writer fence SQL resources were byte-identical to main. Preparation retained previously recorded checksums and appended one step. Repeating it preserved history. Injecting a failure after replacement rolled back the function and history. Retry recorded the step once.
- A changed predecessor failed before elevation. Altered function bodies, execution identity, search path and disabled trigger bindings were refused. Ordinary and feature validation also rejected drift after preparation.

See the [deployment contract](../../modules/messaging/delivery-expiry.md), [native fixture guide](../../modules/messaging/testing.md), [lookup and visibility tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageOnlineMigrationTests.Anchor.cs) and [recovery tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageOnlineMigrationTests.AnchorRecovery.cs).

## Verification

Windows, .NET SDK 10.0.401 and Docker. From `implementations/csharp`, locked restore and the Release solution build succeeded with zero build warnings or errors. The four C# files edited during qualification passed the scoped SDK whitespace check. All 511 final focused tests passed with no skips. Both integration reports passed `eng/VerifyServiceTestReport.cs`.

```powershell
dotnet restore CisLib.slnx --locked-mode
dotnet build CisLib.slnx -c Release --no-restore -m:2 --disable-build-servers -v:q
$native = 'tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj'
$settings = 'tests/CIS.Core.IntegrationTests/service-tests.runsettings'
dotnet test tests/CIS.Core.UnitTests/CIS.Core.UnitTests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~Messaging&TestCategory!=RequiresDocker&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress'
dotnet test $native -c Release --no-build --no-restore --settings $settings --filter 'FullyQualifiedName~IntegrationTests.Messaging.PostgresMessage&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress'
dotnet test $native -c Release --no-build --no-restore --settings $settings --filter 'FullyQualifiedName~IntegrationTests.Messaging.MessagingPackageConsumerTests'
```

| Windows selection | Passed | TRX SHA-256 |
| --- | ---: | --- |
| Messaging unit | 355 | `4f31d47875d9c716fdaab6c2655853c0394a17385d9744c21df49184371d4389` |
| PostgreSQL Messaging | 153 | `87f093825b5e5eae321a931995c64578028164dbee399c10f6c11efa2764c795` |
| Package consumers | 3 | `b33d94973c397a7601c8267b6b296844eb9194ca746a3cf351dbc2a6a662f865` |

The GitHub service workflow passed at [2e0954e6](https://github.com/andrewspiteri/CISLIB/actions/runs/53269724141) and [ed39679f](https://github.com/andrewspiteri/CISLIB/actions/runs/53271585077). Each run reported 231 general, 189 Messaging, 23 transport, 180 Management and 30 Node service cases with zero failures and skips. These selections overlap the local tests. Neither run included this later registration.

Strict documentation validation at the registration baseline passed with 681 entries and no warnings. The catalogue gained 117 missing entries and 123 files gained headers. All original bodies matched their earlier Git blobs. For historical whole-file hashes, use the original revision and path in the seven provenance headers. The previous manifests remain unchanged.

This is provider evidence only. Full coverage, mutation and release qualification, installation into Ledger and matched performance measurements are separate. No workflow settings, transaction boundaries, broker acknowledgements or checkpoint policies changed.
