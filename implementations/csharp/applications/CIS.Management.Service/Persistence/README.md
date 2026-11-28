# Management persistence

The management application owns these PostgreSQL tables and its deployment
migration. Runtime library/client packages contain no management repository or
data-source dependency. Production composition lends one host-lived Npgsql source
to the existing RM-02 `management` alias; the store uses only original
`ReadCommitted` participant callbacks and awaits actual owner completion/cleanup.

`ManagementSchema.InstallAsync` is an explicit deployment operation. Version two
adds a persisted namespace authority, opaque control revision, recovery epoch and
hold. The explicit version-one upgrade retains every application, registration,
metadata revision, operation journal entry and outgoing audit record. Existing
supported Operations/Messaging schemas are checked rather than reinstalled. The
owner commits once. Unsupported versions, a missing version-two authority or a
mismatched expected namespace/epoch are rejected, not silently repaired.
Ordinary Startup validates schema and the real primary authority without DDL.
No constructor or passive DI registration accesses the database.

The complete product boundary is `IManagementBackend`; PostgreSQL is its only
delivered adapter. Standalone and Shared use the same qualified primary and
original RM-02 participants. The public low-level store also remains usable in
focused participant tests; constructing it without an authority participant is
not selecting or qualifying a complete backend. See [backend profiles and
recovery](../Backends/README.md).

The server creates `ManagementRegistrationOwner` only after selected native
authentication, complete capability authorization and the trusted self-mapping
check. Its exact application/environment/issuer/subject bind each registration.
Constructing that detached value alone grants no trust. Native instance evidence
is persisted separately from the registration body's reported label.

Application names are exact, with PostgreSQL `COLLATE "C"` uniqueness. Administrative
metadata and its positive revision belong to the stable application row. Presence,
inventory and instance churn never update that revision. The metadata coordinator
uses `FindApplicationAsync` and `TryReplaceMetadataAsync` on its original context;
those participants never complete its owner. RM-03 result arbitration and required
RM-06 Audit staging stay in that same transaction.

Registration and independent observation/inventory streams retain canonical
request digests. Newer sequences atomically replace a stream; equal identical
content retains the original receipt; equal changed content conflicts and lower
sequences are obsolete. Shared database time is taken after write admission/locks.
Reported precise timestamp strings remain original text. Close is terminal and
repetition retains the original close time. Unknown reports never create a row.

The default startup limits are 1,024 applications, 128 retained registrations per
application, 8,192 total registrations and 256 MiB of retained encoded inventory.
Deploy replicas with the same captured finite options. Database occupancy is the
authority: capacity-changing work locks its one counter row before application
and registration rows, so concurrent replicas cannot independently spend the same
capacity. Observation and close do not need that global counter. There is no
process-memory admission authority or management idempotency table.

`ManagementStoreResult<T>` separates the actual attempt completion from an
already committed original receipt. New writes expose success only after known
commit. An unknown write exposes no invented success and preserves its actual
completion. A matching committed replay remains known even when the new read
owner rolls back or reports a cleanup diagnostic. Native database failures return
safe unavailable codes rather than cached write acknowledgements.

Reads are ordered by canonical UUID and return detached bounded batches. The HTTP
layer authorizes actual resources before including them or constructing a cursor.
Inventory reads lock candidate registration rows `FOR SHARE` while examining
encoded lengths and fetching only admitted whole snapshots. They never wait for
the capacity counter, preserving the writer lock order. Namespace/recovery state
is locked first in the original transaction. A finite wrapper/cursor
and provenance allowance precedes materialization; `HasMore` records a byte/count
boundary even when fewer complete items than requested fit. An item which cannot
fit produces an explicit refusal, not an empty nonadvancing page. Final Wire
encoding checks the exact response byte limit as well.

Presence uses the accepted observation receipt (or initial registration receipt),
with the configured 90-second stale interval. Inventory has separate sequence and
freshness. Neither stale presence nor a successful connection changes job leases.
Telemetry retention is seven days from the latest accepted registration,
observation/inventory or later terminal close. Existing Heartbeat maintenance
deletes batches of at most 100 using database locks and `SKIP LOCKED`. Multiple API
replicas may safely perform this idempotent cleanup. One existing Heartbeat
subscription checks actual authority every five seconds and rate-limits cleanup
to once per minute. It removes registration
telemetry and releases its capacity; stable application metadata and Operations
duplicate/result protection remain. No leader, permanent presence tombstone or
Audit destination store is introduced.

The version-three configuration catalog shares one logical content/metadata
quota. The same bounded cleanup allowance now also removes eligible releases
and orphan publications after expired registrations. Current default/cohort
references and explicit pins protect releases; all retained releases protect
their publications. The applied deployment's N retains the newest N eligible
unreferenced releases per binding and N eligible orphan publications per source.
Exact deleted session/adoption/content charges are subtracted under the original
capacity → catalog → row locks in the same native commit. Stable schema/source
metadata, required outgoing Audit and operation duplicate/result protection are
independent. See the [retention guide](../../../../../docs/modules/management/configuration-retention.md).

## Scheduler persistence foundation

Explicit deployment now installs schema version15. The upgrade preserves the
existing Configuration and RuleEngine migrations and the original
Operations/Audit records. Supported retained Scheduler schemas5,6,7,8 and11 gain immutable Task
revision source references: each revision is backfilled from its own strictly
decoded body, including an active revision whose source differs from the current
desired revision. Unreadable, ambiguous, missing or conflicting retained data
refuses the whole migration without changing its bytes or schema version.
Startup remains validation-only; run the explicit deployment migration first.
Version13 adds event/receipt, pending-run and task-specific manual keys without
rewriting existing revisions. Compact original target facts remain separate from
optional execution detail so receipt recovery survives its later removal.

Scheduler selection additionally requires an independently trusted manifest,
an explicit positive logical quota and authenticated catalog apply. Constructors
and reading a manifest neither provision the catalog nor activate work. An
immutable definition conflict, changed deployment digest or quota mismatch
refuses rather than replacing the accepted catalog implicitly. Unselected
consumers retain their existing optional-backend behavior.

Provisioning, writes, reference installation and cleanup use the same lock order:
authority, capacity, Configuration catalog, Scheduler catalog, then object rows.
Task desired and active snapshots remain independent until guarded promotion or
explicit disablement. Exact captured settings/identity/adoption references
protect their Configuration inputs while ordinary telemetry can expire; captured
identity is historical evidence, never a current execution permit. Association
authorization and the effect share the original transaction and exact resolved
source/Job settings targets. Original-key replay repeats neither effect nor Audit.

Reads preflight complete encoded objects against count/byte bounds. Task preview
checks declared shapes for ordinary JSON constants and rejects statically known
aggregate input above64KiB. Runtime admission now bounds complete mapped input,
capsules and the whole64-target selection. It atomically stores the original
receipt/runs, required Audit and one payload-free work wakeup through existing
Messaging. Pending SQL remains the recovery authority. Each run reserves64
ordinary records, one terminal record and mutable-control growth; settlement
needs no fresh quota. Logical reservation is independent of physical database,
index and WAL consumption.

Version14 adds durable attempts, sequenced reports, protected registration
references, bounded history cleanup and one precise calendar cursor per source.
The explicit version13 upgrade preserves retained run, report, receipt and
capsule bytes. Terminal detail can expire after 30 days; daily statistics expire
after 180 days. Compact original references retain their quota until a safe
replay cutoff exists. Unknown responsibility and needed predecessor references
remain protected. Ordinary Startup still performs no migration.

Version15 adds one bounded optional worker compatibility observation on the
existing run row. Its actual bytes and finite metadata allowance are charged
separately; the protected control reserve and record limit remain intact.
The observation describes its reporting native registration, and establishes
no fleet-wide compatibility or execution permission. A version14 upgrade starts
with no observation or added charge and preserves existing run, capsule,
attempt, report and accounting facts. Focused qualification belongs to
WORK-162/175; earlier version14 results retain their original scope.

Event submission/receipt, task-specific manual runs, pending cancellation,
history and terminal reconciliation have selected native HTTP handlers. Calendar
production uses the shared evaluator, actual native host authentication and one
joined Heartbeat owner. Its cursor, event, complete run selection and Audit/work
intent commit together. Permission and disclosure remain independent from
execution credentials; central attempt admission does not grant a native lease
or callback permit. Managed-worker entry, application identity integration and
delivery remain with their existing subsequent owners. See
[WORK-157](../../../../../docs/changes/CIS-0030/rm10-work157-verification.md) and
[WORK-158 verification](../../../../../docs/changes/CIS-0030/rm10-work158-verification.md)
plus [Calendar](../../../../../docs/changes/CIS-0030/rm10-work159-verification.md)
and [history verification](../../../../../docs/changes/CIS-0030/rm10-work160-verification.md)
for actual native evidence and its component boundaries.

Provider cases in the existing IntegrationTests Management directory reuse owned
PostgreSQL Testcontainers, real durability, two independent RM-02 roots and the
existing native commit-boundary seam. Their authored source alone is not passing
evidence. Actual counts and commands belong in the current CIS verification
record; reconstruction of store objects does not by itself prove a new OS process
or external deployment.
