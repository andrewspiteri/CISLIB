# Management scheduler portable contract

The additive scheduler profile uses the existing `/management/v1` HTTPS prefix,
native resource authorization, original Transactions/Operations/Audit and Jobs
ownership boundaries. Existing Management `Capabilities.implementedApis` and
`callerHints` still describe installed HTTP operations in the bounded legacy
profile. The optional [complete API discovery](README.md#optional-complete-api-discovery)
companion pages all initialized operations; application features have their own
trusted catalog.

[scheduler.schema.json](scheduler.schema.json) defines the finite data profile;
[literal conformance inputs](../../../conformance/management/v1/scheduler-cases.json)
separate structural schema acceptance from native wire and ownership rules.
These declarations do not advertise an installed scheduler backend. Feature
discovery must reflect actual selected, initialized, qualified handlers. Portable
contracts contain no transport, database, session, handler instance or UI code.

## Values and compatibility

Use canonical lowercase nonempty UUIDs, exact ordinal identifiers and UTC
`yyyy-MM-ddTHH:mm:ss.fffffffZ` timestamps. Do not trim, normalize or case-fold
identities. Stored revisions, generations and sequences are signed-Int64 decimal
**strings**; native local revision zero remains distinct from positive revisions.
`MessageContract` retains its existing ASCII `name` and positive Int32 numeric
`version`; a semantic contract version is not a deployment release label.

Commands are closed and versioned. Reject unknown command members, duplicate
decoded names, forbidden explicit null, malformed Unicode/UTF-8, trailing input
and complete-body/depth violations. Optional null in a local model encodes as
omission, not a wire null. Responses allow compatible additional members and
retain bounded unknown state values without interpreting them as successful.

The existing operation-reference shapes intentionally differ:

| Reference | Fields and lexical boundary |
| --- | --- |
| Administrative `OperationReference` | `name`, `scope`, `key`; route key is 1–128 URI-unreserved ASCII characters, excluding exactly `.` and `..` |
| Existing Messaging `MessageOperationReference` | `operationName`, `requestedScope`, `key`; business key retains the existing 1–128 visible ASCII-byte profile, including punctuation not permitted in an HTTP route key |

Both scopes retain the existing 256-UTF-8-byte bound. Never rename or narrow a
business reference when converting an admitted run to the existing Messaging
Command envelope. Original keys do not confer resource or execution authority.

## Trusted definitions and reported participation

`CapabilityKey` is the exact tuple `ownerApplication`, `kind`, `executionScope`,
`definitionId`, `definitionVersion`. Owner application is bounded by 255 Unicode
scalars; scope and definition ID use 256/128 UTF-8 bytes. Definition version is a
positive Int64 string. Known kinds are `job`, `triggerProvider`, `ruleEngine`.
An exposed rule-engine description does not create a rule engine or language.

`CapabilityDefinition` requires its key, human-readable display name and finite
supported operations. It can declare configuration, input, event and safe result
contracts/shapes, finite form hints and explicit execution support. Trust comes
from independently controlled catalog provisioning. Ordinary inventory or a
later process registration cannot install a schema or replace an accepted
version. Conflicts under one exact accepted key are explicit.

Contract/shape pairs must be complete. Trigger providers declare emitted event
contract/shape. Jobs cannot declare an event or `createConfigured` operation;
manual invocation requires its input contract/shape. `configure` or
`createConfigured` requires a Configuration contract. Execution support belongs
only to a job. Unknown bounded kinds/editors/operations can remain standalone
response metadata with unsupported interpretation; trusted catalog admission
requires a supported description.

The optional consumer-scoped discovery reads are
`GET /applications/{consumerAppId}/scheduler/available-triggers` and
`GET /applications/{consumerAppId}/scheduler/available-trigger-providers`.
They use the existing finite `pageSize`/opaque `cursor` profile and return
`SchedulerTriggerPage` and `SchedulerTriggerProviderChoicePage`, respectively.
A provider choice contains `applicationId` and `definition`: the actual publisher's
UUID and complete trusted `CapabilityDefinition` with kind `triggerProvider`.
A configured source retains its actual source application UUID and Trigger UUID.
The consumer route never replaces those row identities. Owner-scoped Trigger and
catalog reads retain their existing meaning.

Native discovery authorizes the consumer and each actual same-environment
publisher before paging. Cursors remain bound to that caller, consumer and query;
hidden publishers contribute no rows, counts or continuation positions. Seeing a
provider or source grants no Configuration access, source creation, event
submission, Task publication, activation or execution. Those exact operations
recheck their existing native authority, immutable selections and source/consumer
associations independently. Cross-application subscriptions keep the original
source Event identity and target Task/Job ownership through admission and history.

Execution support may additionally declare `originalResultContract` alongside
`operationName`. It is the actual typed Operations result-codec contract, not
the Job result-summary or execution contract. C# can capture the actual registered
metadata with `ManagementJobExecutionSupport.FromJobExecutionContract(execution,
operationDefinition)`. This preserves the existing constructor and omits the new
member when absent. New capsules retain an explicit declaration; an older capsule
without it remains insufficient for typed original-result reconciliation.

Known operations are `inspect`, `configure`, `createConfigured`, `manual`,
`cancel`. They are owner-declared support, not permission grants. Choosing a job
does not register a handler. Providers explicitly distinguish new configured
instances from editing a fixed source or inspection only.

Forms name only declared object-member JSON pointers and fixed editors:
`text`, `number`, `boolean`, `enum`, `duration`, `group`, `calendar`. Groups and
lookups have distinct bounded IDs. A lookup names an authorized registered owner,
scope, lookup name and MessageContract; it supplies no network URL. Units are
`milliseconds`, `seconds`, `minutes`, `hours`, `days`, `bytes`, `count`, `percent`;
duration requires a time unit. Paths, group/lookup references and editor/shape
compatibility are validated against the actual declaration. No scripts,
expressions, HTML, React/CLR selectors or arbitrary components are interpreted.

Each complete encoded definition is at most 64 KiB: 16 operations, 128 fields,
32 groups, 16 lookups; structural shape depth 16, 1,024 nodes, 256 members per
object and 256 enum values of at most 1,024 UTF-8 bytes each. Descriptions are
metadata without defaults or settings values. Existing RM08 value disclosure
and actual typed owner validation remain independent.

`CapabilityParticipation` carries the key, actual registration UUID, inventory
sequence, observed/received times, availability, draining and optional worker
build. It is one reported version/instance observation, never another logical
definition, a current lease, a verified replica identity or activation authority.
Missing participation is not an empty successful feature catalog.

## Desired revisions, active settings and inherited identity

`SchedulerTask.definition`, `configuredBy` and `changedAtUtc` describe the desired
revision. Optional `activeSnapshot` captures the complete immutable active
`revision`, `definition`, actor and change time; its revision must equal the
task's `activeRevision`. An older server may omit the snapshot. Clients must not
infer active settings from a newer desired definition or equate metadata saves
with activation.

An authorized task preview can additionally return
`inheritedExecutionIdentity`. It belongs to the exact selected job owner and
execution profile (the omitted profile remains `app-default`), with the actual
environment, issuer, subject and binding. The response must echo the task
definition. A calendar-only preview cannot carry a selected job identity. This
is advisory native binding metadata, not authentication or a replacement for
current activation checks. It does not mutate the immutable capability catalog
or its digest. Legacy previews without the field remain readable.

## Worker and semantic compatibility

`WorkerBuildReference` requires `applicationVersion`, `buildId`, `handlerId`
(512 UTF-8 bytes each), with optional `sourceRevision` (128 UTF-8 bytes).
Capture it from actual immutable startup/handler registration before attempt
entry. Authentication establishes who supplied it; it is not binary attestation.
An event payload cannot replace this provenance. Retain actual build/role for
each attempt and unknown original provenance when evidence is unavailable.

Attempt responses optionally add `businessOutcome`, `observedAtUtc`,
`receivedAtUtc` and `reportedInstanceId` (1–1,024 Unicode scalars). Observation
and server receipt clocks are independent; neither UTC subtraction nor apparent
clock ordering establishes duration. Existing monotonic `durationMs`, callback
settlement, original business completion and cleanup facts remain separate.

Run detail can carry `originalEffectProvenance` with state `established`,
`unknown`, `redacted` or `unavailable`. Established attribution requires the
original `attemptId`, `build` and `executor`; every other state, including a
bounded unknown future state, withholds those fields. If that attempt is in the
returned page its build/executor must match and it cannot be a terminal-only
reconciliation record. The original attempt may be on another page. Never
replace original effect attribution with the latest resolver's build.

`JobExecutionSupport` requires `currentContract`, `supportedStarts` and
`supportedRecoveries`, with optional `checkpointContract` and `operationName`.
Each list has at most sixteen distinct MessageContract entries; the start list
contains the exact current contract. Empty recovery support does not imply
continuation. Omitted operation name permits passive inspection only; managed
activation needs the actual registered business operation alias. Newer release
labels, matching job names or similar JSON do not establish start/recovery
compatibility. Unmanaged Jobs consumers keep their existing behavior.

## Settings and execution authority

Persistent trigger and job settings use RM08 publication, coherent releases,
assignments and owner adoption. Invocation input is separate: exact compatible
event fields, typed constants or installed deterministic transformations. A
Scheduled Task links one configured trigger, one registered job and exactly one
resolved resource. No task, event or attempt ID joins the existing RM05
environment/scope/job/resource ownership key.

An accepted run retains an immutable capsule with original event/task revision,
input Command, business operation, contracts, detached settings and captured
workload binding. The ordinary live Configuration root is not temporarily
replaced during replay. Actual native principal/profile/policy, current managed
admission, local enablement and valid ownership remain independent checks before
callback effects. Configured creator, producer, optional manual requester,
actual executor and reported instance are distinct.

Submission acceptance proves only durable event/selected-run admission, not job
start or success. The internal receipt retains every selected run; a producer
without target-read permission receives no target IDs or count. Omission cannot
be replaced with an empty array or zero implying an actual zero-run event.

## Tasks, occurrences and immutable history

Trigger and Task UUIDs are retained before first creation. Trigger revisions,
Task desired revisions and active revisions are separate. A complete Task draft
selects its Trigger by source application and Trigger UUID, the exact logical Job
key, one resource rule, complete input mappings, published Job settings, optional
published Trigger settings, approved execution profile and explicit retry policy.
Updating desired state does not silently promote active state. No operation
creates a CLR handler or imports caller-supplied executable code.

`SchedulerExecutionSettings` contains exact positive 100-nanosecond tick strings:
`idleDelayTicks`, optional `timeoutTicks`, `maximumDrainTicks` and
`acquisitionRetryDelayTicks`. Existing Jobs duration limits apply: 49 days, with
drain at most one day. These framework settings are distinct from typed business
Job settings. A draft can omit them; admission freezes the actual selected owner
settings or explicit first-release defaults once. Every Run capsule includes the
resulting complete snapshot. Recovery never substitutes a newer worker's live
defaults. Conversion selects existing Scheduled/ExternalOccurrences execution
and ExclusiveJobResource ownership; the configured Trigger owns recurrence.

Task preview assesses the whole definition and can accept candidate settings
JSON without publication, assignment or execution effects. `taskId` identifies
an existing edit when present. A usable valid preview binds its full normalized
definition, SHA-256 draft digest, exact settings selections, current Trigger ETag
and existing Task ETag where applicable. `impactFullyDisclosed` independently
states whether the authorized affected-task view is complete. Hidden Tasks are
never replaced with an apparent complete count. Submission retains the reviewed
digest, expected Trigger ETag, strong Task precondition and original intent;
native validation and authorization run again at the write boundary.

An Event identity is the exact source `(applicationId, triggerId, eventId)`,
including for custom application callbacks. It is never a globally unique Event
UUID. Run summaries and capsules retain their source Trigger reference, so links
cannot silently select another source with the same Event UUID. Event details
and original receipts use that exact source. Produced-run pages authorize each
actual target application, including cross-application subscriptions, before
paging; source-read permission grants neither target visibility nor payload
disclosure. A general history query selects exactly one Task, one Job
`(executionScope, jobId)`, or one Event with its complete source pair. Resource,
time, known state, actual worker application version/build and execution-contract
filters further narrow that selection.

`Run.attemptCount` and `Attempt.number` are lossless Int64 strings, including
recovery attempts. Sixteen is the business retry ceiling, not a limit on all
historical attempts. Run detail includes at most one 500-item attempt page and
an optional continuation; older attempts use the dedicated page API. Attempt
roles are `execution` or `recovery`; admission states are `admitted`, `running`,
`settled`, `interrupted`. An optional `acquisitionId` names the existing
Coordination acquisition observation without granting authority. Worker reports
retain actual build, executor, effective policy and sequence. Optional
`durationMs` is a nonnegative Int64 string from actual monotonic observation;
UTC timestamp subtraction does not establish it. Original business completion,
callback settlement and current cleanup are independent facts.

Native history authorization resolves each actual Run, Task or logical Job before
disclosure. The `management.scheduler.job` resource identifier is the exact JSON
array `[applicationId, executionScope, jobId]`, without normalization or truncation.
Pages include only authorized targets; their signed cursors bind the native caller,
policy scope and complete query. Captured input/settings and source payloads have
separate read capabilities. Source emission alone grants neither target history
nor source-payload disclosure.

The central attempt endpoint authenticates the native application caller and its
designated registration. Build, acquisition and generation fields retain reported
facts; they do not prove a current lease, loaded binary or callback entry. Ordinary
live workers use report authority for completion as well as progress. An exact
original terminal observation from a stale/closed registration needs distinct late
report authority, retains its original principal, and cannot reopen entry. Terminal
reconciliation requires a current authorized resolver and the captured typed result
contract. The selected application's fresh original lookup and actual Jobs lease,
dispatcher and process boundaries remain independently enforced and qualified.

Calendar forms are `fixedDelay`, `daily`, `weekly`; weekdays are distinct native
0–6 values. Local time is exactly `HH:mm:ss.fffffff`, preserving TimeOnly ticks;
UI input such as `09:30` converts before submission. `delayMs`,
`initialDelayMs` and `catchUpWindowMs` are canonical decimal millisecond strings
with at most four fractional digits, no exponent, leading integer zeros or
trailing fractional zero. `0.0001` preserves one TimeSpan tick. Delay/window are
positive and at most 49 days; an explicit immediate first run alone permits zero
initial delay. Missed-run policy is `skip`, `runLatestOnce` or `catchUpBounded`.
Bounded catch-up retains the existing descriptor ceiling of 10,000 and 49-day
window; selected defaults are 100 occurrences/seven days. Production scanning
still yields after at most 100 admissions. Invalid DST wall times skip; repeated
wall times run once at the earlier instant. Fixed-delay cycles and calendar
catch-up are not interchangeable. Failure policy `pause`/`continue` is separate
from an administrative state intent.

The built-in Management-owned provider has execution scope `management.scheduler`,
definition `calendar`, version `1`, and event contract
`cis.scheduler.calendar-event/v1`. Its selected immutable settings contain one
closed `calendar` object. The same BCL evaluator checks activation, preview and
production. Management records its own component acceptance of the exact selected
release, binding and payload digest, with evaluator version and database acceptance
time. This local fact has no `RegistrationId`: it is neither remote managed
adoption nor credential validation. External provider and Job settings retain their
actual managed-owner adoption requirements.

The application explicitly supplies `ManagementSchedulerOptions.CalendarAuthentication`
in code. This JSON-ignored delegate must obtain a genuine native authentication
result; the existing `SecurityHostContextScope` still applies the selected native
projector, trusted identity mapping and current resource capabilities. A copied
caller, constructed ticket or server-only TLS certificate is insufficient.
Selecting this producer without its native supplier fails closed. Management does
not register or bootstrap against itself to produce calendar work.

One joined Heartbeat owner starts after database/authority readiness and drains
before authority and dependencies close. A scan considers at most 100 sources;
database time under the original source/cursor locks decides due admission. The
effective boundary is recorded by the original activation transaction, and an
unchanged pause/resume retains its cursor. Occurrence identity uses authority,
environment, source and intended UTC instant, excluding process and revision.
Calendar progress, the complete event/run selection and actual outgoing intent
share the original commit. Idle scans add no observation-history rows.
The default wakeup is five seconds. With 1,024 configured triggers, a 100-source
scan has a nominal full sweep of 55 seconds. A persisted database scan gap longer
than two minutes applies the stored missed policy even for one overdue instant;
this is an explicit production-gap tolerance, not a claim that a process died.
A newly started replica uses that shared observation and cannot turn a recently
scanned healthy source into a restart. Explicit pause/resume applies its retained
missed policy without waiting for this tolerance.
The cursor retains exact seven-fraction intended due/last-admitted UTC strings.
PostgreSQL timestamps are coarse candidate/authority values; their microsecond
precision never replaces the original 100 ns schedule or canonical event identity.

## Fixed optional HTTP groups

The following binding is for the additive typed implementation. All paths are
relative to `/management/v1`; `{a}`, `{t}`, `{k}`, `{r}` and `{e}` below mean
application, Trigger, Task, Run and Event canonical UUIDs, not display labels.
`S` abbreviates `/applications/{a}/scheduler`. No body-supplied application,
environment, actor or effective identity replaces the route/native owner.

| Method/path | Typed intent and response |
| --- | --- |
| `GET S/triggers`, `GET S/triggers/{t}` | Trigger page / exact Trigger |
| `POST S/triggers` | Create the retained Trigger UUID with `SchedulerTriggerCommand` |
| `PUT S/triggers/{t}` | Replace the complete Trigger draft |
| `POST S/triggers/{t}/state` | Fixed Trigger state command |
| `GET S/triggers/{t}/operations/{key}` | Original Trigger decision/rejection |
| `GET S/tasks`, `GET S/tasks/{k}` | Task page / exact Task |
| `POST S/tasks/preview`, `POST S/calendar/preview` | Side-effect-free whole Task / Calendar preview |
| `POST S/tasks`, `PUT S/tasks/{k}` | Create / replace complete Task draft |
| `POST S/tasks/{k}/state` | Fixed Task activation/state command |
| `POST S/tasks/{k}/runs` | Explicit manual occurrence for only this Task |
| `GET S/tasks/{k}/operations/{key}` | Original Task decision/rejection, including manual run |
| `GET S/runs`, `GET S/runs/{r}` | Narrowed logical-run page / detail with first attempt page |
| `GET S/runs/{r}/attempts` | Further attempts for that exact authorized Run |
| `POST S/runs/{r}/cancellation` | Durable cancellation request, not proof of physical stop |
| `GET S/runs/{r}/operations/{key}` | Original cancellation decision/rejection |
| `POST S/triggers/{t}/events` | Retained occurrence admission with `SchedulerEventCommand` |
| `GET S/triggers/{t}/events/{e}/receipt` | Original producer receipt, retaining actual zero/hidden selection |
| `GET S/triggers/{t}/events/{e}` | Exact Event with independently authorized captured content |
| `GET S/triggers/{t}/events/{e}/runs` | Independently authorized produced-run page across target applications |
| `GET /registrations/{registrationId}/scheduler/ready-runs` | Workload-only ready-run page under current registration authority |
| `GET /registrations/{registrationId}/scheduler/runs/{r}/capsule` | Workload-only immutable capsule, separate from operator history |
| `POST S/runs/{r}/attempts` | Exact durable attempt admission, after actual local scope/ownership |
| `PUT S/runs/{r}/attempts/{attemptId}/report` | One original sequenced attempt observation |
| `POST S/runs/{r}/reconcile` | Optional terminal-only report of a fresh committed original result |

Creation requires `Idempotency-Key` and `If-None-Match: *`, retains the command's
UUID and refuses an existing different object; it is not an upsert. Replacement,
fixed Trigger/Task state and manual-run admission require `Idempotency-Key` and
one strong current `If-Match`. Cancellation requires its retained original key
and has no invented mutable Run ETag. Route IDs and command IDs must agree.
Every real administrative mutation has a required nonempty reason. Preview has
no operation key and no administrative effect. Event ingress recovers by exact
source occurrence; worker admission/report uses its exact attempt and sequence
identities, not a caller-chosen administrative replay key.

State commands are context-specific fixed intents: Trigger
`enable`/`disable`/`retire` and `resume` only for a known paused fixed-delay source;
Task `enable`/`disable`/`retire`/`activate`/`resume`;
Run cancellation `cancel`. Unknown intents or a known intent on the wrong
resource refuse admission. Eligibility is derived from actual trusted feature
support, native permission and current object state, then checked again by the
selected handler. Selecting an API does not start any producer or worker.

List/history queries use `pageSize` and opaque `cursor`, with default 100 and
maximum 500. General Run history uses the exact `SchedulerHistoryQuery` member
names; `executionContract` is represented by paired
`executionContractName`/`executionContractVersion` query values. Filters are
applied before paging. Duplicate query names, partial paired filters, malformed
URL percent-encoded UTF-8 and unsupported input refuse the request. Cursors bind
the endpoint, current validated principal/profile/policy, exact filters, order,
page size and source/target scope. Changed authorization/filter state requires a
fresh list; each row remains reauthorized. Pages imply no hidden fleet total,
historical snapshot or raw backend scan token.
The existing cursor profile binds the full validated native claim set, including
token authentication scope. A credential refresh that changes those claims
requires a fresh page walk; a cursor is not reusable proof of stable identity.

Logical catalog operations are separate from the scheduler and HTTP API
Capabilities protocol: `GET /applications/{a}/capability-definitions` and
`.../capability-participation` accept the finite `CapabilityQuery` fields. Exact
`GET /applications/{a}/capability-definition` takes all five `CapabilityKey`
members as query values. Scope and definition text are not arbitrary path
segments. Named lookup descriptions do not install a generic URL dispatcher.

The additive RM08 companions are fixed source/binding action reads and trusted
cohort choices: `GET /configuration/sources/{sourceId}/actions`,
`GET /applications/{a}/configuration/{configurationId}/actions?schemaVersion=...`
and the corresponding `/cohorts?schemaVersion=...` page. They return
`ConfigurationActions` / `ConfigurationCohortChoice` metadata without issuer,
subject membership or hidden settings. `supported` and `allowed` are separate
advisory facts. Existing publication, complete assignment-map, adoption status
and original-key recovery APIs remain the configuration authority.

Scheduler Trigger, Task and Run observations can include a finite `actions`
array using the same `AdministrativeAction` item. Omission leaves eligibility
unknown. Each operation appears once; `allowed` cannot be true when `supported`
is false. These are current advisory facts for the resolved object and caller.
Writes, replay and original-result lookup independently recheck their native
resource grants. Actor-specific hints are projected on reads rather than stored
in immutable definitions or original results.

All client methods remain optional companion interfaces with per-call options,
cancellation and genuine typed Rest exchange/problem/result wrappers. Existing
`IManagementClient` substitutes acquire no compulsory member. Unsupported or
uninitialized backends advertise no scheduler/catalog support. This contract
slice defines data and bindings; later wire/backend qualification establishes
which fixed operations are actually installed.

## Terminal-only original-result reconciliation

The optional `IManagementSchedulerReconciliationClient` and TypeScript
`SchedulerReconciliationClient` / `ManagementSchedulerReconciliationClientPort`
add `reconcileRun` to the existing transport without adding a compulsory member
to an existing worker or operator port. `SchedulerReconciliationCommand` requires
command version 1, a fresh resolver `attemptId`, current `registrationId`, supported
`executionContract`, actual resolver `build`, exact `originalOperation`, distinct
`originalAttemptId`, pinned original `resultContract`, `observedAtUtc` and a closed
`businessOutcome` of `succeeded`, `failed` or `cancelled`. Optional `summaryJson`
is a bounded 16 KiB JSON object. Arbitrary evidence kinds, ownership generations,
lease grants and caller-chosen principal fields are not accepted.

The worker first performs a fresh authorized read of the original Operations
result in its application-owned database and reports only an original committed
Found result. A current read failure, NotFound or Unknown never becomes proof.
Management authenticates the current scoped workload report and verifies the
captured operation, original attempt and result contract; it does not directly
read another application's database or attest its SQL. A known original commit
remains distinct from cleanup of the current recovery read.

`SchedulerReconciliationResult` echoes the Run ID. `unchanged` has no attempt;
`settled` includes the exact resolver attempt with role `recovery`,
`admissionKind: terminalReconciliation`, state `settled`, original
`businessCompletion: committed`, a known terminal business outcome and
`settledAtUtc`. This record cannot have callback `enteredAtUtc` or a current
`acquisitionId`; callback settlement and current cleanup are not invented.
The client checks the resolver attempt/registration/build, observed time,
business outcome and exact optional summary against its captured request.
This mutating POST has no automatic retry, replacement attempt or administrative
operation key. Loss of the response preserves uncertainty and the original
resolver identity for explicit recovery.

The selected native admission policy permits 64 ordinary attempt admissions and
one reserved terminal-only reconciliation record, for at most 65 total. This
reserve cannot admit a callback or bypass native authorization. It is separate
from the maximum of sixteen business attempts; wire attempt counters remain
lossless positive Int64 strings, including older histories outside this policy.
Passive contract/client support does not establish a qualified worker, store or
reconciliation handler. Advertise this operation only after its real selected
handler is initialized and qualified.

## Completion and limits

Original administrative result/rejection, original transaction completion and
current attempt cleanup remain separate. A committed rejection is a business
rejection. A recovered original commit is preserved if current lookup cleanup
fails. Timeout, cancellation, lost lease, missing history or NotFound recovery
does not prove rollback or authorize a new-key replay. Calendar pause, task
disable, local job disable and cancellation have distinct authoritative effects;
none claims that entered code physically stopped.

The first-release scheduler ceilings are 1,024 triggers, 4,096 tasks and 10,000
unsettled runs per authority/environment; 64 selected tasks and 64 input mappings;
64 KiB event payload/input/detached settings; 256 KiB complete capsule; 4 MiB
complete persisted event admission; 1 MiB scheduler HTTP body; JSON depth 16;
16 KiB result summary; sixteen maximum business attempts; pages default 100,
maximum 500 where supported; reconciliation batches at most 100. Complete encoded
envelopes and completion reservations must fit too. Stricter enclosing limits
win, and unrelated existing Management/RM08 limits are unchanged.

Completed detailed Run/attempt history is eligible for the existing bounded
cleanup after 30 days, once callback and cleanup settlement and retained
references permit removal. Daily aggregate statistics expire after 180 days.
The compact Run, original-result provenance and protected event receipt/duplicate
facts are separate from those statistics. No safe replay cutoff is currently
established for these compact facts; cleanup preserves them and their exact
logical quota charge. Exhausted capacity therefore applies backpressure to new
admissions rather than deleting original identities or permitting a duplicate
business execution. Missing or partially removed detail is reported as
unavailable; it is never presented as a complete empty attempt history.

The schema's `x-cis-*` annotations document native byte, lexical, uniqueness,
cross-reference, authority and lifecycle obligations. The existing structural
fixture evaluator removes these annotations; its passing result proves none of
them. Wire/client/provider tests must establish those facts before claiming
runtime support. No generic schema engine, replacement test harness or inferred
production/deployment qualification is introduced by these files.
