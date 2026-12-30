---
title: Messaging delivery expiry and retention
type: document
status: draft
cis:
  stable_id: cislib.document.modules.messaging.delivery-expiry
---

# Delivery expiry and retention

Finite delivery expiry is an explicit institution policy for an original
ordinary application event on an exact route and contract. The same captured
cutoff ends new publication admission and makes the source payload due for
cleanup. Both apply to unresolved work, including Pending, Reserved and Blocked
rows. A confirmation ends further publication but keeps the source payload
through the original window.

Ordinary applications keep the Messaging v2 read/write contract and retention defaults.
`MessageRetentionPolicy.MaximumDeliveryAge` does not select source expiry.
Commands, requests, replies, Audit or other module-owned routes, and
receiver retry, redrive or terminal handoffs use their independent contracts.
A new allowlisted ordinary event may be staged in a receiving transaction
without changing the incoming record's obligations.

## Select an institution policy

Use an exact ordinary event binding and capture it in both runtime options and
the store. The selected institution supplies the variables in this example.
The publisher/store use the same policy revision and content.

```csharp
var policy = new MessageDeliveryExpiryPolicy(policyId, policyVersion, deliveryWindow, metadataRetention);
var binding = new MessageDeliveryExpiryBinding(
    application, environment, storeAlias, routeAlias, codec.Contract, policy, configurationRevision);

services.AddCisMessageRoute(new MessageRouteDefinition<InstitutionEvent>(
    routeAlias, MessageKind.Event, codec, allowNoSubscribers: false, allowsFiniteDeliveryExpiry: true));
services.ConfigureCisMessaging(new MessagingOptions
{
    StoreAlias = storeAlias,
    DeliveryExpiryBindings = [binding],
    DeliveryExpiryMaintenance = new MessageDeliveryExpiryMaintenance(
        cadence, maximumRecords, maintenanceTimeout, cleanupLagWarningThreshold),
    InspectionCapabilities = [inspectionCapability],
    MaintenanceCapabilities = [maintenanceCapability]
});
services.AddSingleton<IMessagingStore>(new PostgreSqlMessagingStore(new PostgreSqlMessagingOptions
{
    Schema = schema,
    UsePreparedContract = true,
    EnforceDeliveryExpiry = true,
    DeliveryExpiryBindings = [binding]
}));
```

Register the existing store definition, RM02 source and finite-aware publisher
in the same composition. The PostgreSQL store participates through the caller's
original transaction. The optional RabbitMQ adapter supplies the finite-aware
publisher capability. Custom stores and publishers need the same companion
contracts. Setup is passive and restart required. Installation and configuration
provisioning use the application's deployment authority.

Durations are integral microseconds, positive and at most 36,500 days. Choose
metadata retention independently. A null metadata retention keeps the metadata
tombstone indefinitely with no source payload. Policy version, content
fingerprint, configuration revision, database recording time and both
applicable deadlines remain attached to the row. Changing or removing a
binding affects future submissions. A producer's timestamp and ordinary
`ttl` or `expiry` headers are application metadata. The finite route refuses
producer headers beginning with `cis-delivery-expiry-` regardless of ASCII case.

## Read each outcome independently

Staging reports uncommitted work. The source window starts at the database
recording time captured by the insert, including when an application holds
its original transaction open across the cutoff. A late commit preserves its
actual business and transaction facts and makes an already-expired source visible.

The publisher reserves metadata, obtains the existing encoded-byte capacity,
loads the exact fenced body and settles its read owner. For a finite row it
must separately stage and commit fresh publication admission. The store samples
database time after locking and requires a decision strictly before the original
deadline. At the deadline the source is expired. A repeated or uncertain
admission grants no additional send. Publication occurs outside SQL and keeps
borrowed bytes through actual native completion.

For PostgreSQL, the body reader, admission owner and outcome writer each
check the installed schema in the same statement that locks the source.
The installed version gates the lock. A missing or incompatible version
fails the operation even when no source record exists. On a supported
schema, the database samples time after acquiring the lock. The body reader
then checks the reservation and deadline before fetching any envelope bytes.

For example, one ordinary confirmed event uses two store commands per
owner after reservation. The body reader locks and then fetches the body.
Admission locks and then records permission to send. Settlement locks and
then records the confirmation. This count excludes host ordering checks,
shared batch work and transaction control. An expiry or a stale lease can
end the sequence earlier.

The PostgreSQL body reader opts into `IsPublicationBodyReadOnly`. Its
dedicated owner releases the shared row lock with an explicit rollback
after copying the bytes. This avoids a synchronous commit flush for the
lock. Acquiring the lock can still generate WAL. The publisher preserves
the actual `NotCommitted` read completion and requires confirmed rollback,
no rollback-only mark, no primary or cleanup errors and no cancellation
before proceeding. The committed reservation stays intact.

Expect a `not_committed` transaction metric for each clean read release.
For example, a confirmed publication can have a `RollbackRequested` read
completion and committed admission and outcome transactions. Use the
publication outcome to count confirmations. Investigate rollback errors,
unconfirmed releases and ageing reservations separately. A failed release
blocks the send and leaves the reservation for lease recovery.

Stores and decorators that stage any change while reading must keep the
default value of false. For example, a store that records a read receipt
must commit the read before using the bytes. Both paths require fresh
admission in a separate transaction. The read never authorizes sending.
Admission and recording the broker outcome still require their own commits.

A deadline does not recall bytes already sent or guarantee that previously
admitted work cannot transmit late. Confirmation, rejection and uncertainty
describe actual attempts. Fresh settlement changes scheduling only through
the current fence while the source remains eligible. A late result can add
bounded evidence, including a sticky observed confirmation, without reopening
or extending responsibility. An uncertain settlement commit remains separate
from the observed native result. Expiry says nothing about subscriber completion.

Fresh settlement uses the existing `DrainTimeout` budget independently of caller
cancellation. If that owned budget expires, the publisher joins transaction
cleanup, retains the actual broker result and the owner's published completion,
and reports store unavailability while the hosted loop continues its bounded
recovery polling. A known broker confirmation is not changed to Unknown or used
as proof of a database commit. Unrelated cancellation, programming faults and
unexpected owner-cleanup faults retain their normal failure behavior.

## Operate maintenance independently

Run one authorized bounded maintenance invocation per scheduling decision.
The application's maintenance owner establishes its current security context with
permission on the exact `messaging.store` resource. Schedule the existing
`IMessageAdministration.MaintainAsync` through the deployment's selected
cadence and timeout. Use `AddCisMessagingExpiryAdministration()` to compose
the authorized admin port over the same store and RM02 factory without starting
RabbitMQ, a publisher or a scheduler. Run it independently so maintenance
continues during a broker outage or held native call.

Maintenance leaves source bytes through the deadline, then retires eligible
responsibility and clears the complete envelope. Its transaction releases the
actual removed bytes from quota and may delete metadata when its own deadline
has elapsed. The finite and ordinary maintenance limits share a bound of 256
affected rows per invocation. Candidate counts describe staged changes and
confirmed counts require a known committed outcome. Repeat the bounded
operation after settled work and inspect after Unknown. A skipped row or
unavailable database delays the physical operation while the original cutoff
still governs logical expiry.

The PostgreSQL worker samples one database instant for its candidate search.
It locks elapsed source deadlines in deadline and record-ID order first.
If the database clock moved backward, a previously recorded expiry may
now have a later deadline. Such rows with retained payloads fill any remaining
source slots. Metadata receives the unused slots after excluding those same
source IDs. All ranges use the selected owner and store alias and skip rows
another worker has locked. The worker samples the clock again under the locks
before changing state or releasing capacity.

The independent observation includes locked work. Its payload ranges share
one overflow witness. For example, with a limit of three, two elapsed payloads
and two previously recorded future payloads give an unknown count and the
age of the oldest elapsed payload. A recorded future payload on its own
has age zero. An unrecorded future payload remains outside this queue.

Authorized inspection distinguishes the effective cutoff, materialized
retirement, broker evidence and payload availability. Track overdue payload age
and the freshness of successful observations. Physical cleanup refers to the
live outbox and its supported recovery interface. Historical database versions,
WAL, replicas and backups follow their database retention policies.

## Recover responsibility without renewing it

Transport retry before the original cutoff requires a new eligible fence and
keeps the original MessageId, wire bytes and deadline. Receiver redrive follows
its own authorized retained identity and horizon. An expired source cannot
reopen through it. Once source content is removed, a digest identifies the
historical bytes but cannot supply them. After metadata deletion, absence says
nothing about whether a transaction committed or a broker accepted an attempt.

A deliberate new submission gets a new MessageId and policy decision. An
application representing the same business event must separately authorize the
submission, preserve its application event identity and handle duplicates.
Receiver inbox protection, Operations history, retry/rejection responsibilities,
and canonical or rejection-linked replies keep their existing lifetimes.

## Prepare and activate the persistent store

Register `PostgreSqlMessagingSchema.GetMigrationModule(schema, requireFeature: true)`
with the release's `PostgreSqlMigrationPlan`. The deployment job calls
`PrepareAsync(deploymentSource, runtimeSource)` and waits for verified success.
`InspectAsync(deploymentSource)` reports progress and `ValidateAsync(runtimeSource)`
checks the selected target without writing schema or history. The physical steps
add the nullable fields and guards, validate the new checks, and build each outbox
index concurrently. The version marker remains v2 on the online path, so pinned
ordinary adapters can continue using their existing SQL. The prior drained v3
installer and migration remain available as historical paths. The plan verifies
and adopts a recognized offline v3 installation without rerunning its expansion.

Deploy expiry-aware publication and maintenance with `EnforceDeliveryExpiry = true`
while the production bindings are empty. This mode handles ordinary messages during
rolling replacement. Use a distinct, unprivileged PostgreSQL login for the owner
being activated and a separate deployment login. Keep owners that share access to
these rows in the same transition. The activation boundary covers the stored
application and environment across the whole schema, including other aliases,
routes, and subscriptions.

Drain the old publishers and transactions for the owner, revoke schema `USAGE`,
remove their `LOGIN` privilege, and close their connection pools. Settle prepared
transactions. Keep their credentials out of compatible processes. Register the
same module with `activation: new PostgreSqlMessagingExpiryActivation(application,
environment, compatibleLogin, retiredLogins)` and prepare with the compatible
login as the runtime source. Activation checks the retired credentials and their
sessions, then adds a durable owner gate. For a fresh owner, declare an empty
retired-login list. Activation waits for that owner's first write to settle
within the migration lock budget. A committed storage budget requires the
retirement procedure. Retrying an existing binding accepts removed retired roles
and rechecks those that remain. If the owner shares a login with
an unrelated service, move the unrelated service to its own role before retiring
the shared login. PostgreSQL `NOLOGIN` applies to the whole role. The outbox,
processing, rejection and storage-budget policies use the compatible login's
database identity and the expiry-aware adapter's transaction marker. This keeps
processing retention and its handoff check inside the same visibility boundary. Unrelated
ordinary owners retain access through their own unprivileged logins. A legacy
publisher cannot reach the activated owner through a different alias or simply
by reconnecting with the compatible login. Give deployment privileges to the
migration owner alone. Database/table owners, superusers and roles that can bypass
row security are outside the application credential boundary.

Old reservations taken before activation cover ordinary records only. Preparation
leaves their immutable bodies and reservation fences intact, and compatible
publishers can recover them on the existing schedule. There is no conversion of
retained ordinary envelopes to finite ones. Once the target verifies the owner
gate, the compatible release can select finite bindings on new ordinary events.

Keep `EnforceDeliveryExpiry`, an expiry-aware publisher and independent bounded
maintenance when removing production bindings. After finite rows exist, roll back
only to a build that enforces their admission, settlement, observation and cleanup.
For a schema prepared with an earlier owner gate, rerun feature preparation
with `GetMigrationModule(schema, requireFeature: true)` to install any pending
retention gate and writer fence before promoting the corrected runtime. This
schema preparation does not require owner activation or producer bindings.
Use the corrected preparation binary for subsequent owner activations.
Keep the gate, indexes and committed records. Retrying the same preparation can
recover a same-definition invalid index left by interruption. A conflicting
physical definition blocks preparation and needs investigation.

### Upgrade the expiry scans

For deployments with an existing expiry plan, prepare the same feature
target again. The new nontransactional step `outbox_delivery_expiry_recorded`
builds a partial index concurrently on application, environment, deadline
and record ID. It contains only finite rows with a recorded expiry and a
retained envelope. Budget for index construction, write cost and deployment
timeouts. An ordinary target without the expiry feature does not select it.

The original v3 offline scripts and checksums remain unchanged. Adoption
verifies their original three expiry indexes and applies the new index
separately. Direct users of the offline installer can still execute both
range queries without it, but should prepare and validate the feature plan
before measuring performance. That plan also installs its access policies
and writer fence. Review the owner and login procedure above before adoption.
Use `ValidateAsync` to check both migration history and the actual index.
A changed definition or a missing recorded index fails verification.
Inspect the [upgrade and drift cases](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageOnlineMigrationTests.cs)
and [native range cases](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/PostgresMessageOnlineMigrationTests.ExpiryRanges.cs)
for the expected verification and rollback behavior.

See [PostgreSQL setup](postgresql.md), [publication](publication.md),
[administration](failure-handling.md) and [test evidence boundaries](testing.md).
