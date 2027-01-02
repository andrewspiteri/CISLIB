---
title: "PostgreSQL inbox and outbox"
type: document
status: draft
cis:
  stable_id: cislib.document.modules.messaging.postgresql
---

# PostgreSQL inbox and outbox

`PostgreSqlMessagingStore` implements the existing `IMessagingStore` in Core with
BCL ADO.NET. Applications select and own their `DbDataSource` and native provider;
Core acquires neither Npgsql nor RabbitMQ.Client. The initial qualified target is
PostgreSQL 18, UTF8, with block size at least 8192 bytes and normal durability.
The store performs no broker operation, handler invocation or owner completion.

## Explicit setup

Register the independent Messaging store with the release's PostgreSQL plan.
Preparation uses the deployment login and verifies the declared runtime login
against the same database. A release rolls out only after successful preparation.

```csharp
var plan = new PostgreSqlMigrationPlan(targetRelease,
    [PostgreSqlMessagingSchema.GetMigrationModule("cis_messaging")]);
PostgreSqlMigrationResult prepared = await plan.PrepareAsync(deploymentSource, runtimeSource, cancellationToken);
```

The `CIS.Persistence.PostgreSql` plan installs a fresh store or adopts a recognized
existing one and records the actual result. For diagnosis use
`InspectAsync(deploymentSource, cancellationToken)`. Before starting workers, check
that `ValidateAsync(runtimeSource, cancellationToken)` returns `Succeeded`.

The ordinary Messaging contract accepts recognized v2 and adopted offline v3
physical layouts. Preparing optional [delivery expiry](delivery-expiry.md) uses
`GetMigrationModule(schema, requireFeature: true)`. If an adopted offline v3 store
may contain finite obligations, prepare and validate with that expiry requirement,
set `EnforceDeliveryExpiry = true`, and arrange independent expiry-aware maintenance
before starting the workers. This lets maintenance settle pending and released
deliveries whose deadlines have passed. The older explicit
`InstallAsync`, `InstallDeliveryExpiryAsync` and `MigrateDeliveryExpiryAsync`
transaction-participant APIs and their original scripts remain available for the
historical install and drained upgrade procedures. The portable envelope version
remains **1**.

During online preparation, the expansion and retention policy steps need locks
on several live tables. Each step requests its full set with `NOWAIT` before
running its original SQL. On contention PostgreSQL releases the partial set
and waits up to 5 ms before the next attempt. This lets a publisher or
retention transaction finish even if it uses the tables in the opposite order.
The plan's lock timeout bounds acquisition. A timeout returns `Blocked` without
recording the step. Resume preparation when the blocker clears. The plan
keeps the existing step checksums and runs the DDL once after admission.

Registration remains passive:

```csharp
var history = new MessageRetentionPolicy(); // indefinite by default
services.AddCisAdoNetDatabase("Messaging", _ => applicationOwnedDataSource,
    new AdoNetDatabaseOptions
    {
        DefaultIsolation = TransactionIsolation.ReadCommitted,
        SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
    });
services.AddCisMessageStore(new MessageStoreDefinition("Messaging", "Messaging"));
services.AddSingleton<IMessagingStore>(new PostgreSqlMessagingStore(
    new PostgreSqlMessagingOptions
    {
        Schema = "cis_messaging",
        UsePreparedContract = true,
        CommandTimeoutSeconds = 15,
        Retention = history
    }));
```

The deployment prepares the store before starting delivery workers. Store
construction, definition registration and the first publish/consume perform no
schema writes. Native work checks the selected contract against the installed layout.
Identifiers are quoted after strict ASCII validation, values use parameters,
and each command has a captured cooperative timeout of 1–300 seconds. Unsupported
isolation is rejected before native work; it is never downgraded.

## Original transaction and immutable bytes

Pass the original `ILocalTransactionContext` to staging, inbox arbitration,
application stores, Operations and reply/outgoing staging. Await each native
callback sequentially; handlers and broker waits run outside those callbacks.
Only the owner commits/disposes. An outgoing receipt is uncommitted staging.
Store staging failures, including pre-SQL validation and finite capacity failure,
poison that owner while preserving the original fault.

The five base tables are schema metadata, owner storage mode, outbox,
processing and separate rejections. They are ordinary logged tables. The inbox
primary key is the exact C-collation application/environment/subscription/UUID.
Insertion uses a nondeferrable database unique constraint. A conflicting insert
is followed by a new statement snapshot and row lock before business work.
Digest, original evidence and operation scope/resource comparisons occur under
that lock. Unknown commit never proves rollback; reacquisition arbitrates against
any earlier transaction that can still commit.

On a first application delivery, the insert checks the installed schema
version and the owner's immutable storage limit in the same statement.
A mismatch prevents insertion. If the owner has no budget record yet, the
store initializes it and repeats both checks in a fresh statement, including
when another transaction won the initialization race. Only a successful
insert consumes the corresponding storage capacity.

### Prepared plans for receipt completion

A connection can first prepare the conditional receipt update while the
processing table occupies a single page. A sequential scan is reasonable then.
Reusing that plan after thousands of other receipts arrive can make the same
update read almost every heap page.

[PostgreSQL receipt handling](../../../implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.Processing.cs)
supports two command texts for this one update. The constructor leaves the
size check disabled. To opt in, check an open runtime connection before
starting workers or accepting receipt transactions. For example, at startup

```csharp
await using var receiver = await source.OpenConnectionAsync(token);
bool usingSeparatePlans = await store.ConfigureReceiptPlansAsync(receiver, token);
```

Use one store instance per database, schema and runtime role. Check the
receiver login, including its effective role, on the same connection profile
as every participant. The preflight makes one catalogue query, grants
nothing and leaves connection ownership with the caller. A false result
means the caller can continue with ordinary receipt processing. No receipt
statement in this mode refers to the size function. Missing required data
permissions still prevent unauthorized processing. Setup errors propagate
and clear a prior selection. A store that has never been configured uses
the same no-hint behavior.

In the enabled mode, a successful insert or retry acquisition observes the
size of the processing heap in its existing SQL call.
At or above 128 KiB, the store adds a fixed table alias to the update. A driver
that keys its statement cache by text can prepare a new plan for the larger
table. Both texts use the same parameters, conditions and return contract.
For example, one Npgsql session can keep its original plan for a new store
and prepare a second one after the processing heap has grown to 16 ordinary
8 KiB pages.

The observation is a weak association with the exact participant in this
store instance. It cannot keep the owner alive. No database handle, receipt
key or financial result is retained. A fresh owner without a growth observation
uses the original text. Multiple claims on one participant keep the larger
plan once observed. A missing or stale observation can affect planning only.
Every completion still requires the installed schema, exact receipt key,
Ready state, claiming transaction, expected version, ordinal, generation,
operation binding and any required staged reply. A failed conditional update
returns false. There is no second attempt with weaker predicates.

No schema upgrade, index, refresh, extra SQL round trip per receipt or change
to transaction isolation is required. The startup check requires the existing
table SELECT permission and EXECUTE on `pg_catalog.pg_relation_size(regclass)`
to enable this option. Drain entered work and rerun the check on all store
instances before resuming after a grant, role, database or pool change.
This includes an existing pool with prepared commands. Permission changes
during live work can still abort a transaction. Preserve the error, roll back
and follow ordinary redelivery and recovery. Do not retry the command in
an aborted transaction. The preflight never elevates privileges.
The size is the main heap in bytes, excluding indexes and TOAST. The switch
is a planning heuristic. It cannot force an index, limit the number of retained
receipts or replace ordinary PostgreSQL maintenance.

### Lock order for finite storage

A fresh inbox claim charges the local storage budget before invoking the handler.
A command that updates the same business rows and stages an outgoing message
must take those locks in the same order. For example, Management calls
`PostgreSqlMessagingStore.LockLocalStorageBudgetAsync` after obtaining a fresh
operation claim and before locking its configuration catalogue. This prevents
audit ingestion and rule deployment from each waiting for the other's row.
Fresh Management commands sharing the same application and environment
can therefore wait earlier and hold the budget for longer. Replays do not
acquire this extra lock.

Use the original ReadCommitted participant throughout. The early lock charges
zero bytes and does not guarantee capacity. Staging still checks the exact
envelope size under the lock. Commit or rollback releases the lock, and a
rolled-back first use leaves no budget record. Unlimited storage has no early
lock.

### Processing claims and redelivery

PostgreSQL returns the inserted row to its
owning transaction. The store checks the claim identity and decodes that row
with the same decoder used for a redelivery. For example, if two consumers
race to insert the same key, only the winner can use the returned row. The
other must still read and lock the winner in a fresh statement. Completion
checks the installed schema version within the guarded update. A missing or
unsupported version throws, and a stale claim cannot complete. The subscriber
must still verify completion and commit before acknowledging delivery.
See the [claim and completion tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageClaimReturnTests.cs).

Each immutable envelope is stored as exact bytes with SHA-256 and length. The
outbox and inbox may each retain their own physical envelope cell. Metadata
reservation returns no body. The publisher must admit encoded byte capacity
before calling `ReadReservedMessageAsync`; native materialization plus strict
decoding can temporarily own two envelope-sized arrays. Normal runtime staging
and optional adapter copies need their own admitted overlap. Native provider
buffers and PostgreSQL storage overhead are separate from this encoded budget.

## Reserve, publish and settle

`ReserveAsync` selects at most 32 eligible/expired records with `FOR UPDATE SKIP
LOCKED`, using database time, an owner UUID and increasing fencing version.
Commit this short reservation transaction before publication. Read one body with
the matching unexpired fence, settle the actual broker invocation outside SQL,
then call `RecordPublicationAsync` in a new short owner and inspect its completion.

Confirmed becomes Published. Unknown remains recoverable Pending with identical
MessageId/bytes; it cannot be classified as permanent routing evidence. Transient
backoff is separate from scheduled handler ordinals. Permanent configuration or
unroutability becomes retained Blocked with a safe code. Conditional updates reject
stale or expired ownership. They cannot prevent a delayed old sender transmitting;
receiver idempotency protects committed effects when that occurs.

`ReplyDestinationExpired` is the narrow exception for a provider-classified obsolete
reply endpoint. It requires an actual Reply row, records a fixed named retired
disposition and remains inspectable as `outbox.reply_destination_expired`; it is
not Published or business failure. Known retired replies are excluded from pending
responsibility observations. Their payload follows captured finite history policy,
or remains indefinitely by default. Ordinary Blocked work stays unresolved. This
exception never expires commands, retries, processing evidence or Operations results.

Publication facts supplied directly in SQL-store tests are scripted broker-port
outcomes. They do not prove native RabbitMQ confirmation or routing.

## Processing, retries and quarantine

`ClaimProcessingAsync` acquires the canonical identity. `CompleteProcessingAsync`
requires its expected version/ordinal/generation and the same native claim
transaction. A linked reply must exist under the same processing key. All of this
is staged until actual owner commit. A committed unfinished Ready row is corrupt,
not permission to execute. Handled suppresses effects even after payload cleanup.

After actual failed-unit rollback, `SecureDispositionAsync` uses a fresh owner.
The initial failed claim may have disappeared. A failed retry instead restores
its previously committed RetryScheduled state: the current ordinal and handoff
must still match. The store preserves concurrent Handled or later secured winners
and atomically inserts exactly one targeted retry/terminal row. The database unique
handoff index includes logical receiver, purpose, generation and ordinal.

Internal retry/redrive metadata must match its retained outgoing record, original
digest/provenance, generation and operation binding. Stored producer evidence is
audit data, not delegated authority. The dispatcher must first authorize the
current retry service and validate the actual same resolved operation resource.

`RecordRejectionAsync` writes a different rejection UUID plus its quarantine
outbox record. It never inserts, locks or alters the canonical processing identity.
`TargetSubscription` is separate metadata, so rejection can target the affected
consumer without inventing a canonical processing key. Untrusted or conflicting
messages cannot poison legitimate processing. A well-formed Reply received on an
ordinary route can be retained unchanged as Rejection quarantine data. Its wire
correlation fields remain inside the immutable envelope; the outbox's business
reply link and anchor columns remain absent, and publication targets only the
configured quarantine subscription. Malformed/oversize bytes use the
provider's verified safe native quarantine path instead of this bounded envelope
store. Failed/unknown responsibility settlement never licenses source acknowledgement.

## Explicit administration and retention

Infrastructure ports contain no implicit authorization grant. The application
administration service must perform current capability checks before calls or
count disclosure. `InspectAsync` returns at most 256 safe metadata records with
UUID pagination, excluding payload, provenance and operation keys/scopes. A route
filter selects outgoing rows; a processing-key filter selects associated records.
`ObserveAsync` reads at most 256 plus one overflow witness. Incomplete counts are
null, not zero. Scrapes consume the later retained observation, never execute SQL.

`RedriveAsync` accepts only retained Terminal work at an inspected version. It
checks both captured and current supported horizons, retains original identity
and bytes, increments the explicit audited generation and secures a new targeted
outbox row. Null horizon means indefinite while protection and payload remain.
Successful/active work is never reopened; missing payload or an ended horizon is
an explicit result. The application must authorize/audit the operator separately.

Retention/horizons are copied for new rows. Payload expiry and protection/terminal
eligibility use database time; later configuration does not shorten those saved
facts. `MaintainAsync` requires the exact selected policy and changes at most 256
rows in one caller-owned transaction, returning candidate counts only. Confirmation
comes from that owner's known Committed completion. It can clear eligible published
payloads, leave digest/identity tombstones, and delete eligible complete protection
or resolved terminal/rejection records after the supported horizons. Actual whole
processing-row deletion ends its duplicate guarantee. Pending, Reserved, Blocked,
scheduled and dependent provenance/reply responsibility is retained. Operations
records and Operations maintenance are never touched. No schedule is selected.

`MaximumRetainedEnvelopeBytes` optionally provides transactional envelope admission
per owner application/environment. Select it before first use. Finite mode locks
one accounting row within the participating transaction, so it serializes finite
quota writers; no preflight count races concurrent staging. Every retained envelope
cell is counted once, including distinct inbox/outbox copies. Rollback restores
capacity; cleanup releases capacity only with its own actual commit. Null mode is
indefinite and avoids that update lock. The persisted mode cannot silently change
over unaccounted history: use an explicit offline deployment migration or new
schema. This envelope quota excludes metadata, indexes, WAL and engine overhead;
applications still own physical database headroom monitoring. Never delete accepted
responsibility to satisfy a quota. Capacity failure is `MessageStorageCapacityException`,
which the client maps to explicit overload after settling the poisoned owner.

For outgoing work the same command gates the live version and expiry marker,
checks the owner's mode, admits the debit and stages the row. A finite owner
uses a conditional update and an unlimited owner matches a null limit with no
debit. No matching debit means no inserted envelope. A miss is classified in
that statement's snapshot. Only an absent mode triggers initialization.
After first-use arbitration a fresh statement rechecks the guard and the
winner's limit. A disappeared guard, absent winner or mismatched mode aborts
the owner. No process cache can carry a rolled-back initialization into the
next transaction. See the [budget tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageStorageBudgetTests.cs).

The [optional v1 Operations participant](../../changes/CIS-0034/integration.md)
uses this store's route, admission, envelope and lifetime binding for a single
event. The existing publisher consumes its committed row. Required reply
anchors and additional outgoing or Audit records use their existing paths.

The [SQL fixture/tests](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageStoreTests.cs)
reuse ordinary MSTest, existing test-only Npgsql and the existing narrow real-commit
then failure seam. A simulated acknowledgement loss is not a real network fault.
Store proof is distinct from subsequent actual broker/host/RPC acceptance; see
[CIS-0019 verification](../../changes/CIS-0019/verification.md) for actual results.

Current integration tests obtain a typed, automatically owned Testcontainers
PostgreSQL service and keep a separate schema, data source and client lease per
case. The pinned image uses normal durability, checked through authenticated SQL;
module defaults that disable durability are explicitly replaced. No manual
connection file or ambient database selection is required. Selected Docker/image/
readiness failures fail the native test. Client and child ownership must settle
before schemas, data sources and the run's containers/volumes are released. The
parent exports short-lived private connection descriptors only for its owned RPC
children. See the [canonical testing guide](../../../implementations/csharp/tests/README.md)
and [current verification](../../changes/CIS-0021/verification.md). Historical
results retain their original provisioning and platform boundaries.

## Atomic reply references

A Reply outgoing row has exactly one canonical processing or separate rejection
anchor. Native `staged_xid` and original-message metadata preserve the original
owner and correlation without decoding reply payloads inside SQL. Canonical
reply staging requires this transaction's Ready claim or freshly secured Terminal
transition, with matching ordinal and generation. Rejection-linked staging
requires a rejection created by the same transaction, same receiver identity,
original request and configured route. A later unrelated transaction cannot
retarget either anchor.

Successful Handled processing continues to use `CompleteProcessingAsync` with
its freshly staged reply. A newly secured Terminal or rejection uses
`AttachReplyAsync` before the same owner commits. Terminal attachment checks
version, ordinal, generation, empty reply reference and current native claim;
rejection attachment checks its current creator transaction. Attachment returning
false is not secured responsibility: the coordinator rolls back the whole unit
and leaves the source unacknowledged. Terminal/quarantine/reply changes therefore
commit together. Duplicate completed requests retain their original reply
reference and do not invoke another handler or select a new destination.

Denied replies never manufacture canonical processing. The dispatcher must first
establish the actual producer, exact typed request and current permitted reply
recipient. Only its explicit safe-denial delegate may stage a rejection-linked
reply. Conflicting or untrusted deliveries keep quarantine responsibility alone.
The response wrapper's original-request digest binding and native reply authority
are checked by the typed runtime, not established by these low-level store ports.

Explicit redrive clears the previous generation's current reply reference while
preserving older pending outbox responsibility. Finite maintenance cannot delete
a rejection while its linked reply remains Pending, Reserved or ordinary Blocked.
Only Published or the narrowly classified expired reply resolves that dependency.
Resolved outbox tombstones remain valid when their deleted protection/rejection
foreign key is detached; unresolved rows cannot lose both anchors.

The [reply SQL cases](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageReplyTests.cs)
cover same-owner/version/ordinal fences, separate denied responsibility, atomic
rollback on a missing attachment, generation replacement, pending cleanup and
strict old-version rejection. Their script payloads and supplied policy
preconditions are not native authentication or complete typed RPC proof.
