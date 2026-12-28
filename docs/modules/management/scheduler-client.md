# Optional Scheduler and application catalog clients

The maintained [CountryData recipe](countrydata-scheduler.md) demonstrates an
explicit same-bootstrap consumer with captured settings, central calendar and
public custom-source Tasks, guarded original outcomes and application-owned
checkpoint continuation. Its ordinary unmanaged startup remains the default.

The optional public ports describe Scheduler intent, original results, application
capabilities and operator action eligibility. Constructing or registering a client
starts no scheduler, timer, job worker, registration or provider. Native server
authorization and the existing Jobs ownership still govern every actual action.
Application capabilities are separate from the existing HTTP API discovery protocol.

Consumer-scoped `ListAvailableTriggersAsync` / `ListAvailableTriggerProvidersAsync`
on the optional C# `IManagementSchedulerDiscoveryClient` and TypeScript
`listAvailableTriggers` / `listAvailableTriggerProviders` page authorized sources
and trusted providers across the consumer's environment. The companion port
borrows the same selected client and native transport; existing Scheduler client
substitutes need not implement it. Provider choices carry the actual publishing
`ApplicationId` / `applicationId` alongside the complete definition. Source rows
keep their source application and Trigger UUIDs. Use those exact identities for
provider Configuration, source creation, details and original-key recovery; the
consumer application remains the Task/Job owner. Discovery is advisory and grants
no write, publication, event or execution authority. Existing owner-scoped lists
continue to require rows from their requested owner.

The Task-level Trigger selector uses the consumer application's bounded
`available-triggers` page. It includes authorized published sources from other
applications in the same environment, including the Management calendar and
ordinary application event sources. Selecting a source retains its actual
publisher application and Trigger UUID; it does not change the consumer or its
Job owner. Matching UUIDs from different publishers remain different selections.
Publisher application-list visibility is independent of source discovery.

The `available-trigger-providers` page returns each trusted definition together
with its actual publisher application ID. Configured-source creation uses that
publisher's definition, Configuration, action hints and command/recovery routes.
The portal neither clones a provider into the consumer nor scans application
pages to manufacture a global result. Both discovery pages preserve native
authorization, bounded paging and opaque current-scope cursors.

Registered owner forms accompany their exact Configuration schema into the
Trigger and Job panels. The ordinary supported fields are visible there;
saved versions, Configuration Save/Deploy and exact source JSON remain separate
controls. Declared labels, groups, order, units and read-only presentation do
not change native validation or authorization. Duration controls retain the
original numeric/string value in its declared unit. Omission and explicit null
remain distinct. Unknown editors or unresolved named lookups show an explicit
unsupported state and never select an inferred component or endpoint.

The Management calendar's immutable version-one declaration is retained without
new metadata. A deployment explicitly selects `FormKey` / `DefinitionWithForm`
for definition version two, using `FormSettingsShape` for the complete supported
calendar object. Both versions use the same authoritative evaluator and runtime;
adding the owner form never rewrites an installed version-one definition. The
form provides Daily, Weekly and completion-based FixedDelay controls. Calendar
candidate preview calls the native evaluator and names the selected time zone;
it neither saves/deploys Configuration nor creates events, runs or activation.
Whole-task candidate settings remain private drafts, with original Configuration
command recovery, desired revision Save, owner adoption and activation kept as
separate facts.

In C#, prepare a dedicated native profile before its normal REST/security
registration, then register the optional ports:

```csharp
var scheduler = new ManagementSchedulerClientOptions("management-scheduler")
{
    BaseUrl = "https://management.example.local/"
};
var rest = new RestClientOptions(scheduler.RestClientName) { LogCalls = false };
rest.ConfigureCisManagementSchedulerRestClient(scheduler);
services.AddCisRestClient(rest); // Or the application's selected security-bound registration.
services.AddCisManagementSchedulerClient(scheduler);
```

The first default aliases and every keyed optional port borrow the same selected
native owner. No second provider or HttpClient is created. Three finite observation
aliases cover Scheduler, catalog and Configuration administration, alongside the
native request fallback. Existing tighter body limits, authentication, native
transport, trace and logging choices remain in force.

TypeScript exports ManagementSchedulerClient, ManagementApplicationCatalogClient
and ManagementConfigurationAdministrationClient from the portable package. Their
structural ports can be substituted independently. Credentials are supplied per
call through the existing client-core owner. Browser imports acquire no Node,
React, Next or database dependency.

Both implementations retain the entry-through-cleanup deadline. Writes, event
submission, attempt admission and reporting have no automatic transport replay.
An explicitly selected conservative policy can retry reads only. A timeout does
not establish rollback. Keep the original operation key and recover under current
authorization through the exact object's operation lookup. A recovered original
commit remains distinct from the current read's transaction and cleanup facts.

Create uses a caller-retained object UUID, Idempotency-Key and If-None-Match: *.
Replacement/state changes use a strong If-Match; cancellation retains its own
original run operation. Fixed families are management.scheduler.trigger.write,
management.scheduler.task.write and management.scheduler.run.write. The server
must fingerprint intent before effects; reusing a key for another intent conflicts.

History links retain the source application, trigger and event identities,
including cross-application task fanout. Integers that require lossless Int64
semantics are decimal strings. Business Messaging operation keys keep their
existing grammar and are never narrowed to administrative URL keys. Captured
input/settings access and visible history metadata are independent permissions.
Unknown response values remain inspectable, never implicit permission or success.

The fixed Scheduler codec admits complete bounded JSON, exact declared DTOs and
closed commands. Task preview requires the complete echoed draft and source
preconditions; the separate calendar route uses calendar-only preview facts. The
shared literal conformance cases exercise both languages. These client/codec
checks establish transport behavior, not PostgreSQL scheduling or actual callback
execution; those are proved by the backend and managed-worker implementation tasks.

Task `Definition`, `ConfiguredBy` and `ChangedAtUtc` describe the desired revision.
An optional `ActiveSnapshot` retains the independent active definition and its
original attribution, and must match `ActiveRevision`. An older response without
that snapshot leaves active contents unknown; it does not make desired contents
active. Task preview can disclose `InheritedExecutionIdentity` for its exact
selected Job and execution profile. It is current advisory metadata, not an
immutable catalog field, a credential or reusable permission; a changed Job
requires a new preview.

Attempt business outcome, original transaction completion and actual cleanup
remain separate. `ObservedAtUtc` is the worker observation and `ReceivedAtUtc` is
the server receipt; clock skew is permitted and cannot manufacture a duration.
`ReportedInstanceId` is a captured label, not proof of a distinct native process.
Report receipts echo the submitted sequence separately from the retained stream
position. A coalesced progress replay can retain a lower accepted sequence; an
older committed terminal fact can resolve the original outcome while retaining a
newer stream position. Clients accept those specific known dispositions without
rewriting either observation. They check the exact stream/submission and canonical
registration format. This stateless report API has no expected registration
argument; the native server binds the actual admitted registration and principal.
Run detail can disclose `OriginalEffectProvenance` with an exact original attempt,
build and executor. Unknown, redacted and unavailable provenance carry no copied
details. A newer recovery build never replaces the original producer.

`IManagementSchedulerReconciliationClient` is another passive alias of the same
native owner. Its `ReconcileRunAsync` posts once to
`/management/v1/applications/{applicationId}/scheduler/runs/{runId}/reconcile`.
The dedicated closed command carries the exact captured original operation and
result contract, original effect attempt, fresh resolver attempt/build and a
known committed terminal business outcome. It carries no lease generation or
caller-supplied executor. The selected native worker must construct it only after
a fresh authorized Operations lookup finds the matching typed original result,
including the original attempt identity persisted in that original transaction.
Management authenticates the designated current workload/registration and
validates the exact captured references. This is trusted authorized worker
reporting; Management does not inspect or attest the application's database.
Unknown, missing, expired, denied or unavailable lookups never submit a terminal
claim. Original committed evidence survives a separate fresh-read cleanup failure.

The finite profile allows 64 ordinary execution/continuation admissions and one
separately reserved terminal-only recovery record, independently of the sixteen
business-start ceiling. At capacity, original-result reads remain possible and
unchanged polls add no records. The `unchanged` reconciliation result has no
attempt; `settled` returns the reserved `terminalReconciliation` Recovery record
with committed original completion, known terminal outcome and settlement time.
It grants no callback entry, continuation or ownership. Its actual resolver build
remains distinct from original-effect provenance. The
[WORK-160 component record](../../changes/CIS-0030/rm10-work160-verification.md)
records the focused native storage, typed-lookup and capacity checks separately
from worker callback/process integration. The portable model and clients alone
prove none of those native properties.

Ordinary `admitted`/`replayed` attempt-admission responses accept only the legacy
omitted kind or `execution`; a terminal-only or unsupported future kind cannot
grant callback permission. Reconciliation responses bind the exact resolver
identities, build, business outcome, original observation time and summary.

## Jobs attempt adapter

`ManagementSchedulerJobRunSource` explicitly connects one frozen native worker
registration to the existing Jobs dispatcher. Construction starts no polling,
registration, recurrence or callback. Supply the actual selected worker client,
registration UUID and application-version observation, then create an occurrence
from its immutable capsule and the application's exact registered five-part Job
key:

```csharp
var source = new ManagementSchedulerJobRunSource(
    workerClient, registrationId, applicationVersion, sourceRevision);
// Select this same source in the application's existing JobRuntime.
AdmittedJobRun run = source.CreateRun(capsule, registeredJobKey);
ScheduledJobResult result = await dispatcher.DispatchAsync(run, cancellationToken);
ManagementSchedulerJobAttemptEntry attempt = source.GetAttempt(run);
```

The key must match owner application, kind, execution scope, definition ID and
definition version. The captured owner and executor must match the actual
process application/environment. After Jobs opens its independent authorized
execution scope and acquires its real RM-05 lease, the adapter compares the
current native application caller's issuer/subject/application/environment with
the capture. It derives build metadata from the same actual resolved handler
that Jobs invokes. The server independently checks the current native designated
worker and exact registration/build. Captured executor data, profile aliases,
release labels, generation and acquisition text grant no credentials or ownership.

The adapter preserves the capsule's Command, original Operations reference,
captured execution settings and business values. The binding must select the
exact execution/recovery and original-result agreements plus the typed captured
settings schema described in the [Jobs guide](../coordination/jobs.md). A later
live Configuration refresh does not rewrite these admitted values. An application
event needs no fake calendar descriptor or scheduled timestamp.

Durable admission, actual callback entry, original business completion and actual
scope cleanup are separate facts. Unknown or refused admission cannot invoke the
callback. A thrown admission transport path also remains Unknown with its original
key retained. After an accepted admission, Jobs rechecks current native/local
gates before actual entry. This adapter requires an explicit `execution`
admission kind, initial admitted state and the matching original worker facts;
a terminal-only recovery record cannot enter code. Entry is reported after invocation begins; final
callback and cleanup facts are reported only after their actual settlement.
An actual committed Operations completion remains committed when a later report
or cleanup fails. A callback that supplies no transaction completion does not
manufacture a committed business fact.

Keep `GetAttempt(run)` while settling the occurrence. Its `AttemptId` and
`AdmissionCommand` preserve the original admission request even after uncertainty;
redispatching that same selected entry cannot admit or invoke it again. Use the
existing authorized history/result paths to establish the original outcome.
`EnteredReport` and `SettlementReport` retain at most the original entry and final
observation. After an unconfirmed report, explicit
`await attempt.FlushReportsAsync(cancellationToken)` sends those same sequenced
facts in order. It creates no new attempt/key and invokes no business code.
Keep the borrowed native client and its dependencies alive through this work.

New capsules capture the trusted Job's explicitly declared `CheckpointContract`.
Legacy omission remains absent and refuses continuation. After resolving the
original outcome, the actual authorized application may load and validate its
own committed guarded checkpoint, then explicitly call
`source.CreateContinuation(capsule, registeredJobKey, checkpointReference)`.
`ManagementSchedulerCheckpointReference` binds that reference to the exact run,
original operation, captured contract, original attempt, safe boundary and state
digest. The installed binding must explicitly support those contracts. This is
passive consumer-reported metadata: Management neither inspects application SQL
nor establishes process closure, and no generic checkpoint store or migration
engine is added. A found original terminal result uses existing typed-result
reconciliation instead. Missing original results alone never authorize replay.
An explicit checkpoint continuation is independent of disabled automatic retries,
but every actual execution or continuation start consumes the existing shared
sixteen-start ceiling. Restart, a new build or another continuation reference
does not reset it. A continuation that commits the original terminal result is
that effect's actual producer; a read-only resolver remains separate.

The focused WORK-161 native worker cases are authored for genuine signed workload
scopes, PostgreSQL ownership/guard and original-transaction Operations, detached
old versus live new settings, and held admission/callback/cleanup boundaries.
The three focused native cases have passed, alongside 125 affected Jobs unit checks. Two unchanged native cases are retained from the v3 report; the corrected old/live-settings case passed separately. All failed full reports remain retained. Compact current results are recorded in `.cis/local/scheduler-intake/work161-final-results-20261128.json`; this does not establish process, broker handoff or deployment qualification.
The old/live fixture uses an application-owned business catalog with the existing
Configuration mapper/reader and its exact injected live object; the facade keeps
its single global Configuration owner. This case makes no central-enrollment or
host-wide Configuration-adoption claim.
The portable clients or these source examples alone establish no native execution,
independent-process or broker-handoff result.

## Managed worker and responsibility scans

After selecting the native Scheduler client and existing managed registration,
Jobs catalog/runtime and Heartbeat, select the optional worker:

```csharp
services.AddCisManagementSchedulerWorker(
    "management-scheduler",
    new ManagementSchedulerWorkerOptions(
        [registeredJobKey], applicationVersion, sourceRevision));
```

The extension is in `CIS.Management.Hosting`. The exact installed five-part keys
must name distinct Jobs owned by the actual application. Compose the existing
`JobRuntime` with the selected `IJobRunSource` and the same
`IManagedWorkAdmission`; retain the same actual catalog and keyed native client.
The extension registers one fixed source using
`ManagementSchedulerJobRunSource.CreateUnbound(workerClient, applicationVersion,
sourceRevision)`. Do not also register another source or invent a registration
UUID to bootstrap it. `CreateRun` remains unavailable until the existing managed
registration obtains current native control and the worker reconciles while
admission is closed. Rebinding affects future entries; original attempts retain
their original registration, keys and reports.

`ManagementSchedulerWorker` uses the existing Heartbeat owner to scan authoritative
responsibilities, including protected unresolved work. Defaults are a five-second
interval, at most 100 rows per page and one awaited dispatch per wake; configure
only the finite `scanInterval`, `pageSize` and `maximumDispatchesPerWake` options.
The cursor continues a bounded walk, with no local pending-work queue. Only
compatible `pending` or `retryPending` work proceeds through current managed and
Jobs admission. Exact installed binding, input, execution, captured-settings and
original-result agreements are checked before dispatch; Jobs still checks the
actual resolved handler and native execution scope. Installed build observations
neither construct handlers nor attest which implementation executed an attempt.

An incompatible retained run does not block unrelated compatible work or consume
an attempt. Its worker observation describes only that registration; it does not
claim that no compatible worker exists elsewhere. Unknown, admitted, running and
terminal-but-unsettled responsibility never automatically invokes business code.
`CaptureStatus()` and `CaptureCapabilities()` expose bounded local observations,
not permits or closure evidence. Optional inventory composition can use
`JobsManagementInventorySource.CreateWithCapabilities` with
`worker.CaptureCapabilities`.

The worker retains at most 100 unconfirmed original handles, retries one handle's
ordered reports per wake even while new admission is closed, and stops admitting
more work at that bound. `CaptureUnconfirmedAttempts()` preserves explicit
same-key recovery; an unknown admission is not resubmitted as another attempt.
An acknowledged settlement for that exact original handle can resolve admission
uncertainty when it confirms callback non-entry, completed callback settlement
and `notCommitted`. Invalid or unavailable receipts leave it retained. This
resolution grants no callback permission and never resets the one-shot admission
guard. Bounded cleanup retires confirmed handles; fresh reconciliation and the
existing managed gate still control readiness and new work.
`BeginStopping()` closes future scans/dispatch without cancelling an entered
callback. The existing managed hosting lifetime joins the worker's actual
Heartbeat callback, Jobs invocation and report/scope cleanup before borrowed
dependencies are released. Keep the native client, authorization, renewal and
settlement dependencies available through actual Jobs drain.

WORK-162 has164 affected unit passes and two native passes for genuine bootstrap/reconnect and a control-registration read outage. The latter preserves the original Operations journal and authority while proving closed new admission, ongoing lease renewal, original guarded SQL and actual joined cleanup. The unchanged reconnect pass is retained from v2; only the corrected outage case was rerun. All earlier failed reports remain retained in the compact WORK-162 result record.
Those qualified component checks remain separate from WORK-169's five passing
native delivery, checkpoint and actual process cases, recorded in
`.cis/local/scheduler-intake/work169-final-results-20261128.json`. WORK-161's
component evidence retains its original scope; the newer checks supply distinct
boundaries rather than expanding an earlier result.

## Selected RM04 delivery

`ManagementSchedulerEventSubmissionCodec` and
`ManagementSchedulerEventMessageHandler` connect the existing native Messaging
subscription to `IManagementTriggerEventPort`. Select the actual source and
Management application/environment in trusted composition. The handler checks
the current native application mapping and exact source `EventSubmit` capability
before and after the native handoff. Retain the original EventId and unchanged
command through an uncertain response. Its short inbox transaction commits only
after a confirmed accepted/replayed central receipt; independent databases are
joined by that retained identity, not a distributed transaction. It awaits no job.

Inside the application's existing guarded original RM03 participant, an actual
admitted handler can call `entry.StageOutcomeAsync(execution, originalContext,
outbox, routeAlias, businessOutcome)`. Select an existing Event route using
`ManagementSchedulerOutcomeIntentCodec`. A Staged result is uncommitted outgoing
responsibility; the application still completes its original owner. Refusal marks
that participant rollback-only. The small intent carries the exact actual entry
report (sequence 2) and known original business outcome (sequence 3), without
input, settings, summary or an invented cleanup fact. Commit preserves both even
if the process loses its in-memory report handles. The actual invocation timestamp
comes from Jobs' callback boundary, not a later publisher or resolver.

An already-entered callback may stage its guarded original outcome or checkpoint
while its lease is Owned or Draining. New admission remains closed during drain;
lost or released ownership cannot stage either intent. Keep renewal and settlement
dependencies available until the admitted callback and its scope actually close.

For a finite protected checkpoint step, `entry.StageProgressAsync(execution,
originalContext, outbox, routeAlias, progress, sequence)` uses the same bounded
intent and existing publisher. It retains one durable sample per actual callback,
with sequence 5 or above, alongside its exact actual entry. It asserts no global
business outcome or completion. Commit the application's checkpoint and progress
intent in that same guarded transaction; neither a local file nor a missing
original result establishes committed progress. Ordinary coalesced telemetry can
still use the reporting port directly.

`ManagementSchedulerOutcomeMessageHandler` first establishes the original committed
business fact, then confirms its exact durable actual entry. This also recovers
entry when the old registration closed before its in-memory report arrived. It
uses an actually authenticated native worker client. The broker scope
needs genuine application mapping and the exact `OriginalReport` grant; the
native HTTP credential independently needs the original workload authority.
Use `ManagementSchedulerDeliveryAuthority.EventTarget` / `OutcomeTarget` for the
existing exact resource grammar. Executor data in the message supplies no caller
or permit. A mismatched or unconfirmed receipt leaves inbox responsibility
unsettled; retries retain the same message and report identities.
Checkpoint progress confirms entry then progress. Under the existing exact
original-report grant, a closed session's historical facts can recover entry
accounting and latest bounded progress without restoring Running or current
ownership. Global business uncertainty and actual cleanup remain unchanged;
newer accepted observations and ordinary progress coalescing are preserved.

Use a separately selected Management delivery receiver. The producer's existing
committed-outbox publisher remains available when its new Jobs admission closes;
an independently managed receiver still obeys ordinary Messaging admission. No
global continuing-delivery bypass is installed. Real callback and scope cleanup
remain sequence 4 for an opted-in attempt; the unselected adapter retains its
sequence-3 default. Delayed entry/business/cleanup preserve newer accepted
progress and original committed facts, and entry accounting changes only once.
The native SDK accepts an exact late entry-2 or actual cleanup-4 receipt against
a higher retained sequence without re-entering work or replacing retained facts.
An obsolete progress sample may likewise confirm a higher sequence only as a
replay; current transport cleanup and all receipt identity checks still apply.
The optional `CallbackEntered` fact preserves older omitted records as unknown.
Actual entry or a real settled `true` observation counts that original business
start once; only the entry report supplies its invocation timestamp. A settled
`false` requires a genuine no-entry, not-committed result. Until those facts
arrive, existing execution and continuation records reserve possible starts
within the same hard 16-start ceiling. Unresolved capacity is deferred with
`management.scheduler.capacity_exceeded`; 16 established actual starts instead
report `management.scheduler.business_attempts_exhausted`. Recovery records
consume no business-start slot. No observation resets earlier consumption.
A later authorized entry observation can refine an older settled record whose
entry fact was omitted. It preserves the accepted business result, progress,
cleanup, waiting state and retry time. A no-entry claim cannot contradict a
recorded invocation or an established original-effect producer; an entry claim
does not invent an invocation timestamp.
`Attempt.Progress` returns the latest bounded accepted sample with an omitted
unknown total, independently of outcome and cleanup. WORK-169's focused native
checks passed real durable ingress, original outcome/progress staging, graceful
finite/continuous drain and forced-producer recovery with a distinct compiled
worker. Its compact current result is
`.cis/local/scheduler-intake/work169-final-results-20261128.json`; retained failed
batches and local-provider limits remain explicit. Authored adapters alone
establish no provider pass.

Selected native administration exposes the fixed Trigger/Task reads, create,
replace, state and whole-Task preview routes plus the two exact definition reads.
Trigger/Task lists authorize candidate objects before reading their bodies or
admitting visible bytes. A hidden oversized retained object cannot consume a
visible page or appear in its cursor. The existing native cursor binds the full
validated claim set; a changed credential scope requires a new page walk.

Optional `Actions` on Trigger, Task and Run responses use the existing finite
administrative-action items. `Supported` describes a real installed operation;
`Allowed` combines current same-resource native authority and known state
eligibility. They are advisory response projections and are never stored in the
original definition or result. A missing list leaves eligibility unknown. Manual
and cancellation need their exact request capability plus
`management.scheduler.operations.read`; original lookup independently needs only
the current recovery grant on that same Task or Run. An unrelated object's grant
cannot satisfy the bundle. Submission, replay and lookup recheck current authority
after awaited native work. Older optional backends advertise no additive support
unless they explicitly implement it, and complete discovery reflects that actual
companion rather than every operation named by the portable model.

