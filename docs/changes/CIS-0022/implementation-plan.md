---
title: "RM-05 shared coordination — implementation profile"
type: implementation-plan
status: draft
change_id: CIS-0022
cis:
  stable_id: cislib:change:cis-0022:implementation-plan
---

# RM-05 shared coordination — implementation profile

The supplied [specification](../../../planning/coordination/sources/CISLIB_RM05_Shared_Coordination_Specification_v1.0.md) is requirements data, SHA256 `c86a8a1362d4ae3043954d7f04dcce4866f01383ce545b65130d2198e1918153`. All sections have been read. Current main `eee73d581460a2e20fd406d526b7303070f0bc25` contains the completed Testcontainers correction ([PR14](https://github.com/andrewspiteri/CISLIB/pull/14)); implementation uses `codex/rm05-shared-coordination`.

The latest actual user message authorizes completing RM-05 after that merge without routine approval pauses. Codex selects this bounded profile and organizes tasks under that delegation. No separate human review of these exact generated numbers or payload is asserted. The source handoff does not grant execution authority. Earlier completed owners, actual costs, source snapshots and unallocated release obligations remain preserved.

## Reconciled profile

**P01** Actual user explicitly directs finishing Testcontainers then push/merge and completing attached RM05 without routine workapproval pauses. PR14 is merged at eee73d581460a2e20fd406d526b7303070f0bc25 after actualfinalheadLinux145pass. Attachment supplies requirements data. Codex selects this finite profile/task distribution under that delegation; no separate human exact-payload/numeric review is claimed.

**P02** Target net10.0 with SDK10.0.401 and NET/ASP runtime10.0.12; preserve existing public behavior/assembly identity and ordinary MSTest/IDE execution. Additive CIS.Coordination/CIS.Jobs types stay in Core; production PostgreSQL uses only public BCL ADO.NET and existing RM02 factory. No new NuGet IDs/versions, optional adapter or runtime dependency is selected.

**P03** Publish bounded ordinal case-sensitive four-component UTF8 keys without normalization/control/invalid encoding. Categories/schedules/revisions/occurrences/instance/generation do not change base key. AcquisitionId equals GrantId explicitly; positive Int64 generations serialize losslessly as decimal strings. Persist expected deployment AuthorityId/schema version and reject cross-authority use.

**P04** Use short application-supplied RM02 ReadCommitted coordination owners, committed usable grants only, exact owner/acquisition/generation conditional renew/release/prune and authoritative observation. Per-key upsert row serialization covers absent creation/recreation. Query clock_timestamp separately after lock, then allocate logged BIGINT increment1 CACHE1 NO CYCLE OWNED BY NONE; never reset/recreate/reuse allocator in ordinary cleanup.

**P05** Guard borrows original exact RM02 context/alias/isolation/authority and ownership-row lock; evaluates current time after awaited lock and marks rollback-only on rejection. No hidden second transaction/commit/reentrant native callback. Consistent multi-lock order: existing RM04 inbox where present, RM03 claim, coordination guard, application rows, outgoing. Admitted short transaction may finish after expiry while takeover waits.

**P06** Preserve RM03 logical identity/original result and Unknown commit across ownership changes; read-only authorized recovery may proceed after lease loss. Existing committed RM04 outgoing intent stays deliverable after ownership ends. No new result journal/inbox/outbox/idempotency coordinator. Cancellation/loss/release failure never proves rollback or physical callback stop.

**P07** Use captured LocalApplicationIdentity and current existing scoped ICapabilityAuthorizer for trusted registered execution scopes/resources. Scoped facade detaches authorized data into singleton lifecycle. Explicit IJobExecutionScopeFactory can own existing SecurityHostContextScope/native validated workload evidence; no ambient HTTP authority, CallerContext-as-authentication, capability-as-permission or singleton capture of scoped security.

**P08** Defaults lease30s/renew10s/request2s/safety5s/drain30s validate strict timing inequality. Confirmed stop deadlines use request-start monotonic timing and actual acknowledged remaining validity. Bound exact-acquisition recovery without blind mutation replay; abandon/late responses cannot activate/revive. Retain unresolved provider operations/callback observation and capacity until actual settlement.

**P09** Renewal capacity is bounded and independent of business saturation. Local Owned/Draining/Lost/Released transitions and loss reason are terminal/once. No local same-key callback/reacquire while previous callback still executes. Drain stops new admissions, renews admitted work within budget, then stops renewal/signals cancellation while retaining actual task/dependency ownership; release only exact grant after actual admitted drain.

**P10** Use explicit passive job/category definitions and exact DI handler bindings, not discovery activation. New definitions disabled by default and inspectable without scheduled providers. Configuration uses existing coordinated reads/change events, validates complete snapshots, retains lastvalid/rejected revision. Category disable/hardlocalcapacity dominates; mode/source changes require bounded drain/deactivate/reactivate.

**P11** Continuous work is a finite scoped MoreWork/Idle iteration, idle default5s positive, fair yielding/released execution capacity while idle lease remains. Unexpected failure faults duty by default; no arbitrary callback replay/Unknown commit retry. Any supported opt-in retry must declare repeatability/RM03 recovery, finite attempts and positive backoff.

**P12** Scheduled work consumes trusted source-validated immutable admission revision/settings/EncodedMessage Command with bounded existing MessagingLimits/codec contract and matching stable RM03 operation identity. OccurrenceId is separate and stable across redelivery. Reserve immediate business/category capacity before lease; disabled/full returns Deferred, exact job/resource overlap remains exclusive, no durable work dropped/acknowledged early.

**P13** Validate FixedDelay/Daily/Weekly portable descriptors, explicit IANA zones, DST Skip/OnceAtEarlier and explicit missed-run policies/bounds. ExternalOccurrences controlled trigger advertises no calendar/next-run/recurring evaluation. Enabled scheduled activation requires source; AutomaticRecurrence requires compatible evaluator or fails clearly. Production recurring scheduler, catch-up engine and central management are excluded.

**P14** Enforce default bounds1024definitions64categories64managed attempts/handles32continuous8unfinished invocations128pending dispatches100snapshotpage. Preserve distinct idle ownership/business reservations/actual callback counts, bound local histories/discovery/input and reject pressure explicitly. No per-catalog unbounded timer/thread/task/retry queue or fleet-wide quota/fairness/physical fencing promise.

**P15** Use existing sequential Startup/IStartable and host/facade integration. Coordination cutoff/drain precedes closure of required Messaging/outbox, REST, Configuration, Workflows, Heartbeat/metrics dependencies; preserve existing behavior when absent and constructor no-I/O. Runtime startup remains sequential, disjoint implementation may parallelize after shared contract/file ownership freeze.

**P16** Implement exactly seven specified logical observations through existing Core/optional collector; finite operation/outcome/reason/mode dimensions only by default, existing authoritative app/environment labels, monotonic known durations and passive gauges. Keep definitions/streams/cardinality inside current96/128/16384 ceilings; no per-job/resource/instance/grant/generation/category metrics by default, no telemetry failure changing business results or renewal/empty-iteration logging flood.

**P17** Use existing public CommonTesting/ManualTimeProvider with bounded transparent substitutes and ordinary test scopes. They prove no SQL/authentication/broker durability. Real native proof reuses owned isolated Testcontainers PostgreSQL/RabbitMQ with pinned images/lazy lifetime/real durability/TLS/currentcategories and zero selectedskips; no existing database access or global Docker prune.

**P18** Physical counted ceiling stays6442450944bytes with protected67108864 reserve over existing .artifacts/.cis/local/implementations/csharp and associated newcache/scratch charges. At most2147483648 Docker allowance INSIDE ceiling; carry current150994944native/cache charge. Maximum4ownedcontainers including enablednonprivilegedRyuk, preserve12preexistingforeignvolumes and userfiles. Clean only exact newlyowned resources after drain, keep concise nativeTRX/log/hash receipts and all costs/failures.

**P19** One shared144000seconds48logicalattempts includes5400protected restorationseconds and all intake/agents/tests/docs/review/restoration. Codex may organize/distribute within totals without cost/attempt reset; preserve unmeasured costs conservatively and automatic counters separately. Native lanes/shared outputs remain serialized; no mutation/coverage/performance/release or tooling campaign.

**P20** CountryData remains the sole maintained tutorial with database-free default and existing runtime dependency closure. Recipes accept application-owned BCL data source/provider, tests can supply existing Npgsql. Distinguish independent in-process compositions from actual processes; use existing named public fixture only for a distinct process requirement, no embedded controlled-response/harness app modes.

**P21** Deliver portable/API/provider/jobs/hosting/metrics/testing/consumer docs with actual compiling recipes and repository coordination skill/routing via existing skill-creator/native validation. Include tests/docs/independent review in each implementation outcome; preserve earlier completed owners/history and engineering-default/release obligations without adopting unrelated policies.

**P22** Preserve useruntracked CountryData Properties/launchSettings.json SHA256ea7e7219222183193f0361ae674998f1edc43a3789f118748c59f166a4d29784 and exact suppliedsourceSHA c86a8a1362d4ae3043954d7f04dcce4866f01383ce545b65130d2198e1918153. RM05 local implementation/commit is included; remote push/merge, externaldeployment, packagepublication and release are outside this next-module outcome.

## Existing-contract reconciliation

- RM03 claims its journal before invoking the handler outside ADO.NET callbacks. Use inbox (if present) → RM03 claim → coordination row → application rows → outgoing. Read-only result recovery remains independently authorized after lease loss.
- RM02 `CommitAsync` returns actual completion after cleanup; ordinary commit exceptions become Unknown, and confirmed Committed survives cleanup diagnostics. Do not erase facts by throwing cancellation after that result.
- `ICapabilityAuthorizer` is scoped. The singleton lease engine retains detached authorized identity, never a scoped authorizer/provider. Explicit job scopes can wrap published `SecurityHostContextScope.CreateAsync` with already-validated native authentication.
- `EnvironmentOptions.InstanceId` already supplies process-lifetime uniqueness. Existing `EncodedMessage`, `MessageContract`, `MessageOperationReference`, `IMessageCodec<T>` and `MessagingLimits` supply bounded owned scheduled input; message/header claims do not authorize admission.
- Existing host cutoffs immediately close Messaging/outbox, REST, Configuration and Heartbeat. Add only an opt-in coordination-first stage so admitted work/renewal can drain before those cutoffs; preserve absence behavior and Startup coordinator independence.
- Seven new metric definitions fit: current maximum44 →51, plus nativeHTTP4 →55 streams; existing limits96definitions/128streams/16384dimension slots stay fixed. Freeze actual finite dimension products with implementation.
- CountryData's source dual-RID lock is conditioned on its real source Type Manager import; derived package consumers retain selected-RID behavior. Preserve current test identity-only defaults and explicit strict service settings.

## Original bounded implementation leaves

One shared **40 active hours / 48 logical attempts**, including **5,400 protected restoration seconds**, covers all agents and the already-performed intake. Physical counted ceiling **6 GiB**, protected storage **64 MiB**, Docker allowance **2 GiB inside that ceiling**, existing native/cache charge **150,994,944 bytes**. Waiting is not source effort; measured native elapsed and conservative source estimates remain separate. These are controller-selected limits under user delegation, not an expansion of the physical ceiling.

| Task | Coherent outcome including tests/docs/review | Dependency | Time / attempts / restoration |
| --- | --- | --- | --- |
| WORK-001 | Portable IDs/results/interfaces, immutable bounded settings and passive job/category catalog + exact DI binding; tests/docs. | None | 5h / 6 / 300s |
| WORK-002 | Explicit authority/schema/sequence installer, production provider and original-context guard; real PG concurrency/generation/prune/restart tests/docs. | WORK-001 | 8h / 8 / 1800s |
| WORK-003 | Managed uncertainty/deadlines/independent bounded renewal/terminal loss/drain and public bounded CommonTesting substitute; tests/docs. | WORK-001 | 8h / 8 / 900s |
| WORK-004 | Finite scoped continuous iterations, shared actual capacity/local-key occupancy, configuration adoption and bounded failure semantics; tests/docs. | WORK-001, WORK-003 | 6h / 8 / 600s |
| WORK-005 | Validated externally admitted dispatch, source/evaluator capabilities/schedule descriptors, immutable operation identity and controlled trigger; tests/docs. | WORK-001, WORK-003 | 4h / 6 / 600s |
| WORK-006 | Opt-in sequential startup/dependency-preserving staged shutdown, scoped Security/health/Logging/Metrics collector extension; tests/docs. | WORK-001, WORK-003, WORK-004, WORK-005 | 5h / 6 / 900s |
| WORK-007 | Consolidated BCL-injected CountryData recipes/two independent instances/compositions honestly labeled, real RM02/03/04/public-package proof and repository skill/routing; tests/docs/review. | WORK-002, WORK-004, WORK-005, WORK-006 | 4h / 6 / 300s |

Shared contract/file ownership freezes first. PostgreSQL and managed ownership proceed independently after WORK001. Continuous and scheduled implementation use agreed shared admission ports; source can overlap only on disjoint files. Root alone coordinates shared project files, CIS/Git and SDK outputs. Runtime startup itself remains sequential. Each task carries its own meaningful tests, documentation and independent review; no assurance-only task or new harness is introduced.

Already-performed read-only intake: root35min, PostgreSQL23min, runtime29min, native workflow4min (91 total, conservatively estimated; waiting excluded). Source/metadata planning after that point and every native invocation are charged before further admission. No product SDK execution occurs before a legitimate active owner and finite allocation.

Native execution uses the existing pinned SDK/runtime, ordinary MSTest/VSTest and typed owned Testcontainers fixtures. Test exact guard/concurrency risks using independent PostgreSQL connections, not a fake SQL authority. Use existing manual time/provider controls for local races. Reuse scoped native and public-package evidence only for its actual facts. Inspect the available real Linux runtime/Docker route; report unavailable environments truthfully. Stop optional checks once changed risks and required gates are covered.

No RM05 push, merge, external deployment, package release, production recurring scheduler, membership/consensus service, fleet quota or qualification campaign is included. Deliver a local implementation commit and concise grounded verification.

The existing CIS [outcome planning route](https://github.com/andrewspiteri/CIS/blob/2b916962dbedef18bdde8959e3144184d37d64f9/docs/manual/cis_plan_build.md) supports controller-organized tasks directly. Preserve the raw source/path/digest and explicit requirement/AC mapping; do not generate a duplicate feature-pack plan beside these seven leaves.


## Required path reconciliation and preserved PostgreSQL funding

The controller's required-path reconciliation adds the existing Core project for SQL resource packaging/friend wiring, three existing optional Security shutdown owners, and the existing CommonTesting README. It stays within the same user-delegated RM05 outcome and all original totals. See scope-reconciliation.md for the concrete reasons, native amendment history and retained unapplied attempts.

CIS preserves a started task's executable contract. WORK-002 is therefore Decomposed into WORK-008 (grant operations/original-context guard) and WORK-009 (durable schema/packaged installer), each with its tests and documentation. Both retain WORK-002 as their actual accounting owner. The plan still has seven funded owners and one shared allocation; no costs, attempts or restoration reserves are reset. Draft WORK-006/007 scope bases were refreshed, and the supported plan validation passed after this reconciliation.

## Controller redistribution after PostgreSQL completion

The original outcome delegates redistribution within the same totals. WORK-002's completed PostgreSQL source, native proofs, errors and metadata costs fit inside a retained 3-hour allowance with its original 30-minute restoration reserve. Transfer its unused 5 hours to hosting/observations (+3.5 hours, WORK-006 now8.5h) and final consumers (+1.5 hours, WORK-007 now5.5h). Other owner limits, all48attempts, all5,400restorationseconds, 6GiB ceiling/64MiB reserve and2GiBDocker charge remain unchanged. All original allocations/costs/history remain preserved; no new human exact-numeric review is claimed. The new machine proposal is redistributed-allocation.json; activation is recorded by the supported native allocation command.

The initial redistribution request was unapplied: the native allocator rejects selecting the old decomposed PostgreSQL funding scope. Preserve that completed owner's original allowance/history. The revised controller update selects only unchanged current scopes: WORK-0038h→4.5h and WORK-0046h→4.5h, each still covering all actual source/native costs and its original restoration reserve. Their unused5h supplies the same WORK-0068.5h / WORK-0075.5h targets. Other allocations stay unchanged; effective shared total remains40h/48attempts/5,400restorationseconds. The request and full intended effective view are retained separately. This is ordinary delegated redistribution, not an original-authority task-time amendment or an overall-limit increase.

The revised partial redistribution was applied with the canonical outcome decision reference (revision 2641). The first partial request used a new distribution reference and was held; its result/cost remain retained. The effective full view is effective-redistributed-allocation.json, used by native admission. Neither request increased shared totals or reset measured/manual consumption.


Final consumer distribution is now applied: WORK-005 retains3.5h (all158source minutes+measured native/metadata and600srestoration fit); WORK-007 has6h. Effective full view: effective-final-owner-allocation.json. Seven funded owners sum40h/48attempts, restoration5,400s; storage6GiB unchanged. Earlier proposals/results/costs remain retained. WORK-010/011 share WORK-0068.5h funding and do not add a pool.
