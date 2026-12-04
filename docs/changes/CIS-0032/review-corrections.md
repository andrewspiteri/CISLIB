---
title: CIS-0032 PR 25 review corrections
type: verification-record
status: draft
change_id: CIS-0032
---

# PR 25 review corrections

The review examined commit `e9908ed21149e3366474d2d47b27dff96deac8aa`.
The original [closure and verification](verification.md) records the
evidence for that revision. This follow-up stays within CIS-0032 and covers
the six review findings plus the failure in the original Services job.

| Finding | Correction | Focused regression |
| --- | --- | --- |
| 1. Messaging retention saw processing rows without their pending handoffs | A [separate recorded migration](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/online-expiry-retention-gate.sql) applies the owner's compatibility boundary to processing, rejections and storage accounting. It retains the original outbox gate migration identity. The corrected prepared runtime verifies the retained boundary. | `EarlierActivatedOwnerUpgradeFencesDestructiveHistoricalAndOrdinaryRetention` upgrades a simulated earlier activation and exercises both ordinary and unmodified historical maintenance with due processing retention and an unresolved handoff. |
| 2. Management's plan and adapters selected different dependency contracts | [Management](../../../implementations/csharp/applications/CIS.Management.Service/ManagementDatabase.cs) selects the prepared Operations adapter and uses one setting for Messaging preparation and runtime expiry enforcement. The ordinary profile rejects offline Messaging v3 or an active owner that requires the compatible expiry adapter. The expiry profile continues processing and maintaining stored obligations. | `PreparedHistoricalDependenciesServeMetadataReplayAndPublishAudit` exercises actual preparation, host startup, metadata journal replay and Audit delivery for the supported offline dependency layouts. |
| 3. Adoption accepted incompatible structure | [Operations](../../../implementations/csharp/src/CIS.Core/Operations/PostgreSql/PostgreSqlOperationSchema.Preparation.cs) compares the full key and verifies its collations. [Messaging](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingSchema.BaseVerification.cs) checks actual required primary keys, indexes, defaults and handoff foreign-key behavior. [Coordination](../../../implementations/csharp/src/CIS.Core/Coordination/PostgreSql/PostgreSqlCoordinationSchema.cs) shares the provider's durability predicates and checks the initial grant default and key. | Malformed legacy key, default, index, foreign key and unlogged-table cases require rejection before adoption history is written. |
| 4. An earlier Operations target skipped residual protection verification | The base target verifies recorded or present lifecycle fences even when its installation manifest omits lifecycle steps. Readiness also checks the protection structures applicable to the active runtime. | The earlier compatible target accepts the healthy expansion and refuses disabled journal row security. |
| 5. Operations rejected a verified fresh owner and depended on removed retired logins | Fresh activation checks for prior scope evidence under its barrier and accepts an empty retirement list for a fresh scope. An existing activation verifies its exact compatible login and present retirement conditions. | Fresh and occupied scope cases and repeat preparation after removal of an obsolete login. |
| 6. Portal history depended on a fixed step count | [Portal readiness](../../../implementations/typescript/applications/management-portal/src/server/session-schema.ts) verifies the required contract and known digests independently of later records. It reads a stable, read-only snapshot and accepts later applied entries from protected schema-owner history. | `LegacySessionsAndKnownExtensionSurvivePreparationWithRestrictedRuntime` adds a third compatible migration, keeps the session ready, and exercises an incompatible contract, writable history and an unregistered relation. |
| Original Services CI failure | The isolated Management replica now authenticates as an actual restricted login. It retains its network-boundary and authority assertions. | `IsolatedReplicaFailsClosedWhileHealthyReplicaRetainsAuthorityAndReconcilesManagedAdmissionAfterReplicaLoss`. |

The [original Services job](https://github.com/andrewspiteri/CISLIB/actions/runs/47316627886/job/144985240594)
finished with 385 passed, 1 failed, and 0 skipped. The failure was the
isolated replica's migration-history access check. The
[pinned Node job](https://github.com/andrewspiteri/CISLIB/actions/runs/47316627886/job/144985240970)
passed. The corrected revision has its own service result.

## Native verification

The corrected Windows suite ran **93 native cases**, with 93 passed, 0 failed
and 0 skipped in 3 minutes 10 seconds. It used the pinned .NET 10.0.401 SDK
and .NET and ASP.NET Core 10.0.12, PostgreSQL 18.7, RabbitMQ 4.4.1 and the local
Node 24.15.0 executable. The separate historical processes built unmodified
providers from `3bf5973e6f42f1aceed37d063149bdbb8b3874bc`. The Messaging
historical witness completed six round trips across 567.0 ms of preparation
and four across 216.9 ms of activation. These durations describe the isolated
fixture and include first-use cost.

From `implementations/csharp`:

```powershell
dotnet build tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-restore --nologo -v quiet
$env:CIS_TEST_NODE_EXECUTABLE = 'C:/nodejs/node.exe'
$selection = 'FullyQualifiedName~PostgresMigrationPlanTests|FullyQualifiedName~PostgresMessageOnlineMigrationTests|FullyQualifiedName~PostgresMessageDeliveryExpiryTests|FullyQualifiedName~PostgresMessageStoreTests|FullyQualifiedName~PostgresOperationProtectionTests|FullyQualifiedName~PostgresCoordinationAuthorityTests|FullyQualifiedName~ManagementBackendTests|FullyQualifiedName~ManagementAvailabilityTests|FullyQualifiedName~ManagementOnlineMigrationTests|FullyQualifiedName~ManagementPortalMigrationTests|FullyQualifiedName~NativeCountersOrderFirstAcceptance'
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-build --no-restore --settings tests/CIS.Core.IntegrationTests/service-tests.runsettings --filter $selection --logger 'trx;LogFileName=pr25-review-final.trx'
```

The focused C# whitespace check and both TypeScript compiler checks also
passed. The local TRX is in `tests/CIS.Core.IntegrationTests/TestResults`.

## Preparation and rollback

For an owner activated on the earlier Messaging gate, run the corrected
feature preparation to install the retention boundary before promoting the
corrected runtime. Leave producer bindings unchanged if no new finite work
is intended. Management deployments with an offline Messaging v3 store or
an active owner requiring expiry enforcement select
`DatabaseContracts:EnforceMessagingExpiry=true` consistently for preparation
and service startup.

The [implementer guide](../../modules/postgresql-preparation.md) describes the
compatible rollback configuration. The Services workflow packages its tested
Linux x64 Management compatibility runtime, compares its Core, Management and
provider assemblies with the test output, and retains the archive and checksum
as an Actions artifact. The archive records the tested checkout and PR head.
Preserve the updated gates, maintenance behavior and data on rollback.

The corrected Windows x64 Management folder publish was archived locally as
`cislib-management-rollback-win-x64.zip` with SHA-256
`1f5b3e43e7a8f35b33e33096dcb76dbefc2e78da345985bf3d231fdf668a8a99`.
The Core, Management, Npgsql and RabbitMQ assemblies matched the native test
files byte for byte. This build requires .NET and ASP.NET Core 10.0.12 and
contains Npgsql 10.0.4 and RabbitMQ.Client 7.2.2.

Historical Management application binary rollback and production promotion
capacity still require separate qualification. Dedicated credentials remain
part of the per-owner deployment boundary. The local Compose recipe retains
its single-listener replacement limit.

## Inline review of `63967ae0`

| Review finding | Disposition |
| --- | --- |
| [Messaging expiry setup](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622525) | The guide requires expiry preparation, expiry enforcement and independent maintenance before workers when an adopted v3 store may contain finite obligations. |
| [PostgreSQL readiness result](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622535) | The guide checks `Succeeded` before readiness and reports the failed step and detail. |
| [Private database inputs](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622582) | The deployment guide lists the runtime database file for both containers and the deployment-only credential file for preparation. |
| [Management recreation](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622597) | A successful gate recreates Management, so settings-only changes take effect. A failed gate preserves the running instance. |
| [Compose release selection](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622605) | The deployment guide selects the release image before Compose first interpolates it. |
| [Management marker SELECT](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622613) | The existing marker query already uses the runtime login in preparation and readiness. The regression proves that SELECT alone suffices and revoking it blocks both commands. |
| [Coordination omitted grant fields](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622623) | The verifier rejects added required fields with no usable omitted value and accepts compatible additions. |
| [Coordination metadata privilege](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622632) | The runtime privilege check explicitly requires authority metadata SELECT. |
| [Messaging expiry constraints](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622639) | The verifier checks the packaged PostgreSQL 18 expressions and enforces the required validation state. |
| [Messaging expiry guard triggers](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622643) | The verifier checks the full event, timing, row scope, handler and enabled state, including the unrestricted outbox UPDATE guard. |
| [Operations membership default](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622653) | Lifecycle verification requires a non-null membership count with an omitted-value default of zero. |
| [Operations lock order](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622662) | Fresh activation waits for the table barrier before taking the scope lock and takes the latter without waiting. The native case holds a write in one scope while the same transaction claims another. |
| [Coordination fixture settlement](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622666) | Test cleanup joins both outstanding tasks and preserves the original test failure. |
| [Historical actor failure](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622678) | The fixture retains both exceptions if the test body and historical actor fail. |
| [Portal fixture cleanup](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622688) | Cleanup retains both exceptions if database cleanup also fails. |
| [Portal connection loss](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622697) | The preparation CLI observes owned connection errors, joins owner work and disposes both stores before reporting. |
| [Portal database identity](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622708) | A transaction-scoped, database-local advisory lock proves that the two leased sessions share the same primary, independent of listener addresses. The regression rejects a separate PostgreSQL cluster with the same database name and OID. |
| [Portal account literals](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622718) | The verifier compares canonical definitions verbatim. The regression rejects the altered provider literal and accepts the packaged form. |
| [Portal standby readiness](https://github.com/andrewspiteri/CISLIB/pull/25#discussion_r4799622725) | Startup and status verify the authoritative primary on the same connection in the read-only validation transaction. |
| Messaging activation raced an uncommitted first write | An additive writer fence makes the first budget witness and owner activation participate in the same scoped transaction lock. Activation reads the witness after prior work settles. A waiting predecessor rechecks the owner policy before it may write. |
| Messaging activation retry required removed roles | An exact existing binding permits dropped predecessor roles and rechecks the retirement of each predecessor role that still exists. |

For schemas with an earlier expiry owner gate, rerun the corrected feature
preparation to install the writer fence. Use the corrected preparation binary
for future activations. Keep the expiry enforcement and maintenance settings
when rolling back to a compatible service artifact.
Use direct or session-affine database connections for Portal preparation,
because each login retains one leased session through the database identity
check and the post-commit runtime verification.

The settings-only rollout was exercised with six isolated Compose cases.
Four failed preparation outcomes preserved the running container. Successful
preparation promoted the candidate, and a settings-only repeat recreated the
service with the same image and Compose configuration and loaded the changed
mounted settings.

Separate Portal probes on PostgreSQL 18.7 and Node 24.15.0 verified preparation
with different PostgreSQL listener addresses and distinct logins on the same
primary. A streaming standby caught up to a newly committed session and exposed
the expected history to the runtime role. The same role passed Portal status on
the primary and received the authoritative-primary diagnostic on the standby.

## Final review of `d8c7e629`

| Merge finding | Correction and regression |
| --- | --- |
| The shared runner accepted database identity from the listener and catalog values | Preparation proves both leased sessions share a database using a bounded advisory-lock probe before acquiring schema ownership or changing data. After uncertain commit settlement, fresh queries use the runtime session that participated in that proof. The native regression rejects separate PostgreSQL clusters with the same database name and OID before writing history. |
| Readiness could admit read-only PostgreSQL connections | The shared runner checks writable defaults and recovery state. Portal makes the same checks inside read-only verification and before owner preparation. The native regressions use real read-only role defaults and verify normal readiness after restoring write access. |
| Operations and Coordination adoption could approve incompatible writes | Operations verifies the defaults consumed by journal claims and requires a recorded compatible fence for journal row security. Coordination checks the omitted grant defaults and rejects row security on its authority tables. Negative adoption cases require rejection before history is recorded. |
| Messaging could certify a drifted owner fence | Verification compares both stored owner routines to the packaged SQL and checks their definer, role access, and activation ledger posture. Native cases with an active owner verify ordinary-manifest readiness and then reject incompatible routine or ledger changes. |

Use the compatible rollback runtime and its required maintenance adapters.
Representative production promotion capacity, single-listener replacement,
and older Management binaries remain separate qualification work.
