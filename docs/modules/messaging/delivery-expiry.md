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

Existing applications keep the schema v2 and retention defaults. Setting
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
    SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion,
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

## Cut over the persistent store

For a fresh store use `PostgreSqlMessagingSchema.InstallDeliveryExpiryAsync`.
For an existing schema v2 use `MigrateDeliveryExpiryAsync`. Stop and drain old
workers, owners and operations, including transactions that already passed their
schema check. Existing native calls can complete after their authority cutoff.
Retained v2 rows migrate as legacy without a new anchor. Select schema v3 in the
compatible runtime before enabling the new binding. Base store reservation and
body-read calls never expose finite rows.

Keep v3 enforcement and independent maintenance after disabling finite
selection. Rolling back to an incompatible worker or editing schema metadata
cannot restore removed content. A restored backup retains its original deadlines
and must enforce them before publishers resume.

See [PostgreSQL setup](postgresql.md), [publication](publication.md),
[administration](failure-handling.md) and [test evidence boundaries](testing.md).
