---
title: "CISLIB — Atomic operation persistence and database round-trip optimization"
type: repository-specification
status: draft
change_id: CIS-0034
cis:
  stable_id: cislib:change:cis-0034:supplied-intent
original:
  revision: 2e0954e6dc5d2c993ef2f1c3d77aadedc77f2b42
  path: docs/changes/CIS-0034/source-v1.0.md
  body_sha256: 254d58ce766e99f6cfaaebeb2044bdf384a403367ff43a096a56aced831008bc
---

# CISLIB — Atomic operation persistence and database round-trip optimization

**Version:** 1.0  
**Date:** 25 December 2026  
**Project:** CBS / reusable CISLIB infrastructure  
**Target repository:** [andrewspiteri/CISLIB](https://github.com/andrewspiteri/CISLIB)  
**Related work:** Ledger WP05 / CIS-0027 Retail JSONB optimistic persistence  
**Status:** Engineering specification and implementation brief for independent parallel work. Not a release or production-qualification approval.

## 1. Business objective

CISLIB shall support short, atomic persistence of a prepared, durable operation without requiring repeated application-to-database interactions for every Operations, Protection and Messaging stage.

A consumer such as the Ledger should be able to read its coherent active state, evaluate and prepare a business decision in memory, then submit the conditional business mutation and all required local infrastructure records as **one logical persistence request**.

This shall not replace or weaken durable original identity, authorization, idempotency, exact retained results, protection/retention, actual database transaction completion, Messaging custody, quota or independent audit/recovery. The database must still perform all necessary writes and enforce all authoritative conditions. The optimization is to eliminate redundant work and consolidate necessary native work, not to remove safeguards or defer required durable records.

The new capability is reusable across CBS and other CISLIB consumers. It shall not contain Ledger-specific financial rules, JSONB schema, group-version semantics, compaction, Account limits, Treasury or a new message transport.

### 1.1 Parallel work decision

| Track | Owner / repository | Scope |
|---|---|---|
| A — independent Retail corrections | Ledger | WP05 F02 original recovery/dispatch isolation, F04 admission, F05 lowered capacity transition, F06 actual/capacity custody; current profiling and safe independent corrections on its existing dependency pin. |
| B — reusable native persistence | CISLIB | Remove avoidable ordinary schema/guard/clock/journal/budget interactions; introduce reusable prepared atomic Operations/Protection/Messaging composition over existing Transactions; standalone native verification and package contract. This specification. |
| C — integrated financial redesign | Ledger after agreed CISLIB contract/package | Adopt the new capability for Retail; F01 bounded independent native financial validation and F03 history independence, including native fixed-reservation conservation; combine Ledger claim/revision/document publication and integrate remaining proofs. |
| D — combined qualification | Both repositories under separate review | Pin and verify compatible packages, actual Ledger financial outcomes, history independence and end-to-end performance against relational references. |

Track B shall start independently of the Ledger implementation. Provide an early reviewed interface/contract and representative test fixture to the Ledger agent; that agent need not wait for a final package while finishing Track A. Do not copy or modify Ledger financial code inside CISLIB. Track C only consumes a reviewed compatible implementation/package and an explicitly integrated dependency pin. No simultaneous changes to a shared uncommitted branch.

## 2. Source, baseline and evidence

### 2.1 Reviewed CISLIB authority

Observed CISLIB main: [cb79ad06c591e479a8f5110a91b3a966d453368a](https://github.com/andrewspiteri/CISLIB/commit/cb79ad06c591e479a8f5110a91b3a966d453368a), merge of PR #27 (Messaging ordering and pressure recovery).

This is the reviewed reference, not an instruction to reset or revert current main. Before coding, confirm actual current remote tip, active change governance, existing dependencies and any newer fixes. Separately identify the exact CISLIB packages/source commit used for the attached Ledger trace; do not assume the observed CISLIB main was the measured package. Reconcile any difference and establish a matched standalone baseline.

Read the current repository [AGENTS.md](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/AGENTS.md), README, planning/decisions, Transactions/Operations/Messaging skills and normative specifications, module/provider guides, native installation/migration contracts and test guidance. Key controlling contracts:

- [RM-02 explicit local transactions](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/contracts/transactions/README.md)
- [RM-03 durable operations](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/contracts/operations/README.md)
- [RM-04 transactional messaging](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/contracts/messaging/README.md)
- [Operations PostgreSQL guide and online activation](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/docs/modules/operations/postgresql.md)
- Existing Audit contract, security/authorization and resource ownership where applicable. Do not expand Audit or transport functionality merely to implement composition.

The new design is additive and shall preserve the contracts above. The existing public portable APIs remain supported, notably the owner-only transaction lifecycle, normal application handler path and durable result recovery. If achieving a proposed optimization requires changing a normative contract (for example automatic owner completion, autocommit, weakened activation fencing, or a new application claim/finalize authority), record the conflict and seek specific approval rather than implementing a silent change.

### 2.2 Ledger evidence

Reviewed Ledger reference [40f895c85ceaabe06d47d45517c5fe4c757733d6](https://github.com/andrewspiteri/as.cbs.ledger/commit/40f895c85ceaabe06d47d45517c5fe4c757733d6), WP05 BRD v1.0 (SHA-256 `8b060d18e3e3d0dc529dfe79854f266abf45edd67d844b89ea7e5cf96a249232`), review and corrective prompt.

Owner-supplied raw SQL inventory `Retail-SQL.csv`, SHA-256 `cc9daecd9240fa4b7253ec74d4cfed798fe63cb46b1624a038dab1f627257b08`. Preserve the original CSV and metadata; reconcile the actual profiling revision, provider profile and the meaning of its on/off labels with the agent. Do not infer instrumentation settings from those labels alone.

Mixed profile: 212 finalized/sealed operations, 216 attempts/claims, 268 snapshot reads including observation activity. The inventory includes 5,732 logical direct statement sends and 5,200 Npgsql dispatches. Statements, dispatches, nested server statements, function timers and transaction/protocol/pool activity are overlapping/different measurement boundaries, not additive. This is an aggregate mixed workload, not a granular trace of a single Suspense or production capacity estimate.

| Dispatch category | Mixed-on count | Share | Inclusive dispatch time (ms) |
|---|---:|---:|---:|
| CIS Operations, Protection and Messaging | 2,934 | 56.4% | 5,014.165 |
| Ledger proof, instruction and revision work | 1,168 | 22.5% | 3,058.921 |
| Native Retail claim and seal | 428 | 8.2% | 1,189.869 |
| Additional Ledger lookups | 402 | 7.7% | 858.413 |
| Retail snapshot | 268 | 5.2% | 890.523 |
| **Total** | **5,200** | **100%** | **11,011.891** |

CISLIB component count: Operations/Protection 2,296 (including clock/retention/claim/replay) and Messaging 638 (including two budget initialization calls). These are classifications of measured dispatch templates, not proof every call is redundant or every financial operation has the same count.

### 2.3 Highest-priority CISLIB candidates

| Inventory ID | Function | Mixed sends | Native execution total (ms) | Inclusive client dispatch total (ms) |
|---|---|---:|---:|---:|
| S33 / P29 | Operations schema version | 640 | 32.804 | 869.520 |
| S34 / P30 | Messaging schema and guard | 212 | 13.184 | 303.190 |
| S45 / P44 | Read journal, memberships and retention windows at database time | 428 | 37.921 | 751.380 |
| S20 / P18 | Read database clock | 212 | 0.883 | 262.347 |
| S28 / P24 | Verify Messaging storage budget | 212 | 9.377 | 288.872 |
| **Total** | **Candidates for elimination or consolidation, not deletion of guarantees** | **1,704** | **94.169** | **2,475.309** |

These categories constitute 32.8% of the total measured dispatches; the native vs inclusive driver observations demonstrate why inexpensive repeated queries can be expensive in aggregate. The timers are measured at different boundaries; do not attribute every difference to network latency or extrapolate a guaranteed percentage speedup.

Other legitimate routine stages include S12 original claim (216), S41 finalization (212), S43 protection membership (212), S25/S26 protection locks (52/160), S13 create/S42 close protection (80 each) and S10 outbox staging (212). These native effects and authority checks generally remain needed, but one business persistence submission need not require one client request per stage.

Ledger-specific S18/S32, N30/S37/S44/N29 control row amplification, N04/N06/N32 repeated proof accounting, N64 empty legacy updates, S06 historical ordinal and CSV F01 fixed-reservation native lifetime reconstruction are owned by Ledger, not CISLIB. The integrated path shall not merely conceal their cost inside a single SQL function.

## 3. Target execution model and definitions

### 3.1 Normal flow

```text
Trusted scope, capability and registered operation definition
    |
[Logical request 1, consumer-owned, where required]
    Read coherent current domain state/token + relevant bounded facts
    (authorized retained original lookup/projection where appropriate)
    |
    Owned in-memory preparation:
      normalize original intent and fingerprint
      evaluate domain decision and expected dependency/version
      prepare bounded typed native mutation and encoded original decision
      prepare authorized protection changes and validated outgoing intents
    |
[Logical request 2, one prepared ORIGINAL]
    Existing explicit RM-02 owner/store, native authoritative apply:
      validate actual scope/capability/schema/activation
      arbitrate original identity and conditional domain authority
      if new and current: stage domain effects and all required records
      finalize the exact original, membership, ordered event/outbox receipt
      return typed disposition / data needed for owner completion
    |
    Existing owner completes actual transaction and awaits cleanup
    -> Committed / NotCommitted / Unknown
    -> known original result or exact authorized recovery
    -> existing outbox publication / inbox processing
```

The exact order of native locks and original arbitration shall follow an audited dependency/lock matrix, including domain participant requirements and the existing CISLIB Operations/Messaging paths. First arbitrate and prove that the original may execute before committing any new business effects. Acquiring read or dependency locks before the claim where required is not forbidden. Stale or refused speculation cannot be finalized as a business rejection without qualifying the current condition. A matching original is resolved without executing the new mutation or new outgoing responsibility.

No arbitrary application callback that must await the result of earlier SQL and then run further SQL can automatically be reduced to one submission. This new optional fast path is specifically for prepared operations with a qualified native conditional participant, bounded inputs and deterministic dependencies. Existing handler-based execution remains available for operations that genuinely need interactive work. Do not represent an unqualified fallback as the optimized path.

### 3.2 Measure four separate boundaries

- **Logical database requests:** deliberate application/provider submissions of domain read/persistence; one native prepared persistence submission for a new non-conflicting original. In the Ledger normal path the goal is one coherent read plus one logical atomic persistence submission. CISLIB shall not force a third normal request solely for infrastructure orchestration.
- **Provider dispatches and actual wire exchanges:** count every provider invocation/batch, protocol round trip, transaction begin/completion/rollback, checkout/reset, metadata and exceptional recovery as observed. Do not equate method invocation counts with physical TCP/protocol interactions.
- **Server statement and physical work:** top-level and nested SQL/function/trigger executions, plans, row/index/heap/TOAST/WAL and native lock work. A stored procedure with 25 redundant internal queries is not full optimization.
- **Durable outcome:** whole application request including preparation, queue/checkout, owner, commit, actual cleanup and unknown-outcome recovery under the existing contract. A finalizer's successful return is not proof of commit.

PostgreSQL may need explicit transaction begin and commit protocol interactions under the current RM-02 owner contract. The proposed two-request objective refers to logical read/write submissions, not an absolute guarantee of exactly two physical packets or round trips, and not approval to silently switch to autocommit. The implementation shall quantify unavoidable protocol overhead and minimize it where compatible with RM-02. Any optional owner-side combined execution/completion design requires explicit compatibility review and the same three-state completion facts; a participant must never commit the owner.

### 3.3 Scope of atomicity

Each persistence request covers **one original protected logical operation** and its participating effects/records in the same actual local database transaction. This is not batching unrelated customer financial transactions together, delaying individual financial commits, introducing a second queue or requiring cross-shard/distributed transactions. HTTP, files, brokers, other databases and unrelated memory are outside that atomicity; no remote side effects may be performed within the native owner to achieve a metric.

PostgreSQL is the first qualified provider. Preserve existing portable Core contracts and selected provider independence; do not add mandatory Npgsql/RabbitMQ/ORM dependencies to Core or a new SQL proxy. Use existing BCL ADO.NET/runtime and approved optional provider seam if needed. Other databases and transports retain their present support; no new single-submission guarantee for unqualified providers.

## 4. Functional requirements

### BR-01 — capability and lifecycle validation without repeated client preflights

Registration remains passive. Installation, startup/readiness and governed activation shall establish actual supported definitions, roles, schemas, provider contract and capability/profile. Readiness is not a permanent permission or a substitute for native writer fencing.

- Avoid unconditional standalone schema-version/capability queries on each Operations and Messaging stage for a known compatible steady-state store and owner.
- Consolidate the actual transactional version/schema/activation/guard/required role protection into the native apply or an equivalent native transaction-bound gate. Reuse verified same-owner facts only while their required validity/fence remains established.
- Preserve online migration preparation, activation relation/marker, shared transaction owner fence, old/new-compatible reader/writer behavior, store/scope activation and recheck when layout changes. Never cache a global Boolean to bypass subsequent owner/scope permission or activation changes.
- Preserve correct refusal of unsupported capabilities, differing database aliases/sources, incompatible version, current unauthorized/stale role and wrong activation generation; no implicit downgrades.
- Initialization may perform necessary installation/metadata/budget work once at a valid governed boundary; preserve concurrent initialization, rollback, mismatch and old/new activation safety. Ordinary work shall not repeat initialization checks just to establish an already independently protected fact.

**Current source:** [PostgreSqlOperationJournal.PreparedSchema.cs](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Operations/PostgreSql/PostgreSqlOperationJournal.PreparedSchema.cs) (schema version, per-scope activation and owner marker); [PostgreSqlMessagingStore.cs](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.cs) (PrepareContractAsync, inline ContractGate, activation/budget). Existing inline native gating demonstrates a possible direction; choose a concrete qualified design rather than assuming a startup cache suffices.

### BR-02 — immutable prepared original and authority

Provide an additive opt-in prepared operation composition contract for eligible original operations.

- Resolve actual current server application/environment, canonical resource and registered operation using the existing trusted scope resolver and capability authorizer. Perform equivalent execution and lookup/disclosure authorization. No serialized consumer context, raw requested scope, arbitrary capability string or caller-provided digest grants authority.
- Preserve the exact RM-03 scoped identity, canonical fingerprint framing and version/comparison rules, owned typed normalized business snapshot, registered result codecs and payload limits.
- A prepared intent is bounded and owned; mutable caller objects/bytes cannot alter accepted meaning after preparation. Bind to resolved store/scope/resource, original key, operation definition, fingerprint contract/version, actual expected dependency/capability and authorized protection/outgoing intent. Bind to exactly one actual owner for native application; preserve original-context one-shot admission.
- Consumer may prepare the proposed domain decision, conditional mutation, independent proof description and result/event bytes before acquiring the short writer owner where the business contract allows it. Preparation creates no durable success, not a new identity, and no externally executed effect.
- Recheck current trusted authority/dependencies at the correct existing boundary, especially if provisioning, permission, scope or policy may change between preparation and write. Time-dependent and original-sensitive fields retain exact accepted meanings. The spec does not require the authorization service to avoid every genuine external prerequisite; count and disclose them and do not perform remote IO while owning financial locks.
- Maintain configured request, result and message size bounds, memory/byte admission, cancellation, actual cleanup and bounded copying. Preserve the existing 1 MiB maximum of operation/result/message payload policies where applicable; Ledger's active 20 MiB JSONB document is a separate domain participant payload, not a reason to expand CISLIB fingerprint/result/message limits or put the entire document into the operation fingerprint/outbox.

Do not expose a public journal claim/complete lifecycle, raw CIS schema DML, arbitrary SQL authoring or a delegate that can implicitly acquire/complete another owner. Preserve established provider and application boundaries.

### BR-03 — one native conditional persistence submission

Introduce a reusable provider-owned composition mechanism for fully prepared local operations. The exact public/provider names and implementation technique are to be agreed at the early design gate (§8).

The submission shall support a registered, narrowly typed native application participant, with bounded parameter/result contracts and origin/store/capability binding. This allows application-owned provider code to enlist its own version-fenced domain mutation and related native proof. CISLIB owns Operations/Protection/Messaging authority and must not require a consumer to implement their schema internals. Do not implement Ledger semantics within CISLIB.

Within the actual existing owner/transaction:

1. Qualify current schema/activation/role/identity requirements and the applicable domain dependency/conditional gate, with one documented lock order. No speculative candidate can claim durability.
2. Arbitrate original identity natively. Matching retained original returns the original authorized outcome without invoking the new domain mutation, protection mutation, original business-audit or outbox write; preserve any existing authorization audit or other required observation on replay; changed intent, unsupported comparator, expired original, incomplete/corrupt state and other native dispositions retain existing precedence.
3. For an eligible new original only, apply the consumer's independently authorized native conditional mutation and required affected evidence. The consumer owns business invariants and domain-specific original/event order; CISLIB does not declare invalid domain state valid or reconstruct financial history.
4. Compose required protection lifecycle/membership, original result encoding/finalization, native time/retention and immutable Messaging/Audit staging, using native-generated/validated identities, exact dependencies and result data in the same submission. Preserve all necessary role, original, quota and result proof. Where actual sequence differs for existing lock/custody rules, document and test instead of imposing an unsafe arbitrary order.
5. Return the typed existing/native disposition and sufficient original/result/outgoing receipt evidence to the actual owner. For eligible new write, this remains Prepared (uncommitted) until known transaction completion.

The normal path must not round-trip to fetch a generated incarnation, version, database timestamp, retention deadline, claim result, protection result or outbox record merely to send the same information back in a following client query. Use native typed output bindings, safe RETURNING-based dependencies or reviewed native routines that preserve per-statement/transaction visibility. A native conditional gate must prevent later effects when the original is replayed, blocked, stale, unauthorized, incompatible or otherwise ineligible. A blind batch that executes the domain mutation after an unsuccessful claim is not acceptable.

**Concurrency nuance:** current claim uses INSERT ON CONFLICT DO NOTHING and a fresh ReadCommitted statement to observe a concurrent winner. A single shared SQL snapshot cannot always see that winner. Preserve actual post-conflict visibility semantics, allow a targeted exceptional follow-up/fresh transaction where necessary, and distinguish confirmed rollback from uncertain outcome. Do not force concurrency-conflict handling into a stale CTE to satisfy a dispatch target.

Candidate implementation approaches: provider-owned guarded installed routine(s), BCL DbBatch/native batches with explicitly verified conditional dependencies and snapshot semantics, or a combination. Prove real provider behavior. Do not require product code SQL interpolation, a generic untrusted SQL command list, arbitrary dynamic identifiers, a new SQL proxy, hidden nested native callbacks, a separate transaction or consumer-side copy of CISLIB native tables. Keep trusted application domain participation explicit, bounded and purpose-specific.

### BR-04 — durable original, result and retention

Preserve the complete RM-03 identity/outcome contract, including exact normalized intent, historical comparer, immutable encoded result, retention format/version and original incarnation.

- Existing original claim, application result and finalization remain native and indivisible with required local effects. Exactly one successful committed original may have protected effects during its retention guarantee. A retry after definite rollback uses the same original; claims cannot overwrite committed rows.
- Exact matching result recovery uses authorized exact indexed native lookup, independent of unavailable current domain state. The original durable result should not require new domain work or new mutable domain reads, and must not depend on committing a replay-only transaction.
- Preserve existing Replayed/KeyConflict/ResultExpired/Incompatible/Contended/RetryRequired/Denied/RollbackOnly and Found/NotFound/Unavailable behavior, exact precedence and meaningful safe typed domain stale/capacity/blocked disposition. Add only the minimal documented composition-specific signals needed without redefining Prepared or Committed.
- A durable state-dependent business refusal or no-change can legitimately produce original proof and completed decision, but only under a valid current domain conditional/native authority. Infrastructure, malformed/unknown state or stale dependency must not be encoded as definitive business rejection.
- Capture database time within the authoritative native operation at the correct phase; consolidate standalone clock interactions used only for native journal/finalization. Recorded time is not a commit timestamp. Capture original retention policy, result/protection expiry and immutable generated IDs exactly as before. Preserve finite/indefinite horizons, tombstone, cleanup, result decoding and explicit privileged deletion semantics.
- Do not require repeated unconditional rereads of the same freshly claimed/finalized row solely for attaching the original result. Distinguish the eligible own-prepared fast path from existing replay, historical result confirmation or concurrent protection operations where a fresh post-lock read/clock is essential. Integrate required reads inside the native request where safe, not by using stale cached expiry or membership.
- Keep existing normal handler-based `IDurableOperationService.ExecuteAsync`, exact lookup, `IOperationJournal` and portable public/package consumers behavior. A generic existing handler may require multiple native invocations; optimize redundant ordinary preflights on that path as safely possible but do not pretend arbitrary callbacks are compiled to one command.

**Current source:** [DurableOperationService.cs](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Operations/DurableOperationService.cs), [PostgreSqlOperationJournal.cs](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Operations/PostgreSql/PostgreSqlOperationJournal.cs), [retention implementation](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Operations/PostgreSql/PostgreSqlOperationJournal.Retention.cs).

### BR-05 — protection lifecycle and effective expiry

Protection is not a generic redundant check. It is the existing authoritative RM-03 protection contract.

- Preserve bound authorization of lifecycle changes, actual native resource/application/environment/scope/kind/lifecycle and generation, create/attach/close/release semantics, immutable binding, distinct result/protection retention tails and permitted maintenance. Use existing `IOperationProtectionJournal`/bound service contracts or additive compatible internal composition.
- Preserve the documented canonical lock order across journal and all affected existing/new protection headers. Header insert collision, membership confirmation and inherited protection expiry may require fresh database observation after locking; do not optimize by trusting a pre-lock effective expiry. No deletion of protection that is still required, implicit policy renewal, or new global lock.
- For a freshly prepared original, use exact native incarnation and known new bounded membership to avoid loading a just-created journal entry and all protection JSON twice merely to attach the new binding. Use authoritative returned values and actual post-lock time where required. For existing originals/confirmation, retain independent qualified bounded reads and actual lock/expiry semantics.
- Preserve the actual bounded membership semantics (maximum 16 with overflow/corruption detection), exact generation and existing invalid/malformed/incompatible rejection. Do not scan unrelated retained journal rows or silently drop old membership.
- When protection cannot be secured, no new domain effect, journal finalization or outgoing responsibility can commit. No application-set flag substitutes for actual protection authority and no second protection database.

**Current source:** [PostgreSqlOperationJournal.Protection.cs](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Operations/PostgreSql/PostgreSqlOperationJournal.Protection.cs). Its before-lock and after-lock observations have distinct meanings; preserve these where genuinely required.

### BR-06 — outbox stage and message budget

Compose existing Messaging outgoing staging within the same native apply, not through an independent outbox.

- Retain current registered route and codec validation, actual destination/source authorization, original immutable v1 envelope bytes, message identity and digest, captured finite source/delivery expiry, outbox/provenance record ID and current route ownership. Distinguish business fingerprint, MessageId and provider record identity.
- Prepare immutable valid encoded outgoing intents and acquire bounded shared actual byte admission before native owner where possible. Retain ownership until real settlement/cleanup; do not keep extra copies unbounded or release capacity prematurely. Reuse existing MessageOutbox validation and store receipt mapping.
- Consolidate prepared schema/guard checks and budget validation/accounting with native outbox stage. Enforce the configured exact budget under concurrent writes and existing initialization/finite/unlimited/pressure policies in the same transaction. Do not replace authoritative quota by a stale cached estimate; do not add a separate preflight on every normal stage merely to check a value natively secured by the stage.
- Preserve initialization and concurrent first-use winner/rollback/mismatch semantics, prepared/activated expiry guard and after-initialization guard loss behavior. Existing schema migration/capability protections are mandatory.
- Return the exact stage receipt (identity, digest, source, application/environment, database, required retain/expiry and record facts) to support business ordering and owner commit; no new event from an original replay. Where necessary allow the typed application participant to consume the native outbox receipt in the same native composition (not a client query to correlate identities).
- Existing optional Audit records that are required for an original transaction may enlist through established capture/staging; do not produce duplicate audit records or weaken trusted source/immutable bytes. Audit ownership stays in CISLIB. An external audit destination and external broker are not part of local commit.
- No broker transmission inside a local writer transaction. Keep Staged, OutboxCommitted, Confirmed and Processed distinct. Existing publisher/reservation policy, recovery, pressure/bounded claim, retained blocked/pending/unresolved responsibility and ordering/debezium integration remain unchanged. No altered delivery semantics, exactly-once broker claim, extra publisher or queue.
- Existing Inbox/typed request/reply contracts remain compatible. Where selected native composition explicitly includes an already applicable inbox/completion responsibility, preserve original database arbitration, same owner and ACK only after known committed responsibility; do not force a broader Inbox/transport rewrite into this work. Do not claim that standalone outgoing staging qualifies live receiving/reply/transport.

**Current source:** [PostgreSqlMessagingStore.Publication.cs](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.Publication.cs), [PostgreSqlMessagingStore.cs](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Messaging/PostgreSql/PostgreSqlMessagingStore.cs), [MessageOutbox](https://github.com/andrewspiteri/CISLIB/blob/cb79ad06c591e479a8f5110a91b3a966d453368a/implementations/csharp/src/CIS.Core/Messaging/Runtime/MessageOutbox.cs) and its provider/package tests. Current staging performs contract preparation/budget initialization/accounting, native insert and receipt validation; optimize physical contact without removing any of these distinct guarantees.

### BR-07 — Transactions and composition ownership

Extend existing Transactions participation only as needed for prepared composition. The transaction is the same actual local native owner, alias, leased connection and native transaction.

- Keep application-owned host-lived data source and existing owner lifecycle. Explicit `ILocalTransaction.Context` and native participation; no ambient lookup, independent nested transaction, reentrant/overlapping callback, added transaction coordinator, hidden connection, SQL proxy or participant that completes/disposes the owner.
- A prepared native execution is one sequential admitted participant invocation with a bounded lifetime, exact operation token and actual cleanup. Native handles/readers/commands cannot escape or be used in a later phase; no independent SQL transaction control.
- Preserve existing rollback-only semantics for native failure/cancellation/defined refusal. Ensure all expected native failure dispositions are reported after required actual poison/rollback settlement; no swallowing aborted PostgreSQL transaction followed by a false successful commit. A business no-change/refusal is different from native infrastructure failure.
- Preserve owner-only completion and actual Committed/NotCommitted/Unknown, original Prepared/Replayed, cancellation cutoffs, exception precedence, cleanup join, safe diagnostics and resource lifetime. Unknown after COMMIT invocation remains uncertain even if subsequent rollback succeeds. Returning from a SQL function or batch is not evidence that an explicit owner committed.
- No automatic transaction/operation replay, hidden retry, duplicated retry owner or resubmission using a new key. Consumer coordinates bounded fresh retry only for confirmed safe rolled-back conflicts; uncertain completion follows exact original recovery under existing contract.
- Maintain supported ReadCommitted and other existing isolation declarations; choose a specifically qualified provider/isolation for optimized path (normally the existing short native ReadCommitted owner); do not change defaults or claim other modes without proof. Preserve prepared earlier reads' domain dependency token through actual write gate.
- Maintain existing Contracts/Core runtime public APIs and package dependencies, application-owned service provider, cancellation, native source permission and no Docker/provider SDK in portable runtime. Existing callers may explicitly choose the old supported path. An opted-in composed caller presented with missing/incompatible capability should receive a truthful safe disposition, not an implicit weaker or unmeasured fallback.

### BR-08 — bounded work and physical efficiency

- Inventory every currently duplicated or staged query using SQL ID, initiating component, guarantee, native dependency, affected rows, wire/dispatch cost and proposed remove/consolidate/retain disposition.
- Same-owner repeated version/guard/protection/result checks may be consolidated only if equivalent native proof and invalidation are preserved. Distinguish migrated/initialization and genuinely different clock/lock phases from redundant steady-state checks.
- Combine compatible native operations and returned values; minimize physical updates to the same journal/protection/budget/claim rows, redundant round trips to obtain IDs or timestamps, duplicate serialization and new lock acquisition. Measure actual conditional zero-row writes separately.
- Avoid workload proportional to accumulated unrelated Operations, Messaging or domain history. Use indexed full exact identity, bounded memberships and existing native live-budget/current facts rather than recalculating retained totals on the hot path. Preserve independent retention cleanup, quota/proof and recovery outside the ordinary execution path. No new lifetime cap simply to make a benchmark appear bounded.
- Retain existing migrations, required constraints/roles, guard and audit/evidence protections. Do not treat fewer client calls as proof of less SQL, CPU, locks, WAL or durability. Full native and client accounting is required.

## 5. Proposed integration seam (design to confirm early)

This section defines semantics, not fabricated existing API names. The implementer shall publish the actual typed API shape and provider implementation contract at milestone M1, after reviewing concrete repository patterns.

| Contract capability | Responsibility |
|---|---|
| Prepared operation intent | Existing registered operation, resolved trusted authority, one canonical original/fingerprint and prospective encoded decision; bounded and owned, no durable effects. |
| Prepared native domain participant | Application/provider-owned registered typed conditional operation and declared dependency/lock order, target-specific proof and optional native returned variables. It cannot grant authority to CISLIB schemas or complete its native owner. |
| Composable protection changes | Existing authorized immutable binding/generation/lifecycle changes; native original incarnation and bounded membership resolved in same transaction. |
| Composable outgoing intents | Existing validated registered route, immutable encoded bytes, stable identity, byte admission and native quota/receipt. |
| Single native submission | Provider composition binds these parts to the one actual owner; native conditional arbitration, business apply, original finalization and protection/outbox staging, fixed typed results. |
| Result/settlement | Existing original execution facts and provider composition-specific safe contention/blocked signals, followed by existing owner settlement. Compatible separate exact authorized result recovery. |

Illustrative consumer scenario (not the required final API syntax):

```text
state := consumer.load_current_state_and_token()
plan  := consumer.evaluate_and_prepare(state, original_request)
prepared := CISLIB.prepare_registered_original(plan, trusted_scope)
owner := existing_transaction_factory.begin(qualified_store)
try:
    result := existing_owner_context.apply_prepared(
        prepared_original, registered_native_domain_participant,
        authorized_protection_changes, validated_outgoing_intents)
    if result permits actual completion:
        completion := owner.complete_using_existing_transaction_contract()
    else:
        settle_owner_as_required()
    resolve durable outcome from result + completion
finally:
    await actual owner cleanup
```

The consumer still owns state read, domain calculations and its domain CAS/validation and enters the appropriate native owner. CISLIB supplies one reusable native composition and existing protection, journal, outbox and actual transaction contracts. A generic prepared plan cannot mix several independent originals. The approved native adapter must express conditional control flow and native value bindings without a midway client decision just to transfer infrastructure values. Where a true interactive handler or external dependency is unavoidable, use its existing API and report it outside the qualified fast path. Do not adapt ordinary new Retail operations by wrapping the old sequence in a single C# method and calling that “one request.”

### 5.1 Outcome matrix

| Native / application situation | Required disposition and effects |
|---|---|
| New authorized original; expected domain condition current; all stages secured | Prepared, exact result and staged receipts; owner commit determines durable result, all participating effects atomic. |
| Same original, matching comparable intent, valid retained result | Replayed original result independent of current domain aggregate; no new domain, protection, original business-audit/outbox or revision effect from replay; existing authorization/audit observations remain applicable. |
| Same key, changed intent or unsupported historical comparison/result | Existing conflict/incompatible/expired precedence and authorized result behavior; no new effect. |
| Stale conditional domain state, definitively rolled-back retryable contention | Typed stale/contended/retry-required; no finalized new money/effect or outgoing responsibility, fresh same-key retry only by owning consumer when safe. Do not relabel stale as economic refusal. |
| Current valid business refusal/no-change | Native validates relevant current dependencies, records exact allowed original decision; no fabricated financial effect or unrelated event. |
| Scope or capability invalid / incompatible store / known blocked | Existing or explicit scoped safe refusal, no new operation side effect, no implicit fallback. |
| Outbox quota, protection, validation, codec, native SQL or other stage failure | Rollback-only/definite not committed when proven; all participating changes remain uncommitted or rolled back; scoped native diagnostics and correct original custody. |
| Cancellation before owner invokes commit | Existing rollback/not-committed behavior with actual cleanup. |
| Commit invocation fails or acknowledgement/settlement uncertain | Existing Unknown disposition, no inference from a later rollback or missing lookup. Exact authorized original recovery, same key and intent; no automatic duplicate effects. |
| Actual known commit with cleanup diagnostic | Committed remains committed, recover/report actual facts; no false rollback/reexecution. |

## 6. Non-functional and compatibility requirements

1. **Efficiency objective:** on an eligible fresh normal non-conflicting prepared operation in an already qualified PostgreSQL store, one logical native persistence submission shall stage the consumer mutation, durable original/result, protections and applicable outbox/Audit records without intermediate application-to-database calls for these steps. No ordinary standalone Operations/Messaging schema check, standalone clock solely for finalization, repeated own-original journal reload or separate quota preflight. Existing explicit owner transaction-control interactions are measured separately, not misreported as free.
2. **Actual native work:** demonstrate reduction in redundant server operations as well as dispatches; preserve accurate lock/owner, offered-to-durable-result and recovery timings, memory, CPU, IO and WAL. No artificial TPS target, new latency SLA, reduced durability, altered isolation or admission timeout to obtain pass. Use existing applicable consumer goals and report residual regressions.
3. **Concurrency:** no global exclusive serialization of unrelated scopes/groups, no new shared lock bottleneck, duplicate original applied at most once while protection retains identity. Preserve lock order, native unique arbitration and bounded resource usage. Do not repeat callback automatically. Distinguish contested path from normal path and expose actual conflicts, aborted owner, unknown.
4. **Security:** actual qualified native store roles, least privilege and provider-specific schema/guard activation; preserve native constraints and controlled writer authority. No arbitrary client DML against journal/outbox/protection, raw untrusted SQL plans, caller assertions as native proof or external credential disclosure. Authorization remains tied to actual resolved resource.
5. **Compatibility:** current normal handler API, public package consumers, wire/fingerprint/result contracts, existing operation/retention data, instance/facade composition, supported provider profiles and transaction ownership are unchanged. Additive capability, explicitly selected by eligible consumers. Any changed schema or runtime capability requires repository-native installation/migration/activation, both supported old/new states as applicable, old writer refusal/compatibility, generation fencing and recovery.
6. **Schema scope:** Ledger has opted for fresh-install-only WP05; that does not waive existing CISLIB supported upgrade/online migration, product package or consumer commitments. Do not introduce data conversion or migration changes without approved impact assessment; if schema addition required, use native controlled installer per current CISLIB authority. Test clean installation and supported migration/activation paths, including prior data, retained original/protection/outbox and incompatible/stale clients. Avoid silent install or DDL in hot execution.
7. **Observability:** use existing bounded Logging/Metrics and exact operation boundaries; separate safe command categories, actual owner and dispatch counts, optional provider tracing, pressure, remaining outcomes and failure diagnostics. No raw SQL parameters, fingerprints, personal data or payloads in logging/labels; do not add normal-level event for each routine success. Instrumented and uninstrumented measurements distinct.
8. **Operational safety:** keep background maintenance, retention, recovery, existing Messaging publisher and open product/release gates. Core remains appropriate dependency boundary with approved BCL/Microsoft dependencies, not Ledger- or transport-specific.

## 7. Acceptance and verification

### 7.1 Standalone CISLIB proof (not a Ledger simulation or integrated throughput claim)

Create a minimal, purpose-named native integration fixture with a simple typed version-fenced application entity, explicit domain mutation and native conditional evidence. Use the same original request definition, authorizations, result codec, lifecycle protection, outbox usage and local transaction/store profiles for existing sequential and new composed paths. Prove normal new work, current refusal/no-change, same/changed original, rollback, conditional failure, quota/protection and competing scopes with real PostgreSQL and actual role/installer boundaries. Use existing maintained public/native package fixtures and CountryData guidance; do not create a second canonical application or embed CBS financial logic into CISLIB.

Qualified actual native tests are required; recording provider tests alone do not prove SQL atomicity, protocol count, actual role/capability protection or concurrent write/commit. Simulated uncertain ACK is distinct from real network/process-loss qualification. Preserve all current native tests, module and package ownership tests; revise only changed approved behavior with explicit traceability.

| ID | Acceptance criteria |
|---|---|
| CB-AC01 — capability | In ordinary steady-state compatible Operations and Messaging paths remove repeated standalone capability/version/guard dispatches or consolidate natively. Native actual store/scope/role/generation protects old/new and prepared/activating states; incompatible/stale writer blocked. Passive startup/registration and existing supported migration preserved. |
| CB-AC02 — compatibility | Existing public APIs, canonical original/result and envelope bytes, scope resolver, authorization, actual transaction outcome and existing providers/contracts remain equivalent. Independent public-package consumer build/test; explicit new capability and safe incompatibility. No Core provider dependency or new coordinator. |
| CB-AC03 — composition | Native new prepared original with one application mutation submission, conditional domain change, original identity/finalization, authorized protection, returned native identities/receipts and outbox quota/stage in one actual owner. No intermediate client step to relay native IDs/time/claim. Count transaction protocol/actual wire separately. |
| CB-AC04 — original | Same-key matching, changed input, expired/incompatible/denied/committed corrupt handling per original contract; concurrent duplicates only one durable effect/record set; valid current no-change/refusal; exact authorized original result independent of current domain aggregate and no second outbox/protection effect. |
| CB-AC05 — failure/cleanup | Known stale and definitively rolled-back conflict distinct from uncertain completion; native failure at relevant domain/journal/protection/outbox/finalization phases rolls back all participating effects/quota/ownership. Pre-/post-invocation cancellation and known commit with cleanup diagnostics, Unknown exact authorized recovery, no hidden retry and only one actual owner. |
| CB-AC06 — protection/retention | Exact fresh owned-result and existing confirmation paths, creation/attach/close, canonical header locking and concurrent winner/cleanup, bound generation/scope, after-lock observation time and effective tails, native recorded database timestamp, retained tombstones and actual deletion constraints. No redundant own-row read path or stale expiry cache. |
| CB-AC07 — messaging | Registered-route and immutable bytes/digest/identity/receipt, atomic quota and stage for finite/unlimited/first use/contended budget and boundary, rollback on guard loss/authorization, actual source expiry policy; retain original outbox ordered responsibility and existing publisher/ACK/provenance, Audit when applicable. Not a claim of external delivery completion. |
| CB-AC08 — physical efficiency | Matched old/new native measurement: one logical fresh write submission; no unnecessary ordinary per-stage schema/clock/journal/budget dispatches; report all justified exceptions, actual wire and nested SQL/physical row updates/locks/CPU/WAL/allocations/whole owner completion. No relocation of redundant queries just to improve dispatch count. |
| CB-AC09 — concurrency and isolation | Independent scopes progress, concurrent same original and version-fenced business entity, canonical lock order and safe rollback/unknown under contention; no global exclusive lock, scope bleed, overlapping owner/native handle or unbounded resource retention. Existing Messaging pressure/owner behavior preserved. |
| CB-AC10 — provenance/handoff | Reviewed source and package pin, capability/schema/role and migration support, early actual typed integration contract + compiled reference/native fixture, full scoped quality receipts and explicit unmet/deferred criteria; Ledger agent can continue without false integrated performance claim. |

Report each criterion as tested/passed, failed, or explicitly unqualified/deferred with exact source and actual result. Do not mark complete based on a recorded fake provider, authored tests alone or an unsupported deployment. Any required correctness witness that cannot be established remains open.

### 7.2 Measurement plan

Before coding, establish current native before trace on same actual CISLIB baseline/profile and fixture. Reuse owner-supplied Ledger inventory as motivation, not a standalone pass/fail reference. Repeat matched after tests; use same workload, same current active cardinality, same original identity/retention/bytes policy, native engine and durability, database layout and client configuration, instrumentation, actual roles, concurrency and operation mix. Select reverse or repeated order where useful to distinguish warmup. Disclose auto-preparation/tracking/catalog/driver pool settings and on/off meanings when known.

Measure by operation family and participant, plus complete pipeline:

- logical application read/write requests, actual provider dispatches, statement sends and observed wire round trips;
- native top-level/nested SQL/function/trigger counts, query plan, actual examined/returned/affected rows, conditional/no-op writes, repeated locks and native planning/execution;
- actual admission/checkout, prepared computation, owner/guard, commit and cleanup, end-to-durable-result, replay/uncertainty/retry costs, p50/p95/p99 only with applicable sufficient samples;
- database and process CPU/IO, WAL and physical row writes, query/serialization and memory/byte allocation; exact result/protection/outbox and corresponding domain effect counts;
- stable current entities/target shape with increasing unrelated retained journal/message history and exact authority lookups; no whole retained-history scan/counter rebuild in ordinary processing;
- fresh new, receipt-only/no-change, matching/changed replay, stale dependency, quota/protection rejection, definite rollback, unknown result recovery, same-key concurrency and independent scopes; compare legacy and composed paths distinctly.

The desired metric for the eligible normal fresh write is **one composition submission plus existing explicit owner transaction protocol**, and no hidden client-side sub-batch. An operation that has genuinely distinct prerequisite/exceptional work reports additional calls by reason. No new absolute TPS/percentage-speedup target is asserted in advance; demonstrate meaningful reduction in redundant dispatches and native work and actual measured whole-operation benefit, and explicitly report remaining cost. Integrated WP05 AC11 (two logical database requests plus actual transaction controls for normal Retail) remains to be verified on Ledger after package adoption.

### 7.3 Cost, quality and execution limits

The owner previously disabled Ledger GitHub workflows to avoid significant cost. Do not enable/dispatch/change any workflows or launch expensive campaigns without explicit owner approval; check actual CISLIB repository workflow/triggers before any push that could launch costly verification. Do not assume its workflows are disabled. Keep mandatory release tests and gates intact. Local focused existing native tests, affected builds, actual dependency/package consumer and scoped quality/mutation per the current repository criteria. Follow AGENTS formatting and testing requirements. Do not lower existing thresholds or claim unrun tests passed.

For any financial-equivalent benchmark or Ledger-related integration screen inherit WP05 local limits: 100–1,000 screened attempts per selected cell; at most 10,000 actual operation attempts per run/cell including seeds, setup, warm-up, retries and all modes/replicas; select ~8,000 mature originals plus max 2,000 other attempts only when needed. Separate deliberate history/outbox seeds capped at 10k each; disclose amplification. No 100k/1m or hidden repeated-campaign/soak. Large tiers and p95/p99 sample minima are only applicable where actually supported (at least 20 for p95 / 100 for p99 or stricter repository criterion). Do not demand financial large-document testing in standalone CISLIB. Full expensive production/multi-process/broker/live recovery campaigns and existing release qualification remain explicitly separate until approved. Stop a proposed cost expansion and seek owner decision.

## 8. Implementation sequence and parallel deliverables

### M0 — establish baseline and authority

- Read current repo skills/contracts/native docs and source; pin actual remote/dependencies and compare trace version. Follow CISLIB actual change/intake process: allocate real change identifier, import this specification with source provenance and proposed branch (for example `codex/atomic-operation-persistence`). Record only actual assigned identifier; do not assume CIS-0027 is a CISLIB change number.
- Inventory SQL and safeguards, classify S33/S34/S45/S20/S28 and other provider stages: eliminate, consolidate, retain or exceptional. Explain actual native fences, concurrency observations, row writes and transaction topology.
- Establish measured legacy native baseline and review current improvements since the supplied trace. Do not duplicate profiling work or reset user branches.

### M1 — early contract freeze and seam witness (handoff before full implementation)

Publish a short integration contract including actual proposed versioned type/API names and compile-time assemblies, store/owner and registered provider capability, trusted normalized intent preparation and one-shot original admission, supported participant shape and actual native conditional lock ordering, generated native value bindings, result/disposition and owner completion, protection and outbox intents/receipt handling, payload/byte lifetime, compatibility and unsupported-provider behavior. Supply a minimal compiling/public-consumer fixture or interface-level contract artifact and precise proposed transition for Ledger.

Explicitly choose and explain the native composition mechanism (e.g. guarded installed routines versus truly conditional native DbBatch); distinguish normal write submission and transaction protocol. Review impact on migration/roles, actual Core portable contracts, existing callers and optional provider dependency. Resolve any incompatible contract decision with owner before implementation. This document states desired semantics; it does not pretend a final API already exists.

Hand this artifact to the Ledger agent immediately so Track A continues and Track C can plan integration without importing experimental code. Continue contract-compatible independent CISLIB work, including M2, without waiting for Ledger corrections to finish; seek owner approval for substantive authority or compatibility decisions, not ordinary implementation details.

### M2 — remove repeated ordinary infrastructure interactions

Optimize existing compatible Operations/Messaging per-stage schema/guard checks while retaining actual transaction-bound activation; unify necessary time/retention result acquisition, quota/staging initialization and repeated safe evidence reads. Preserve fresh post-lock/current native observations. Qualify original handler-based APIs and relevant online migration, protection, outbox and pressure behavior. Measure native statements/dispatches before and after independently of the new composition.

### M3 — implement prepared composition

Implement the approved typed additive provider/runtime fast path on the existing owner and actual registered native participant; native original claim/conditional effect/finalization, protection, quota and staged outgoing receipts in a single logical native submission. Reuse existing authoritative adapters/validation and public contracts; no independent CISLIB subsystem or Ledger-specific implementation. Include domain-independent conditional participant fixture, failure/rollback/unknown and concurrent original tests, provider and package compatibility.

### M4 — targeted verification, profiling and handoff

- Verify CB-AC01–10 with real scoped evidence and measured legacy/composed paths. Report all SQL and client calls by category, native work and actual outcomes.
- Update required CISLIB change, contract/guide/skill (where affected), native migration/activation and verification docs; exact pins, tests, versions, package artifacts and reproducible commands. No fabricated release or modified quality gates.
- Provide the reviewed versioned compatible package artifact or commit-pinned reproducible package and schema/capability contract for Ledger. Include example integration, source paths, known limitations and migration instructions. Do not publish a public/release package or merge main without owner approval.
- Coordinate normal branch commit/push only when repository policies, active agent and cost/workflow approval allow; no force-push, changes to main, workflow alteration or loss of user edits. Return branch/commit/compare URLs or clearly report local-only if push would trigger unapproved runs. Verify exact actual revision and clean tree.

### M5 — Ledger integration (not delivered by this CISLIB assignment)

Ledger remains responsible for complete single active JSONB read, native group token/incidents, exact monetary/proof semantics, no lifetime-parent reconstruction, pure compaction no JSON rewrite, admission/currency safety, event order and original Pending disposition. Incorporate reviewed CISLIB package into the actual Ledger branch through normal dependency governance; qualify WP05 F01/F03 integrated with the new persistence path. Verify simple successful Suspense/Commit/Settle, receipt-only and duplicate/recovery using actual per-operation inventories, both supported Ledger layouts, real compaction and equivalent history shape, matched Business/WP04 reference and actual full request clocks. Preserve prior corrections F02/F04–F06 and existing L050/H7 and production/recovery gates. No integrated performance or closure claim until that separate evidence exists.

## 9. Explicit exclusions

- Ledger-specific financial computation, JSONB format/document limits, reservation/portion history, independent ledger financial evidence, group CAS/revision schema, Account limits, Treasury/virtual liquidity, sharding, Kafka configuration, or changes to Ledger's ordinary architecture beyond the later integration.
- New durable operation coordinator, cache of mutable authorization, database proxy, generalized transaction manager or workflow engine, distributed atomicity, unapproved automatic retries, external effects in a local transaction, delayed multi-original financial commit, alternate outbox/publisher or another scheduler.
- Removing required original/protection/audit/native roles, lowering storage quotas, weakening durability, editing migration/retention meaning, forcing other consumers to upgrade or unsupported providers into a fast path.
- Full production, broad transport, disaster recovery or populated Ledger migration qualification, unrelated CISLIB feature work, workflow activation or public release. Existing open CISLIB and Ledger gates remain open.

## 10. Decision and completion

The requested outcome is a reusable, qualified CISLIB persistence capability that lets a domain submit one prepared original and its required native local work without the many sequential infrastructure round trips seen in WP05. It shall demonstrably reduce both unnecessary client interactions and duplicate native work, while preserving all necessary ownership, money-independent original and protection guarantees, quota and actual atomicity.

Provide the actual API and native design at M1 for early owner/consumer review and coordination, then the precise source-pinned implementation and scoped evidence at M4. Do not pause compatible independent engineering merely because the Ledger agent is still working. If one native submission cannot be achieved safely under an existing contract, state the specific dependency and available alternatives rather than silently violating it. If performance or a correctness gate remains unqualified, mark it open. This engineering specification does not authorize release or closure of Ledger WP05.
