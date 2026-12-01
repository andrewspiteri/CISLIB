---
title: Lifecycle-aware durable operation retention
type: document
status: draft
cis:
  stable_id: cislib.document.modules.operations.lifecycle-retention
---

# Lifecycle-aware retention

An application can preserve the original results of operations with different
idempotency keys for as long as one business lifecycle needs them. The
application decides when the lifecycle closes and records that decision on the
same database transaction as its terminal application change. CISLIB maintains
the original result and duplicate evidence for each operation independently.
The ordinary operation defaults retain both indefinitely.

## Select and authorize a protection kind

Install the lifecycle-capable PostgreSQL schema explicitly and set
`PostgreSqlOperationOptions.SchemaVersion` to
`PostgreSqlOperationSchema.LifecycleVersion` for the selected journal. Add
`RetentionCapabilities` to operation definitions that permit attachment, and
`RetentionInspectionCapabilities` to definitions whose full membership metadata
can be inspected. Definitions and protection kinds register without database I/O.

```csharp
var reservationPolicy = new OperationContract("reservation-retention", 1);
services.AddCisOperationProtectionKind(new OperationProtectionKindDefinition(
    "Reservation", "Ledger", provider => provider.GetRequiredService<ReservationScopeResolver>(),
    new OperationProtectionKindOptions
    {
        AllowedOperationNames = ["Reserve", "RecordPartial", "Confirm"],
        AttachCapabilities = ["reservation.protection.attach"],
        ReleaseCapabilities = ["reservation.protection.release"],
        InspectCapabilities = ["reservation.protection.inspect"],
        MaintenanceCapabilities = ["reservation.protection.anchor"],
        CreationPolicy = new OperationProtectionPolicy(
            reservationPolicy, TimeSpan.FromDays(7), TimeSpan.FromDays(30)),
        AcceptNewProtections = true
    }));
```

`ReservationScopeResolver` is application-owned and implements
`IOperationScopeResolver`. The named operations use the same configured
`Ledger` database, server application and environment, canonical scope and
actual resource as the protection. Choose tails that meet the application's
requirements. The sample values represent elapsed UTC time. Both are positive
and the duplicate tail must be at least the result tail.
For new base-retention policies that have a stable application identifier and
version, set `OperationRetentionPolicy.Profile` as well. Existing base
deadlines and captured profiles keep their original values.

Secure the operation and protection separately. Attachment requires the bound
operation's retention authority and the kind's attach authority. Release checks
the kind's whole captured allowlist against the actual resource. Inspection and
anchoring have separate capabilities. Scope text and references are used to
locate evidence. The current caller and resource must still be resolved and
authorized. Keep the canonical scope-to-resource mapping and allowed-operation
boundary compatible across deployments. An older custom journal can continue
ordinary operations and cannot authorize lifecycle participation.

## Attach on the original transaction

Before opening a lock-bearing owner, choose the opaque lifecycle ID and UUID
generation and retain them with the application request or state. Use those same
identities and the same policy contract on recovery of that creation.

```csharp
var protection = new OperationProtectionLocator(
    "Reservation", requestedScope, lifecycleId, generationId);
var target = OperationProtectionTarget.Initial(
    new OperationLookupRequest("Reserve", requestedScope, idempotencyKey));
OperationProtectionAuthorization admission = await protections.AuthorizeChangeAsync(
    new OperationProtectionChangeRequest(
        [OperationProtectionChange.CreateAndAttach(protection, reservationPolicy)], target), cancellationToken);

if (admission.Change is { } authorized)
{
    await using ILocalTransaction owner = await transactions.BeginAsync("Ledger", cancellationToken: cancellationToken);
    var stagedResult = await operations.ExecuteAsync(owner.Context, request, handler, cancellationToken);
    if (stagedResult is { Disposition: OperationExecutionDisposition.Prepared, Reference: { } reference })
    {
        OperationProtectionChangeResult retained = await protections.ApplyAsync(
            owner.Context, authorized, initialOperation: reference, cancellationToken: cancellationToken);
        if (retained.RequestedGuaranteeSatisfied)
        {
            TransactionCompletion completion = await owner.CommitAsync(cancellationToken);
            // Observe Committed, NotCommitted or Unknown through the application's normal outcome path.
        }
    }
}
```

The example shows the first successful attempt. A nonprepared execution is
handled through the ordinary operation outcome and, where appropriate, fresh
inspection for recovery. The new membership participates atomically with the
original result, business and outgoing writes. Required participating failures
mark the original context rollback-only. Await all work on the original context
before requesting completion. A successful application result can be a final
business rejection, and its original rejection fields receive the same
protection.

For a previously committed result, use `OperationProtectionTarget.Existing`
with the `OperationReference` observed by authorized Execute or lookup. Call
`LockTargetAsync` on the original context before any coordination, application
or outgoing locks. Run application work, then pass the returned locked target
to `ApplyAsync`. The lock protects the exact incarnation from cleanup during
the transaction. Apply uses a new database-time observation after all required
header locks to establish that the committed result still qualifies. An expired
result cannot be attached, even when its bytes remain. Each original context
admits one operation target.

One declared change set contains at most 16 changes. RM03 acquires the known
protection headers in canonical order after the operation row, coordination,
application and outgoing rows. Declare all required header changes before
authorization. One operation incarnation can retain at most 16 memberships
including closed associations. Repeating an exact attachment consumes no
additional capacity. An old incarnation cannot attach to a later use of the
same key.

## Close, anchor and inspect

Declare and authorize `CloseAndRelease` before the application starts
lock-bearing work. Make the terminal application state change and stage outgoing
records on the original owner. Apply the authorized close last and commit the
owner only when its requested guarantee is satisfied. A terminal operation can
attach its own original result before closing the same header in one declared
set. Closure updates one header regardless of member count. Each closed
lifecycle identity remains fenced. Start a new cycle with a new lifecycle ID and
generation.

The closed header protects full evidence pending an explicit anchor.
`IOperationProtectionMaintenance.AnchorReleasedAsync` owns one bounded batch in
a new authorized transaction. It samples database time after locking the
committed closed header and stores the anchor once. The result and duplicate
tails are measured from that anchor. The latest applicable deadline governs,
including the original base deadline. Any active or pending-anchor protection
keeps the complete evidence available. An indefinite base deadline stays
indefinite. A finite result expires at its exact effective deadline. Physical
cleanup remains an independent, explicit maintenance operation.
If anchoring is disabled, pending closures retain full evidence. If cleanup
is disabled, an already anchored deadline still takes effect at lookup time.

Anchoring and lifecycle-aware cleanup consider at most 256 scoped candidates
per invocation. Continue a sweep with the returned continuation, and restart
from the beginning when it is exhausted. Skipped or protected candidates can
be revisited in a later sweep. Counts reflect one batch, and confirmed counts
are available only for a known committed completion. The application decides
when to invoke maintenance.

`InspectAsync` supports exact header, operation-incarnation and paged
membership views. Header state distinguishes Active, ClosedPendingAnchor and
ClosedAnchored. The operation view exposes base and effective horizons and
retained representation metadata. These are fresh authorized observations.
Use `GetResultAsync` for original payload or rejection fields. A corrupt
representation, unsupported semantic format or missing expected membership
prevents destructive cleanup or another handler invocation under that key.

After Unknown on attach or close, obtain fresh authorization and inspect the
same operation incarnation or lifecycle generation. The observation does not
change the original completion. Preserve the original identities in a deliberate
retry. If whole-row deletion has ended the old operation's retention, absence
cannot distinguish that history from work that never committed.

## Deploy compatible readers

Follow the PostgreSQL guide's explicit cutover. Disable new protection creation
until the upgraded readers, writers and maintenance owners all interpret the
activated schema. Keeping creation disabled still honors persisted protection.
Keep the captured policy contract, tails, original result readers, supported
historical fingerprint inputs and sufficient byte limits.

Before removing a reader or comparator, reducing a readable size allowance or
changing a retained wire format, inventory the retained evidence under the
application's authorized deployment access. Page all possible owning scopes,
registered operations and current retained identities by the full ordinal key.
Include migrated rows and rows with no lifecycle membership. Collect only
contract identifiers and versions, size bounds, original and effective
horizons, and whether the row still carries an original result or duplicate
evidence. The operation/member inspection representations expose version and
payload size metadata for the relevant exact targets. An authorized,
operator-owned PostgreSQL metadata inventory can cover rows that lack an
application-side reference. Reconcile an authoritative bounded traversal or
deployment snapshot before changing compatibility. If any required result
reader, duplicate comparator or size limit cannot be proven compatible,
preserve the existing deployment contract until it can. Existing operation
definitions support at most four result readers and four fingerprint comparison
inputs per operation.

See [explicit retention and recovery](retention.md),
[PostgreSQL installation and cutover](postgresql.md), and the
[native protection test source](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresOperationProtectionTests.cs).
