---
title: PostgreSQL preparation for independently deployed applications
type: guide
status: draft
---

# PostgreSQL preparation for independently deployed applications

Register the database with the application's existing ADO.NET transaction owner.
Select the owned module schemas from the same configuration. Build the preparation
plan from the release being deployed and supply the deployment and runtime data
sources for that database. The module recipes supply the SQL, order, structural
checks and read/write contracts.

```csharp
using CIS.Coordination.PostgreSql;
using CIS.Messaging.PostgreSql;
using CIS.Operations.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Transactions;
using CIS.Transactions.Hosting;

services.AddCisAdoNetDatabase("application", _ => runtimeSource, new()
{
    SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
});
var target = new PostgreSqlMigrationPlan(releaseId,
[
    PostgreSqlOperationSchema.GetMigrationModule("app_journal"),
    PostgreSqlMessagingSchema.GetMigrationModule("app_messages"),
    PostgreSqlCoordinationSchema.GetMigrationModule(authorityId, "app_coordination")
]);
```

In the deployment command, invoke
`await target.PrepareAsync(deploymentSource, runtimeSource, cancellationToken)`.
Publish the result as structured output and exit nonzero unless
`result.Succeeded`. The deployment workflow submits the new process or updates
the release only after that invocation succeeds. Use the same command against
an isolated developer database.

At ordinary startup, call `await target.ValidateAsync(runtimeSource, cancellationToken)`
and admit readiness only if the result's `Succeeded` property is true. On failure,
report `Step` and `Detail` from the result and fail startup. Pass the application
database to the existing Operations, Messaging and Coordination registrations.
Select `UsePreparedSchema = true`
for the Operations journal and `UsePreparedContract = true` for the Messaging
store. For diagnosis, call `InspectAsync(deploymentSource, cancellationToken)`
and examine the pending IDs, provenance, failed step and result. Both logins
must default to writable transactions on the same PostgreSQL primary.
Preparation proves that its two leased sessions share a database with a
database-local advisory lock. They may connect through different listeners.
Use direct or session-mode pooling with driver multiplexing disabled and
pool reset on return. Both connections retain their sessions through
preparation and runtime verification.

Management uses `--migrate`, `--migration-status` and `--validate-schema`.
The local Compose rollout uses `deployment/deploy.local.sh` to run a fresh
preparation container before submitting the new service. Management uses the
prepared Operations adapter for v1 and v2. Select
`DatabaseContracts:EnforceMessagingExpiry=true` when its Messaging dependency
requires retained expiry enforcement, including a recognized offline v3 store.
Use the same setting during preparation and startup. Management uses that
setting for publication and bounded maintenance while keeping its producer
bindings ordinary. The independent
portal uses `npm run migrate --workspace @cislib/management-portal` and
`npm run migrate --workspace @cislib/management-portal -- --status`.
Its local deployment command is `npm run deploy:local --workspace @cislib/management-portal`.

## What preparation verifies

| Module | Supported initial state | Runtime contract |
| --- | --- | --- |
| Operations | Empty, recognized journal v1, recognized offline lifecycle v2 | `operation-journal.1` |
| Messaging | Empty, recognized ordinary v2, recognized offline expiry v3 | `messaging.v2` |
| Coordination | Empty, or recognized v1 with the configured authority UUID and allocator | `coordination.fencing-v1` |
| Management | Empty, or recognized v1–v11 with the required authority and catalog identities | `management-authority-v1` with ordinary Operations and Messaging dependencies |
| Portal | Empty or the verified v1 session protocol, with the packaged optional metadata extension | `portal.sessions.v1` |

Each schema records immutable completed steps and truthful adoption provenance.
An earlier compatible manifest can accept later checksummed history from the
same contract. Consumers retain their required structure and access checks.
Preparation holds a PostgreSQL session advisory lock over the selected schema
until its work settles. DDL lock waits, statement execution, backfill batch
duration, row count and invocation batch count are separately bounded. Use a
deployment deadline and current service limits to choose values for each release.

## Activation and rollback

Operations lifecycle is selected by database/schema, application, environment
and resolved scope. Its scope-specific preparation backfills only the rows
needed for that activation. Messaging finite delivery is selected by
database/schema and stored application/environment, across routes and aliases.
Follow the separate module recipes to deploy compatible readers, writers and
workers, retire the affected old logins, and then request activation with the
actual compatible runtime login. Use dedicated runtime credentials. Owner-bound
PostgreSQL policies enforce the activated access boundary. A PostgreSQL owner,
superuser or bypass role cannot serve as an application runtime login.
Use a simple PostgreSQL identifier for the Messaging runtime role selected
by deployment.

For application rollback retain the migration-capable `CIS.Core.dll` with
the application, using .NET 10 and the same compatible PostgreSQL provider.
Roll back application behavior while retaining the Operations prepared adapter,
Messaging deadline enforcement and any required background workers. Remove
registration that creates new protections or finite expiry obligations as
appropriate. The [Operations](operations/postgresql.md) and
[Messaging](messaging/delivery-expiry.md) guides describe the retained paths.
Keep the compatible schema, history, activation records and committed data.

The successful GitHub Services job retains
`cislib-management-rollback-linux-x64` for seven days on same-repository pull
requests and manual runs. Download the archive and checksum from that run.
`BUILD-PROVENANCE.txt` identifies both the source head and the tested checkout.
The job compares packaged Core, Management and provider assemblies with the
ones it tested before uploading the artifact. The application requires .NET and
ASP.NET Core 10.0.12.

Rerun the same deployment preparation after a bounded failure or an unresolved
result. It checks recorded work and actual state before resuming. Each
transactional success is recorded with its change. Batches preserve committed
row progress. A concurrent index is inspected for its definition and validity;
an invalid matching index can be recreated by the owning step. If durable
verification cannot establish success, keep the current service running and
hold the new release. Preserve the named lock, SQLSTATE or failed verification
in the deployment log for diagnosis.
