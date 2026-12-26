---
title: PostgreSQL durable operation journal
type: document
status: draft
cis:
  stable_id: cislib.document.modules.operations.postgresql
---

# PostgreSQL journal

`PostgreSqlOperationJournal` in `CIS.Operations.PostgreSql` is the production
`IOperationJournal` adapter in Core. It uses BCL ADO.NET through the original
RM-02 context; Core acquires no Npgsql dependency. Applications select and own
their native `DbDataSource`, credentials, server and transaction completion.
The reference native tests use the existing private Npgsql10.0.4 dependency.

Create the adapter and register it in the application's existing service
collection alongside its operation definitions and established authorization:

```csharp
services.AddCisAdoNetDatabase("Ledger", _ => applicationDataSource,
    new AdoNetDatabaseOptions
    {
        DefaultIsolation = TransactionIsolation.ReadCommitted,
        SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
    });
services.AddSingleton<IOperationJournal>(new PostgreSqlOperationJournal(
    new PostgreSqlOperationOptions
    {
        Schema = "cis_operations",
        CommandTimeoutSeconds = 15
    }));
services.AddCisOperations();
// AddCisOperation captures the application-specific normalizer, result codec,
// trusted scope resolver and explicit capability requirements.
```

The compiling [fixture composition](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresOperationFixture.cs)
uses these actual public contracts. The same explicit schema can be installed in
each selected application database. The adapter uses the supplied context's
actual connection and transaction; it does not select another database, own the
source or add a mapping/connection framework. Schema identifiers are copied,
ASCII letter/underscore led, at most63 characters, and quoted. Commands use
parameters for every identity, fingerprint and result value.

## Explicit installation and ownership

The package contains `contentFiles/any/any/CIS.Operations/PostgreSql/install-v1.sql`
and embeds the same versioned SQL. Obtain the complete script for one validated
schema with `PostgreSqlOperationSchema.GetInstallationSql("cis_operations")`.
Execute it deliberately using application-controlled deployment credentials.
No registration, adapter constructor, Execute or GetResult performs installation
or migration. The adapter checks the installed schema version as part of the guarded write
or before the operation when the physical layout and activation must be resolved.

This is a **one-time installer**. It creates its two owned tables with ordinary
`CREATE TABLE`, so existing or partially installed owned tables cause a native
error. It never accepts an existing unlogged/malformed table solely because a
version value says1. Inspect and repair or migrate such a deployment explicitly;
there is no automatic schema auditor or repair lifecycle. An application can run
the script inside its own deployment transaction. The script contains no SQL
transaction control or session mutation.

The installer requires PostgreSQL18 or later, UTF8 server encoding and a block
size of at least8192 bytes. PostgreSQL18 is the selected native qualification
target; later versions are not qualified by that check alone. The two ordinary
logged tables are schema metadata and the operation journal. Business and
outgoing tables belong to the application. Runtime access requires the relevant
SELECT/INSERT/UPDATE permissions; deployment credentials need schema/table DDL.
No provider-specific migration package or elevated application connection is
selected by CISLIB.

The journal's nondeferrable primary key contains all five exact identity columns:
application, environment, trusted scope, operation name and opaque key. Built-in
deterministic `C` collation preserves ordinal case-sensitive equality. Existing
255-scalar application/environment limits allow1020 UTF8 bytes each; scope256,
operation64 and key128 give a2488-byte maximum data tuple. This full identity
uniqueness does not rely on a hash, instance, version, trace or credential value.

## Prepare a release with the migration plan

Register `PostgreSqlOperationSchema.GetMigrationModule(schema)` in the release's
`PostgreSqlMigrationPlan`. Select `requireFeature: true` to prepare lifecycle
infrastructure while compatible instances serve ordinary traffic. Configure
their `PostgreSqlOperationJournal` with `UsePreparedSchema = true`. Preparation
runs with deployment credentials, verifies the runtime login's grants and writes
its history. `ValidateAsync(runtime)` checks startup readiness. `InspectAsync`
reports completed and pending migrations without applying changes.

On an installed v1 journal the online path keeps v1's marker and reads original
records in ordinary mode until their owner activates lifecycle behavior. New
inserts get a stable incarnation from the database. Existing incarnations are
populated in resumable batches of the selected application, environment and
resolved scope. Other scopes can retain null incarnations. The plan also adopts
verified v2 installations and leaves their existing protection semantics in use.

To activate a scope, use `PostgreSqlOperationLifecycleActivation` with its exact
server application, environment, resolver output, compatible login and retired
logins. Include every process able to execute, read, recover or maintain its
operations, including externally scheduled retention workers.

1. Use dedicated PostgreSQL logins and keep their secrets scoped to the deployments
   they serve. If old deployments for different owners share one login, move
   unaffected owners to their own logins first. Roll compatible instances onto a
   separate dedicated runtime login with schema usage and the module grants.
2. Stop old admissions, revoke the retired logins' schema usage, and disable
   their PostgreSQL `LOGIN`. Settle their existing transactions and close their
   connection pools. An idle connection or unresolved prepared transaction still
   blocks activation. The migration plan verifies these facts, including the
   absence of login membership and bypass privileges.
3. Prepare the owner-activation target. It finishes the bounded incarnation work
   for that scope and activates under a transaction-scoped owner lock. The journal's
   row policy requires the compatible login and a transaction marker supplied by
   the prepared adapter. A compatible operation or maintenance transaction that
   selected ordinary behavior must settle before activation can acquire the lock.

For a verified empty scope with no prior deployment, supply an empty retired
login list. Preparation checks for existing operations and protection headers
while holding the scope barrier and a bounded journal lock. Repeat preparation
of an already activated scope checks the compatible login and existing
protections. An obsolete login may be removed after activation completes.

Keep rollout and rollback artifacts on the prepared adapter after the first
protection. Disabling creation in `OperationProtectionKindOptions` retains the
same authoritative reads, maintenance, release and recovery behavior. Continue
using the same compatible login. The routine rollback keeps migration history,
new columns, incarnation identities and protection records. Readiness verifies
the installed gate and protection structures even when the target declares only
the base journal. Retry unsuccessful
or uncertain preparation with the same plan. It reconciles previously committed
work and verifies concurrent indexes before completing.

Runtime roles require data privileges only. Keep role administration, schema
ownership, trigger and policy management, and `TRUNCATE` with deployment
administration. A process using the compatible login is part of the trusted data
owner. Allocate it only to supported artifacts.

## Explicit offline lifecycle installer

The existing installation API and default journal settings select schema v1.
For a new lifecycle-aware database, run
`PostgreSqlOperationSchema.GetLifecycleInstallationSql(schema)` in the
application's deployment transaction. To upgrade a journal that already uses
v1, run `GetLifecycleMigrationSql(schema)` with the same deployment credentials.
Core ships the v1 installer and the v2 migration under
`contentFiles/any/any/CIS.Operations/PostgreSql` and embeds the same resources.

For an existing deployment, complete the following cutover before enabling
protection creation.

1. Check retained result readers, fingerprint comparators and size limits.
   Prepare upgraded binaries capable of v1 with lifecycle creation disabled.
2. Stop admission and drain every old Execute, lookup and retention owner,
   including external adapters. A transaction that already passed the old
   version check must finish before activation.
3. Run the explicit versioned migration. It backfills immutable incarnations
   and zero memberships while preserving the original fingerprint, result and
   exact deadlines. A migrated row keeps legacy provenance. The migration
   activates the new version after validation.
4. Start protection-aware journal access with `SchemaVersion` set to
   `PostgreSqlOperationSchema.LifecycleVersion`. Verify access on v2 before
   accepting new protections.

The new schema holds an operation incarnation, membership count and available
base policy data alongside the original journal evidence. Two ordinary logged
tables store protection headers and immutable memberships. Retained operation
rows keep their memberships through normal retention maintenance. Whole-row
operation deletion removes its memberships and preserves terminal headers.
Keep privileges for DDL with deployment credentials and grant the application
only the access required for its selected read, write or maintenance operations.

Schema v2 lookup and replay lock the operation row and then copy the original
result, required membership facts and effective horizons in a fresh statement.
Maintenance reevaluates effective eligibility after locking a candidate.
Disabling creation or cleanup still leaves v2 semantics active for previously
written guarantees. Old readers are fenced by the installed version once the
drain and activation are complete. A downgrade requires a separate migration
contract that proves every existing guarantee. Use a compatible
protection-aware binary when rolling back application behavior.

See [lifecycle-aware retention](lifecycle-retention.md) for the application
participation sequence and release anchoring.

## Choosing the write path

Existing handlers retain explicit native participation. Claim and finalization
gate the selected offline version in the write itself. Online preparation first
takes the shared transaction lock, then resolves the current layout and scope.
Only the same owner and exact claim may reuse a held fence. A new owner checks
again. Finalization takes its clock sample inside the write. For a single authorized
initial creation on a fresh claim, one PostgreSQL statement inserts the header,
checks the owner's finalized journal and attaches the first member. The journal
update depends on the inserted header. The membership uses the returned
protection and generation IDs. The provider checks the returned header against
the full requested identity, resource, generation, allowlist and policy. It
also verifies the exact original result, database clock and retention tail
before reporting staged work. Only the transaction owner can commit it.

A competing creation that inserts nothing cannot advance the journal count.
The provider locks the winning header with a separate `FOR UPDATE` on a fresh
ReadCommitted snapshot before checking and attaching. An inserted header with
no attached row fails the operation. Existing, inherited, closing and
multi-header changes keep their independent locks and observations.

A lifecycle-capable journal renders its two initial binding statements at
construction from its own immutable settings. It resolves serializer metadata
for the allowlist, header and member evidence when reflection is available.
No database is contacted. Every parameter, identity, authorization, clock and
version check still belongs to the individual request. Only the exact empty JSON
array skips membership decoding and it must still agree with the stored count.

For a bounded conditional participant, follow the [atomic v1 guide](../../changes/CIS-0034/integration.md).
The deployment installs a separate invoker function after the normal schema
checks. Existing deployments need no additional routine for handler execution.
See the [native verification record](../../changes/CIS-0034/verification.md) for
the observed command counts, role boundaries and outstanding qualification.

## Native sequencing and completion

PostgreSQL v1 execution and lookup use ReadCommitted. The coordinator and adapter
reject RepeatableRead/Serializable before claim or handler effects, without
downgrading the selected owner. This is an explicit supported isolation boundary.

`INSERT ... ON CONFLICT DO NOTHING RETURNING` establishes the sole winner.
On conflict, a separate SELECT obtains a new statement snapshot, because the
INSERT's snapshot need not contain the winning row. If concurrent permitted
maintenance removed that row before the SELECT, the adapter returns bounded
`MissingAfterConflict`; the coordinator returns Contended without invoking a
handler or looping. A same-native-transaction claim is never reported as a
committed prior row. PostgreSQL's statement behavior is described in its
[ReadCommitted contract](https://www.postgresql.org/docs/18/transaction-iso.html)
and [INSERT documentation](https://www.postgresql.org/docs/18/sql-insert.html).

Only an acquired claim reaches application work. The handler runs outside the
journal callback, using the original explicit context. A separate callback
conditionally finalizes exactly one incomplete row with the original full
identity/fingerprint and native `xid8` transaction identity. A fresh transaction
cannot finalize an unexpectedly committed incomplete row. Such a row retains
protection and produces safe unavailable/incompatible outcomes. It is never an
invitation to execute the business handler again.

Finalization records database preparation time and immutable optional expiry
timestamps. These are not observed commit timestamps. Indefinite result and
duplicate retention remain the defaults. Positive finite durations round up to
PostgreSQL's microsecond precision, so a positive sub-microsecond policy cannot
silently become zero retention. Logical result expiry is independent of any
later explicit maintenance.

Prepared means staged inside the caller's transaction. The application awaits
all Execute work before requesting owner commit or disposal, then examines the
actual RM-02 completion. Rollback or unfinished disposal removes the claim,
business and outgoing effects together. Replayed returns the original committed
encoded result without another handler. GetResult uses and settles a fresh
authoritative read owner; a read owner's NotCommitted describes that read scope.
It does not revoke the known original committed result. See the
[Core ownership guide](core.md).

Command timeout defaults to15 seconds and can be configured only from1 to300.
The supplied cancellation token and real native settlement still apply; this is
a cooperative timeout, not forced termination. Production SQL does not set
`lock_timeout`, alter isolation or issue transaction-control statements.
Only claim-INSERT SQLSTATE55P03 maps to Contended;40001/40P01 map to RetryRequired.
These errors first escape `UseAdoNetAsync`, allowing RM-02 to poison the owner.
Later55P03 and unexpected errors retain their original provider exception.
Every retry uses a fresh explicit owner; no statement, handler or commit is
automatically replayed. See [PostgreSQL error codes](https://www.postgresql.org/docs/18/errcodes-appendix.html).

With the v2 journal, Execute applies the same mapping at its subsequent
conflict-read row lock. Standalone authorized lookup and inspection wait for
the exact row and report their own native outcomes. SKIP LOCKED remains an
explicit maintenance behavior.

## Focused native consumer

[PostgresOperationTests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresOperationTests.cs)
uses one fresh GUID schema and client owner per case on the integration run's
automatically provisioned Testcontainers PostgreSQL18 service. A typed owner
supplies its generated endpoint and credentials directly; no manual connection
file, ambient DSN or existing database is selected. Missing Docker, image or
authenticated readiness fails a selected native case. See the
[canonical testing commands](../../../implementations/csharp/tests/README.md).

The source validates private loopback, explicit database/user/password, no
passfile, pool0..6, native timeouts15/30/2000, Enlist=false and reset-on-close.
Disabled SSL/GSS applies only to that private fixture. The fixture checks server
major version and fsync/synchronous_commit/full_page_writes, and exactly four
ordinary logged tables. Cases remain serialized and bounded to the approved
row/payload/lease profile. Every pending native task is joined before owned
schemas and sources are released.

Competing sessions are observed through `pg_blocking_pids` before winner release,
cancellation or timeout settlement. Polling delay only spaces observation.
Fixture-only `SET LOCAL lock_timeout` selects an actual55P03 case; it is absent
from production adapter SQL. A tiny trigger emits55P03 at terminal write to prove
that later failures propagate rather than masquerade as claim contention.
The maximum2488-byte identity case uses varied supplementary Unicode and forces
PLAIN table storage, confirming actual uncompressed values fit the unique index.

One ordinary end-to-end case writes a bounded `RM03_WORKLOAD` JSON line to its
test output with actual row/payload sizes, committed row shape, concurrency,
elapsed observation, server/OS and executed Core hash. It is a focused workload
observation, separate from installer/component checks and no benchmark campaign.
Actual executed lanes and results belong in the
[current verification record](../../changes/CIS-0021/verification.md); the
[original RM-03 record](../../changes/CIS-0018/verification.md) remains historical. Authored source
alone proves no atomicity, contention, recovery, package or release result.

Explicit privileged maintenance and uncertain-commit recovery have their own
WORK-004 acceptance. This journal work does not select a scheduler, background
worker, retry queue, public Pending lifecycle or outgoing-delivery module.

The dedicated clean restart case preserves the same owned container and volume,
then reconstructs a data source, provider and journal over the retained schema.
It independently recovers and replays the original committed result without a
second business effect and verifies unfinished work left no committed rows. It
is clean restart evidence, not power-loss or storage-hardware qualification.
