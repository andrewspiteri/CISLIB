# CountryData managed Scheduler opt-in

The maintained CountryData service remains unmanaged and database-free by default.
`CountryScheduler.Configure` explicitly selects one existing native Management
bootstrap, the existing Jobs runtime and the optional managed worker. Its passive
`CustomerDormancySettings` root has no database, credential or background activity.
The existing `AddCountryMaintenanceJobs` recipe and disabled maintenance defaults
remain available independently.

```csharp
using CIS.Examples.CountryData;
using CIS.Examples.CountryData.Coordination;
using CIS.Hosting;
using CIS.Management;

await using CISApplication app = CountryApplication.CreateService(args, builder =>
{
    builder.TypeManager = new(typeof(CountryApplication).Assembly);
    // Supply the actual native credentials, transaction providers, Operations
    // journal/definitions, Coordination provider/targets, workload scopes,
    // ICustomerDormancySchedulerWork and Messaging store/transport here.
    CountryCentralConfiguration.Configure(builder, central, TimeSpan.FromSeconds(5));
    CountryScheduler.Configure(builder, central, scheduler, TimeSpan.FromSeconds(5), enabled: true);
});
await app.StartAsync(cancellationToken);
```

`central` is the independently supplied
`CISApplicationCentralConfigurationOptions`. `scheduler` is a dedicated
`ManagementSchedulerClientOptions` alias on the same trusted endpoint, registered
with its real native authentication in the preparation's final-services callback.
The same preparation owns the two bootstrap aliases. No configuration payload can
replace their trust or credentials. The `CountryCentralConfiguration` line is
optional: call it first, with that same `central` instance, when `country.settings`
should also be centrally enrolled. The Scheduler helper preserves prior stores,
factories, validators and enrollments; it does not enroll CountrySettings itself.
Deploy the real Type Manager inventory with `CIS.CountryData`.

## Installed Job, settings and two sources

The same explicit recipe can additionally select the real local catalogue refresh
with `CountryScheduler.Configure(..., includeCacheRefresh: true)`. The ordinary
tutorial and existing dormancy-only selection stay unchanged. Trusted metadata
comes from `CountryCacheRefreshScheduler.Definition(application)` and the actual
Jobs binding from `Binding()`. Its key is
`[application,"job","country-catalogue","countries.refresh","1"]`, resource
`country-cache`, with typed input `{"Reason":"Morning cache refresh"}`.
Its separately enrolled HotReload settings use `country.cache-refresh.settings`,
schema `"1"`, and `{"ExecutionTimeoutSeconds":30}`. The duration form declares
seconds; the captured value must be from 1 through 300. That deadline cancels and
joins the actual `CountryCatalog.OnElapsedAsync` call using the existing clock.
The ordinary HTTP request timeout may be tighter, and the catalog's existing
refresh/initial-load behavior is preserved.

This refresh publishes a worker-local in-memory snapshot. It uses no Transactions
commit or Operations journal, declares no durable result/checkpoint/recovery
contract and never reports a fabricated `Committed`. A successful local callback
returns no transaction completion; Scheduler settlement therefore preserves
`unknown` business completion rather than claiming a durable original result.
It proves neither a recoverable database effect nor refreshed caches across the
fleet. The separate dormancy recipe below retains its genuine durable contracts.

Install trusted definitions from `CountryScheduler.JobDefinition(application)` and
`CustomSourceDefinition(application)`. The actual registered handler is
`CustomerDormancyJob`, with exact Job key
`[application,"job","customer-service","customer.dormancy","1"]`. The custom
provider is `customer.dormancy.requested`, in the same execution scope/version.
The separate central calendar provider uses the existing native Management
calendar definition and its own configuration owner. Register each complete
application/environment/issuer/subject/profile binding from the actual native
workload mapping; a display name or reported build is insufficient.

Bind `country.customer-dormancy.settings`, schema `"1"`, to Configuration host
`CIS.CountryData`. Its complete shape is `CountryScheduler.SettingsContract()`:

```json
{"BatchSize":100,"CheckpointBeforeCompletion":false}
```

BatchSize is an integer from 1 through 1000. The helper centrally enrolls this
object with HotReload. Each accepted run keeps its exact release, assignment,
payload and digest; Jobs maps a detached typed capture for that invocation.
Reading or updating the live object does not replace an admitted run's capture.
Use the existing Configuration Save, release/assignment and actual adoption
observations before previewing/activating the Tasks. Publishing values alone does
not mean that the workload applied them.

Create one native calendar Trigger and one configured application Trigger, then
use `CountryScheduler.Tasks` with their exact references and three explicit
settings selections. The returned whole drafts share the same Job. The daily
draft maps `/scheduledAtUtc` through the installed
`cis.scheduler.calendar-local-date/v1` transformation with closed `timeZoneId`
parameters. The requested draft maps the actual event's `PartitionId` and
`InactiveBefore`; its resource is that exact partition. Native preview and
activation apply the existing field, complete-input, source, settings and identity
checks. Save does not activate either Task.

The application custom source uses the public port, without an application timer:

```csharp
var call = await CountryScheduler.SubmitAsync(eventPort, applicationId, triggerId,
    retainedEventId, DateTimeOffset.UtcNow,
    new CustomerDormancyInput("customer-partition", new DateOnly(2026, 11, 28)),
    cancellationToken);
```

Retain that event ID and exact input on a lost reply. Use the existing event
receipt lookup; do not generate another event ID to resolve uncertainty. Calendar
and custom events remain independently owned occurrences, not interchangeable
triggers or local prompts. The worker's bounded rescan handles missing prompts.

## Guarded outcome and explicit continuation

Supply one real `Maintenance` named transaction factory. Install the existing
Operations and Coordination schemas explicitly, and register
`CountryDormancyOperations.Original` and `Prefix` with a trusted
`IOperationScopeResolver` binding the complete customer partition. Supply actual
native workload scopes, exact Job and business resource grants, the RM05 target
resolver/provider/guard and a real `ICustomerDormancySchedulerWork`. A copied
caller identity or lease generation grants no execution authority.

The selected handler runs finite application work in the original RM03
transaction, after the real RM05 guard. It stages a
`ManagementSchedulerOutcomeIntent` on `CountryScheduler.OutcomeRoute` through
the same original transaction's `IMessageOutbox`. Provision that exact outgoing
route and the chosen receiver/permissions separately. Commit, intent delivery,
callback return, execution-scope cleanup and final native report are distinct
facts. The existing RM06 owner must drain before its data source and credentials.

With `CheckpointBeforeCompletion=true`, the first invocation commits only a
finite prefix, its typed `CustomerDormancyCheckpoint` and a progress intent in
the existing named Operations entry `customer.dormancy.prefix`. It returns
Indeterminate without attaching that prefix transaction as the global business
completion. Unknown runs are never automatically re-entered by the worker.

An explicitly authorized recovery owner calls the public handler's
`CreateContinuationAsync` using the existing source and retained capsule. It
requires a fresh authorized typed lookup establishing no original final result,
a committed exact prefix, and the actual native original attempt's confirmed
entry, callback settlement and scope cleanup. A missing, denied, expired,
ambiguous or unsettled result refuses. The next real dispatch still acquires
independent native authority and an RM05 lease. Inside the callback, fresh prefix
bytes, original attempt, cursor and SHA-256 must match the admitted checkpoint
reference before final work. A passive reference alone is insufficient.

This is one application-owned finite continuation contract. It is not a generic
checkpoint service, arbitrary-code resume or automatic unknown-outcome retry.
Recovery role support is declared explicitly; a final typed original result
should be reconciled through the existing terminal-only native path instead of
executing business work again.

## Operator lifecycle and upgrades

Keep finite native Scheduler quota and the existing 64 ordinary plus one
protected terminal record capacity. Account separately for Operations/Messaging
retention, the real business store and their cleanup. An indefinite protected
original receipt is deliberate in this example: retain it while recovery or an
outgoing intent can still reference it; quota/backpressure is preferable to
deleting unresolved responsibility.

Disable a Task or source to close new occurrence admission. Run cancellation is
a request, not proof of callback cessation. Close managed admission and stop the
actual host normally; the Jobs, Heartbeat, Coordination, registration and
Messaging owners join their actual callbacks/scopes before dependencies retire.
During a Management outage, preserve admitted and unknown responsibility; only
fresh control/reconciliation reopens new work.

Deploy compatible exact execution, checkpoint, typed result and settings
contracts before activating a new version. Old capsules keep the original
settings and contracts; a newer registration/build label cannot rewrite them.
For rollback, close admission, drain genuine owners, restore the compatible
binary/configuration selection and observe actual adoption before resuming.
Never reset run IDs, original keys, attempt counts or the Coordination authority
to force compatibility. Use current history/provenance and original result
lookups to resolve uncertain work first.

The existing CommonTesting examples cover the public passive recipe, contracts,
same-bootstrap enrollment and original event submission semantics. The existing
CountryData crash-host/native fixture composes the actual application with the
central calendar, public custom port, guarded typed prefix/final work and a
deliberately mismatched checkpoint refusal. It uses one consumer process;
independent native process handoff/different-build evidence belongs to the
existing Scheduler qualification. Check the current WORK-170 verification record
for executed results rather than treating this guide as a passing native run.
