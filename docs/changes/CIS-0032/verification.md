---
title: CISLIB online migration corrections verification
type: verification-record
status: draft
change_id: CIS-0032
---

# Online migration correction report

The [PR 25 review follow-up](review-corrections.md) records the subsequent
corrections and separates their verification from this original revision.

The selected checkout was `codex/rm10-scheduler-triggers` at
`cedfbfcf0265ebabd7054ec2434a443958123d73`, with unrelated Scheduler work
in the working tree. That commit is an ancestor of the audited
`3f7394caf4a53da204524ba12a11e1c6a48fbdbf`. The descendant brings in the
Operations lifecycle, Messaging expiry and Management Rule Engine work that
the audit reviewed. The isolated `codex/online-migration-corrections` branch
starts at the audited revision. The original checkout stays separate.

CIS created the [change dossier](proposal.md), built the baseline graph and
ran bounded impact analysis from the Operations, Messaging and Coordination
schema definitions. The [generated impact review](impact.md) contains 90
proposed findings, with traversal truncation and pre-existing extraction
warnings. The proposal and dispositions remain open for the maintainer's
governed approval. Source reconciliation additionally followed Management,
portal, Transactions, testing and deployment consumers directly.

## Finding-by-finding closure

| Audit finding | Implementation | Evidence |
| --- | --- | --- |
| §2 and §8. Physical history, runtime contracts and verified preparation were coupled to exact version checks | The [common runner](../../../implementations/csharp/src/CIS.Core/Persistence/PostgreSql/PostgreSqlMigrationPlan.cs) resolves module dependencies and checks immutable history. Legacy claims are adopted explicitly. Durable checks precede runtime readiness. Named schema ownership spans multiple commits. | `PostgresMigrationPlanTests` and Management native CLI verification. |
| §3. Operations upgrade held broad exclusive locks and backfilled the entire journal | [Online Operations preparation](../../../implementations/csharp/src/CIS.Core/Operations/PostgreSql/PostgreSqlOperationSchema.Preparation.cs) expands first, gives omitted UUID fields a default, validates and builds indexes separately, and backfills the exact activated owner's retained rows in committed batches. | `PostgresOperationProtectionTests.Online.cs` covers retained bytes, unrelated null incarnations, adoption, bounded resume and continued protection. |
| §4. Messaging expansion blocked writes and coupled new expiry policy selection to ongoing enforcement | [Online Messaging preparation](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingSchema.Online.cs) splits expansion, check validation and concurrent indexes. [Messaging options](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingOptions.cs) distinguish compatibility and enforcement from producer bindings. | `PostgresMessageOnlineMigrationTests` and the retained offline expiry tests. |
| §5. Legacy readers, publishers, maintenance and outstanding work could bypass activation | The [role fence](../../../implementations/csharp/src/CIS.Core/Persistence/PostgreSql/PostgreSqlMigrationRoleFence.cs) verifies distinct compatible credentials, retired logins, effective access, live sessions and prepared transactions. The module row policies block the exact activated data scopes, including another route or alias of the same Messaging owner. | Historical fixture runs the unmodified CISLIB assembly built from `3bf5973e6f42f1aceed37d063149bdbb8b3874bc` in a separate process. The fixture shares the prepared database and schema with the current adapters. |
| §6.1 and §6.4. Management used exact readiness, repeated provenance DDL and lacked ordered ownership | The [Management manifest](../../../implementations/csharp/applications/CIS.Management.Service/Persistence/ManagementSchema.Online.cs) declares `management-authority-v1` and ordinary Operations and Messaging. Historical provenance is adopted and checked. `--migrate`, `--migration-status` and `--validate-schema` select the common plan. | Native Management upgrade/reconstruction, offline v11 adoption and explicit CLI checks. |
| §6.2. Release-history copy and accounting needed a live-writer bridge | [Management bridges](../../../implementations/csharp/applications/CIS.Management.Service/Persistence/ManagementSchema.OnlineBridges.cs) preserve retained history across old omitted writes, bounded backfill and cleanup under the existing catalog guard. Charge transfer follows a newly recorded history row. | `LegacyReleaseBackfillResumesAcrossPublicationAndNativeQuotaCleanup`. |
| §6.3. An older identity writer could retroactively change reset outcomes | The counter bridge allocates the real introduction revision for an omitted field under the ruleset lock and retains asynchronous projection. | `NativeCountersOrderFirstAcceptanceAcrossResetAndRecoverFromProjectionFailure` includes the old column-omitting statement and reconstructs the earlier outcome. The statement reproduces the writer compatibility case without a historical Management process. |
| §7.1. Portal verified an exact inventory | The [portal installer](../../../implementations/typescript/applications/management-portal/scripts/migrate.mts) adopts verified legacy layouts and records checksums under the existing advisory lock. The [runtime verifier](../../../implementations/typescript/applications/management-portal/src/server/session-schema.ts) checks the v1 protocol, owned structures, a recognized one-to-one extension and runtime privileges. | `ManagementPortalMigrationTests` exercises the Node installer against PostgreSQL. |
| §7.2. Coordination used a physical version as its protocol | The [Coordination manifest](../../../implementations/csharp/src/CIS.Core/Coordination/PostgreSql/PostgreSqlCoordinationSchema.cs) verifies and adopts the retained fencing v1 protocol. It checks allocator settings and identity without changing the existing sequence. | `AdoptsLiveFencingAuthorityAndRejectsAnAllocatorChange`. |
| §8 and §9. Deployment could start before successful preparation | The [Management rollout recipe](../../../implementations/csharp/applications/CIS.Management.Service/deployment/deploy.local.sh) forces a fresh job and checks its completed exit before promotion. The [portal local gate](../../../implementations/typescript/applications/management-portal/scripts/deploy-local.mts) starts the verified artifact after successful preparation with deployment credentials removed. | Controlled real Compose gate runs, process-level portal refusal, and separate actual Management CLI preparation results. |

## Rollback and recovery

The local `cislib-postgresql-rollback-win-x64.zip` contains the conventional
Management folder publish and the compatibility runtime tested here. It
requires .NET and ASP.NET Core 10.0.12. Bundled provider versions are Npgsql
10.0.4 and RabbitMQ.Client 7.2.2. The ZIP SHA-256 is
`5d606947b06eeed0915951c7dba9f54035595ec9c74c1e7d265407b4c00e95ed`.
The published Core, Management and Npgsql assemblies matched the files loaded
by the integration test project byte for byte.

The earlier-manifest test uses the same compatibility implementation and
chooses the preceding module requirements. It accepts a verified later physical
history and recovers representative records already written after upgrade.
Operations and Messaging must retain the migration-capable `CIS.Core.dll`
from this change, .NET 10, Npgsql 10.0.4 and the consuming application's
prepared runtime and maintenance adapters. Their feature-producing bindings
can be disabled. An arbitrary older application artifact requires its own
compatibility test. In particular, audit-era Management needs its original
markers, and pinned pre-lifecycle and pre-expiry processes are coexistence
probes for eligible scopes.

Use the [implementer guide](../../modules/postgresql-preparation.md) for
registration, preparation, validation, status, per-owner activation and
retry. Leave compatible running instances serving on blocked or unresolved
preparation. Keep additive structures, captured obligations and original
business data across rollback. Rerunning the selected preparation reconciles
durable activity. PostgreSQL's concurrent index operation can leave invalid
catalog state and must run outside a transaction block. [PostgreSQL index reference](https://www.postgresql.org/docs/18/sql-createindex.html).

## Executed verification

The final filtered suite ran on Windows with .NET SDK 10.0.401, .NET and
ASP.NET Core 10.0.12, Docker 29.6.1 and the pins in
`IntegrationServices.cs`. PostgreSQL reported 18.7 and the fixture verified
durability settings. Node 24.15.0 and npm 11.13.0 were available locally.
The portal's recorded toolchain is Node 24.16.0 and npm 11.12.1.

From `implementations/csharp`:

```powershell
dotnet build tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-restore --nologo -v quiet
$env:CIS_TEST_NODE_EXECUTABLE = 'C:/nodejs/node.exe'
$selection = 'FullyQualifiedName~PostgresMigrationPlanTests|FullyQualifiedName~PostgresMessageOnlineMigrationTests|FullyQualifiedName~PostgresMessageDeliveryExpiryTests|FullyQualifiedName~PostgresOperationProtectionTests|FullyQualifiedName~PostgresCoordinationAuthorityTests|FullyQualifiedName~ManagementOnlineMigrationTests|FullyQualifiedName~ManagementPortalMigrationTests|FullyQualifiedName~ExplicitVersionOneUpgradePreservesMetadata|FullyQualifiedName~NativeCountersOrderFirstAcceptance'
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-build --no-restore --settings tests/CIS.Core.IntegrationTests/service-tests.runsettings --filter $selection --logger 'trx;LogFileName=online-migration-final.trx'
dotnet publish applications/CIS.Management.Service/CIS.Management.Service.csproj -c Release --no-build --no-restore -o ../../.artifacts/rollback-compatibility --nologo -v normal
```

Final native result in `tests/CIS.Core.IntegrationTests/TestResults/online-migration-final.trx`
under that directory was **37 executed, 37 passed, 0 failed, 0 skipped** in
2 minutes 33 seconds. This includes the retained offline fence assertions and
both historical provider-process cases. A provisional 14-case run also passed.
Earlier runs found missing transaction isolation in a test login registration
and a schema verifier looking for the Messaging maintenance timestamp on the
wrong table. Those were corrected and rerun.

Targeted C# whitespace formatting and `--verify-no-changes` succeeded using
the pinned SDK. Both direct TypeScript compiler invocations succeeded from
`implementations/typescript`:

```powershell
node node_modules/typescript/bin/tsc -b packages/client-core packages/management-client examples/next-server
node node_modules/typescript/bin/tsc -p applications/management-portal/tsconfig.json --noEmit
```

| Acceptance scenarios | Observed result and bounds |
| --- | --- |
| AC-01–03 | Fresh Messaging and Management preparation resolved packaged installs. Recognized Operations v1 and offline v2, Messaging v2 and offline v3, Management v1/v7/v11, Coordination v1 and legacy portal data were verified in native cases. Repeat, checksum mismatch, duplicate module, dependency cycle, altered allocator and foreign portal relation cases were checked. |
| AC-04–07 | Pinned unmodified Operations and Messaging providers used the same schema as new adapters. The measured Messaging run kept legacy B working during a 416.1 ms physical preparation with five round trips, and recorded three around the 171.2 ms activation. The maximum measured round trips were 586.4 ms and 325.7 ms respectively, including fixture first use. Old A Operations work completed its admitted native transaction before activation proceeded. A pinned Messaging A process committed an ordinary reservation, and the compatible publisher recovered it after activation. Retired re-entry and a legacy publisher using another alias were denied access. |
| AC-08–10 | Two concurrent runners, a 500 ms lock budget, an 8 second statement budget, cancellation, and a writer holding a lock across the concurrent index attempt were exercised. An invalid native index was observed and recovered while retaining 501 records. Atomic step failure preserved an earlier commit. The provider seam deliberately lost acknowledgement after a real commit and a fresh connection verified durable state. The seam injected the acknowledgement error at the provider boundary. |
| AC-11 and AC-18 | Scope-specific Operations backfill stopped at a one-row batch limit, resumed and left an unrelated owner's retained null incarnation alone. The target supporting the intermediate shape remained usable. Management also resumed a bounded release-history transition with native publication and cleanup. |
| AC-12–13 | An earlier compatible manifest prepared against later history with committed data retained. Operations kept previously protected evidence through cleanup after disabling creation. Messaging retained expiry maintenance after removing producer policy. These exercised the compatibility runtime packed above. |
| AC-14–16 | Native Management release history, quota and historical column-omitting writer cases passed. The counter reset result excluded later identities and the async projector recovered. Coordination retained authority, monotonic generation and stale rejection during adoption. The portal retained a v1 session through extension preparation and verified it as a restricted role. |
| AC-17 | A separate Docker Compose 5.3.0 fixture ran the checked-in gate against controlled job exits for failure, timeout, unresolved outcome and cancellation. The same old container kept running on all four exits. A good retry promoted, and a repeat recreated preparation while keeping the promoted container. The management CLI separately exercised six actual PostgreSQL preparation/status/validation checks, including access denial after revocation and verification after restoring the grant. These fixtures passed six checks each. |

The Compose and CLI harness invocations were `./verify-gate.ps1` and
`./verify-cli.ps1` from the local `.artifacts/management-gate-native` directory
of the original CISLIB workspace. The Compose harness controlled its job's
process outcomes, while the CLI and module suite used real provider outcomes.

## Qualification boundaries

The local Management Compose recipe has a single fixed listener. It preserves
the running container through preparation failure, timeout, cancellation and
unresolved results. The deployment of multiple serving replicas needs a
capacity-preserving rolling update of their actual service topology. Native
fixtures use isolated development databases and small, explicit workloads.
They establish locking and consistency for those fixtures. Production service
limits, rollout topology and credentials remain deployment inputs.
