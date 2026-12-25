---
title: PostgreSQL atomic operation contracts v1 and v2
type: reference
status: draft
change_id: CIS-0034
---

# CIS-0034 · PostgreSQL atomic operation contracts v1 and v2

The opt-in API lives in `CIS.Core`, namespace `CIS.Operations.PostgreSql`. The client keeps its existing Operations definition, resolver, result codec, ReadCommitted RM-02 owner, PostgreSQL journal, protection kinds and Messaging outbox. Core uses BCL ADO.NET. No Npgsql, broker or new coordinator dependency enters Core.

## Integration

1. Register a `PostgreSqlAtomicContract` and typed mutation encoder with `AddCisPostgreSqlAtomicOperation<TRequest,TMutation,TResult,TEvent>`. The immutable deployment selects one operation, one optional event route, one database alias and physical database, schema names, runtime login, participant function and deployment generation. Never derive them from a request. Install the application function and the generated `GetInstallationSql()` in a deployment transaction using the schema owner. Use a protected schema without runtime CREATE. Rotate the generation when replacing a participant or changing its meaning.
2. Resolve the scoped `PostgreSqlAtomicOperation<TRequest,TMutation,TResult,TEvent>` for that registration. Call `PrepareAsync` before leasing the writer. It normalizes the authorized request, frames all supported fingerprints and passes the owned input to a pure planner. Return a `PostgreSqlAtomicPlan<TMutation,TResult,TEvent>` with the conditional mutation, decision, optional initial protection request and optional typed event. The mutation is bounded separately from the original, result and message limits. Preparation holds a Messaging byte lease when needed. Dispose abandoned preparations.
3. Await the one-shot `PostgreSqlPreparedOperation<TResult>.ApplyAsync(owner.Context)`. Resolution, authorization and protection admission precede native work. A fresh eligible write invokes one installed VOLATILE SECURITY INVOKER function in one command. It checks the current login, database, generation and physical layout. In v2 the domain group lock comes first after the login, isolation and generation checks. It acquires scoped activation fences, arbitrates the journal key, calls the qualified domain function, accounts and inserts the outgoing record, locks headers in the coordinator's canonical order and finalizes the bounded membership and result. Conflicts take the existing fresh statement lock and authoritative read. Replays use the stored comparator and decoder, without executing the conditional mutation or final proof.
4. Only a Prepared execution permits new effects. Inspect the returned execution, failure and receipt. Await commit or rollback and actual disposal in the original owner. Unknown requires a fresh authorized `GetResultAsync` on the same identity. A missing result cannot prove rollback. A matching replay survives disposal of a read-only owner. There is no automatic retry.

## Application contract and native evidence

For a working example see the [counter fixture](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresAtomicOperationTests.cs)
and [external package consumer](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/CommonTesting/CommonTestingPackageTests.cs).
The following excerpt assumes an existing operation, resolver, result codec,
conditional encoder, store alias and Messaging route. Use the same deployment
configuration in the installer and the application.

```csharp
var binding = new PostgreSqlAtomicContract("Debit", "Ledger", physicalDatabase,
    operationsSchema, messagingSchema, participantSchema, "apply_counter",
    runtimeLogin, deploymentGeneration, "updates", maximumMutationBytes: 12);
services.AddCisPostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(
    binding, Encode);

// In a request scope after an authorized read of the current revision
var writer = scope.ServiceProvider.GetRequiredKeyedService<
    PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
var admission = await writer.PrepareAsync(request, input => new(
    new CounterUpdate(expectedRevision, input.Amount),
    OperationDecision<DebitReceipt>.Succeed(new DebitReceipt(receiptId, input.Amount)),
    initialProtectionRequest, new PostgreSqlAtomicEvent<int>(input.Amount)), token);
if (admission.Prepared is { } original)
{
    await using var proposal = original;
    await using var owner = await factory.BeginAsync("Ledger");
    var applied = await proposal.ApplyAsync(owner.Context, token);
    var completion = applied.Execution.Disposition == OperationExecutionDisposition.Prepared
        ? await owner.CommitAsync()
        : await owner.RollbackAsync();
    // Handle both facts before returning a result. See the table below.
}
// Otherwise map admission.Failure without opening an owner.
```

Deploy a schema-qualified PostgreSQL function with the following positional
contract. The application's function owns domain tables and the conditional
proof. It must use the exact resource, validate the meaning of the encoded
decision and required event evidence, and condition the mutation on all
dependencies. Include additional proof in the bounded mutation if needed.
Use a fixed safe search path with fully qualified application objects.

```sql
apply_counter(
    application text, environment text, scope text, operation_name text,
    original_key text, resource_type text, resource_id text, incarnation uuid,
    mutation bytea, decision smallint, result_payload bytea, rejection_code text,
    outbox_record uuid, message_id uuid, envelope_digest bytea
) RETURNS boolean VOLATILE CALLED ON NULL INPUT SECURITY INVOKER
```

The journal supplies the incarnation. The existing typed outbox supplies the
proposed record and message IDs and digest. At this point no event has
been staged. Only the later v2 proof receives the persisted stage evidence. The last three inputs are null for no outgoing event. The decision is
the existing success (0) or rejection (1). Return true only on current evidence,
including a locked no-change decision. False aborts as stale. Null aborts as
incompatible. Never reuse the reserved CA001 through CA004 SQL states, acquire
an owner, access CIS tables, send external effects or use dynamic SQL in this
participant. The deployment owner is responsible for qualifying its body.
The installer checks the signature, invoker, volatility and runtime grants.
Install in one transaction with PUBLIC execute revoked, the runtime login
limited to USAGE and EXECUTE plus the existing least table grants, and no
runtime ownership or CREATE on the participant schema. Validate standard
installations and role grants as usual. Bind one application data source per
alias. The login and physical database use the simple schema identifier syntax.
Use a distinct participant name for each installation in a schema.

| Tier | What is locked or checked | Exceptional work |
| --- | --- | --- |
| 0 | V2 only, domain group lock and activation check | May wait for an overlapping group-first handler. |
| 1 | Selected online lifecycle scope, shared xact lock before permission snapshot, then exact journal key | A losing INSERT returns no incarnation. A fresh row lock and independent retention observation see a committed winner or contention. |
| 2 | Current Messaging layout and marker when staging, then application dependency locks in a stable domain order | Stale or invalid evidence aborts, including on a speculative business rejection. |
| 3 | One finite owner debit or unlimited predicate, then the event row | Only a missing budget arbitrates initialization. A losing initializer inspects the new winner with a fresh snapshot. |
| 4 | New header or existing header by kind and lifecycle in ordinal order within one scope | Use shared attachment or exclusive create/closure locks. A collision requires a fresh read. |
| 5 | Sample native time and update the exact owned claim once, insert bounded memberships and then close terminal headers | Existing observation, release anchoring, cleanup and expiry maintenance remain separate. |

The optional v2 protocol makes the final domain proof mandatory after tier 5.
The journal row is already owned before tier 2. Callers must acquire no
conflicting locks out of order. An ordinary ReadCommitted transaction still
has explicit begin and completion. No client sub-batch or callback executes
between the claim and the returned evidence on an eligible fresh original.

| Returned fact | Required handling |
| --- | --- |
| Preparation failed | Inspect Denied, Incompatible, Capacity or Unavailable. No write owner is needed. Invalid arguments and codec failures may throw. |
| Prepared | Await actual owner completion. Only Committed establishes the new decision and event. Keep cleanup diagnostics distinct. |
| Replayed | Return the authorized stored decision. There is no new event receipt. Settle the read owner. |
| KeyConflict, ResultExpired, Incompatible, Denied | Preserve the existing disposition. Never reinterpret it as permission for another mutation. |
| RollbackOnly, Contended, RetryRequired | Settle the owner. Check Failure for Stale, Protection or Capacity. A new plan requires a safe fresh attempt and the same original key. |
| Unknown after completion | Resolve through the registered GetResultAsync and current disclosure authority. A missing result or unavailable lookup remains inconclusive. |

## Group ownership and final proof in v2

Use the overload below for a domain that owns a group before the journal or needs
a final proof. [The PostgreSQL fixture](../../../implementations/csharp/tests/CIS.Core.IntegrationTests/Operations/PostgresAtomicOperationTests.Phases.cs)
shows both functions under the runtime login. The new overload installs
`cis_apply_v2_apply_counter`. A v1 binding still selects `cis_apply_v1_apply_counter`.
Both are generated from the packaged `atomic-v1.sql` template by
`GetInstallationSql()`. That template is not independently executable.

```csharp
var binding = new PostgreSqlAtomicContract("Debit", "Ledger", physicalDatabase,
    operationsSchema, messagingSchema, participantSchema, "apply_counter",
    runtimeLogin, deploymentGeneration, "updates", maximumMutationBytes: 25_165_824,
    phases: new PostgreSqlAtomicPhases("lock_counter", "seal_counter"));
```

All three functions must be schema-local, volatile, non-strict Boolean security
invokers with a safe search path. The installer checks signatures, security
mode, volatility and grants. Review function bodies, dependencies and role
ownership separately. Never let a client select SQL or phase names. A v2
registration requires both extra functions. A false result means stale, a null
result means incompatible and an unexpected database fault propagates.
All three cases require settling the failed owner without committing effects.

```sql
lock_counter(
    application text, environment text, scope text, operation_name text,
    original_key text, resource_type text, resource_id text, mutation bytea
) RETURNS boolean VOLATILE CALLED ON NULL INPUT SECURITY INVOKER

seal_counter(
    application text, environment text, scope text, operation_name text,
    original_key text, resource_type text, resource_id text, incarnation uuid,
    mutation bytea, decision smallint, result_payload bytea, rejection_code text,
    outbox_record uuid, message_id uuid, envelope_digest bytea,
    recorded_at timestamptz, base_result_until timestamptz, base_duplicate_until timestamptz,
    created_at timestamptz, delivery_deadline timestamptz, metadata_until timestamptz,
    attached_ids uuid[], attached_generations uuid[], closed_ids uuid[]
) RETURNS boolean VOLATILE CALLED ON NULL INPUT SECURITY INVOKER
```

* The first function validates group identity within the authorized resource
  using the bounded mutation header and the native group mapping. Lock the
  group and verify activation. A group can be narrower than the Operations
  scope. Do no business writes here. This lock may be acquired on a losing
  claim. Defer effects, CAS, and instruction creation to the conditional
  function, which is skipped on replay.
* The conditional function uses the v1 signature. Recheck the locked group,
  generation, revision, policy and any ordered Pending turn. Check the
  proposed result and event against domain facts. Persist conditional work
  only under the newly claimed incarnation. Lock every domain dependency
  needed for finalization before the budget and header locks.
* The last function runs once on a newly finalized claim after all requested
  memberships and terminal updates. It receives the validated proposal,
  actual staged record, message and digest from INSERT RETURNING, and
  database timestamps. An event must match the proposal. No event means
  null stage and delivery fields. Unlimited expiry dates can be null.
  The two attachment arrays are paired by index. The closure array names
  headers actually closed by this owner. Empty arrays are valid.
* Use read-only evidence checks against the actual journal and outbox under
  this transaction where required. Verify finalized identity, incarnation,
  decision, authority, membership, event bytes, order and native owner.
  Persist the domain order link, exact binding and seal in domain tables.
  Receipt-only outcomes still require the seal. Missing or contradictory
  evidence must fail the call. CISLIB cannot check the financial meaning of
  application code. A true return is a trusted application attestation.
  Never write CIS-owned tables from application functions. No commit, client
  callback, second submission or external side effect belongs in any phase.

## Replay and bounded admission

Use the existing original indication from the primary snapshot when available.
After a speculative refusal or planner failure, discard the candidate and
settle any writer first. For authorized comparison, call
`await writer.ClassifyOriginalAsync(request, token)` in a current scope.
This independent read uses the normalized request and registered comparator
versions. It requires execution and disclosure capabilities before reading
and checks them again after the read owner settles. It does not evaluate the
planner, encode a new mutation or decision, authorize a new attachment, or
reserve Messaging bytes. It decodes only a retained matching result.

| Classification | Meaning |
| --- | --- |
| Replayed | Return the authorized retained decision and exact reference, including a stored business rejection. There is no new event receipt. |
| KeyConflict | A comparable fingerprint differs. The changed request cannot reuse this key. |
| ResultExpired | Matching duplicate protection remains, but the result expired. |
| Incompatible | Binding, comparator or retained evidence is unsupported or unreadable. |
| Denied | Current authority is insufficient. Disclose no original. |
| NotObserved, Unavailable | No committed result was established. Preserve any uncertainty and the original refusal. Never retry or infer rollback from this result. |

`ReadScopeCompletion` belongs only to the independent observation. For
result-only recovery after Unknown, keep using `GetResultAsync`. No preliminary
lookup is required for an eligible fresh original.

The v1 mutation bound defaults to 1 MiB and tops out at 20 MiB. V2 explicitly
configures 1 to 25,165,824 bytes for the entire encoded mutation, including
all evidence and framing. For a 20,971,520-byte document this leaves at most
4,194,304 bytes for everything else. Measure actual encoded bytes and include
length fields, identifiers, proof arrays and any encoding expansion. Use a
bounded encoder and cap scratch memory before allocation. An oversized
returned v2 buffer yields Capacity before opening a writer. V1 retains its
argument error. No fingerprint, result, event or process limit changes.
Core charges the larger of one byte and the actual mutation length plus
encoded result bytes, then separately admits the event. Encoding scratch and
driver copies are additional transient memory. Dispose abandoned proposals.

The transport cap is independent of Ledger's canonical document policy. Keep
the approved 20 MiB default. Qualify maximum framing and any JSONB-to-wire
expansion with genuine Ledger inputs before enabling. A lowered document
ceiling still permits a legal non-growing transition from a larger current
state under the native policy. Never abandon a known actual on overflow.
Preserve exact custody, current recovery and the qualified existing owner path
for cases that cannot fit. Never truncate proof to fit an envelope.

## Deployment and scope

The initial profile requires the native Operations v2 lifecycle layout or an activated prepared v1 scope, and the same PostgreSQL Messaging store (v2 ordinary, v3 or activated prepared expiry as configured). Select `UsePreparedSchema` for online Operations and retain the established Messaging expiry bindings. It covers one registered conditional mutation, zero to sixteen changes on the exact resolved resource and zero or one registered ordinary event. Other providers, interactive handlers, multi-event work, reply anchors and required extra Audit records continue through existing explicit APIs. An opt-in request never silently switches paths. No new journal tables, data conversion, automatic DDL, broker traffic or change to the publication scheduler is required. Roll back by draining the selected writers, revoking the routine and returning to the compatible handler path. Keep existing online migration procedures and role fences.

## Ledger adoption boundaries at the reviewed dependency

The [Retail branch](https://github.com/andrewspiteri/as.cbs.ledger/tree/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be)
was verified at `bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be` on 25 December 2026.
Its `dependencies/cislib` gitlink is
`a4276edfe4aaf354ba5e5f231cc449e87f8f81a2`. The combined source retains
that history, including `7fff7282` and `a4276edf`. See [verification](verification.md)
for package identity. This inventory describes the pinned implementation.
It does not enable any Ledger writer.

### Lock and activation matrix

The [resolver](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingContracts.cs#L295-L304)
binds the store. A financial group is narrower. Match the
[existing group-first handler](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.cs#L293-L356) and
[closure owner](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerFinancialClosureExecutor.cs#L93-L127).
Every overlapping path must observe the following order.

| Order | Legacy and exceptional owners | Composed v2 |
| --- | --- | --- |
| 1 | Acquire native Retail group guard, Business gate or dispatch guard. Check activation and guard any issue admission. | Lock the same group within the store from the validated mutation header. Check activation after waiting. Split the lock from any side-effecting claim. |
| 2 | Operations lifecycle scope fence, then exact original claim. Recovery may read the original alone and must release that owner before taking a group. | Same activation fence and arbitration. A losing writer never runs the conditional or final function. |
| 3 | Lock the ordered Pending turn and check source or replacement admission under the guard. Match group, request, token, generation, financial policy, limit and current-time evidence. | Check Messaging layout when applicable. In the conditional function revalidate all financial dependencies and any required Pending turn before writing. Retain all locks needed for ordering and proof. |
| 4 | Stage the financial event, debit the finite budget where configured and verify the receipt and ordering link. | Debit the same budget and stage at most one event. Carry the returned identity, digest and delivery facts to final proof. |
| 5 | Finalize Operations, bind the original and apply authorized protection. Additional completion work stays on its existing path. | Lock exact-resource headers in canonical order, finalize, attach and close. A final domain binding may use only already owned dependencies. |
| 6 | Seal at the end of the actual owner and inspect completion. | Check persisted event and order, bind the finalized original, recheck time and seal. Explicit owner commit or rollback remains mandatory. |

Never overlap a journal-first v1 writer with a group-first path that can
touch the same dependencies. A late new lock on an order row, a competing
budget acquisition after protection, or an incompatible maintenance order
also disqualifies overlap. Fence new admission, drain affected writers and
Pending turns, resolve unknown commits through authorized recovery, qualify
the new generation and grants, then activate one compatible set. Carry
existing Pending work, recovery and custody through the transition. On
rollback fence and drain again before restoring compatible handlers. Do not
increase timeouts, discard work or infer nonexecution from an absent lookup.

### Family inventory

Candidates below require one proven conditional mutation, the mandatory seal,
zero to sixteen authorized changes on the exact Operations resource and one
registered route at most. A financial event always needs actual outbox receipt
and group ordering evidence. A zero-event decision still needs the actual
original, domain binding and applicable proof. The reviewed ordinary executor
has no separate mandatory Audit append in its common finalization sequence.
Any deployment that needs an extra Audit record, second event or unqualified
dependency must keep a separately qualified owner. No product family is
automatically switched by CISLIB.

| Operation family | Events and protection | Proof and eligibility |
| --- | --- | --- |
| [Hold, ReleaseHold, fixed Suspense and Unwind](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.Reservations.cs#L153-L192) | One applied event or zero for a receipt. Create the episode, attach to the exact target, close on a terminal transition. Hold conversion can also create a child. | Candidate for one group with complete effects, reservation, parent and revision proof. Preserve partial releases and exact history. |
| [Ordinary Suspense, Unwind, Commit and Settle](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.cs#L419-L469) | Zero or one. Select the authorized receipt, active reservation, or terminal attachment and closure for the actual decision. | Candidate only with the complete original, settlement parent, balance and reservation proof. Keep Business and historical handlers until separately qualified. |
| [Standalone receipt or refusal](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.Retail.cs#L73-L88) | Zero financial events. Create and close receipt protection when applicable. | Candidate with locked no-change proof. A state-only revocation still needs a document and seal. Messaging admission remains required. |
| [Internal and external actual Commit](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.Actual.cs#L109-L139) and [actual Settle](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.ActualSettlement.cs#L67-L86) | Applied actual has one complete event. Movement creation can attach and close a Hold. Settlement attaches and closes movement and may close its parent. Internal refusal can use receipt protection. | Retain existing path until complete affected-object and conservation proof, retained actual custody and recovery are qualified. No new key on pressure. Internal effects spanning additional owners are outside scope. |
| [Freeze and restrictions](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.Freeze.cs#L128-L171) | Zero or one. Receipt, restriction order create, attach or terminal close as appropriate. | Candidate only with exact authority, budget, assignment, prior revocation and time proof. Additional records outside the domain seal stay explicit. |
| [Intake or dispatch](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.Intake.cs#L78-L144) and [native completion](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.CompletionWrite.cs#L18-L57) | Pending admission is separate. A definitive completion can add one expiry-bound notice to zero or one financial event. Preserve original protection. | Retain explicit Pending guard and owner. Route lookup, notice staging and binding are additional calls. Two outgoing records exceed the profile. A notice-only path still needs its separate completion contract. |
| [Issue, repair and replacement](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerOutgoingExecutor.cs#L491-L521) | Underlying events plus any completion. An issue may add a protection attachment. | Keep admission, receipt read and recording, replacement proof and any separate post-failure issue owner. Preserve all diagnostic and Audit duties. No automatic fallback. |
| [Financial closure](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/LedgerFinancialClosureExecutor.cs#L94-L130) | Zero or one closure event with order. The reviewed executor binds a separate original without an initial change in this sequence. | Distinct operation and result, group claim and final seal. Keep existing path pending separate closure and coexistence evidence. |

The existing [native seal](https://github.com/andrewspiteri/as.cbs.ledger/blob/bfa12bd1fadef36fc0d1b6f0ddf940faf116e7be/src/Ledger.PostgreSql/InstallationSql/CategoryV1/034_ledger_account_execution.sql#L1038-L1105)
remains authoritative. Compare the real transfer size and record actual
additional commands, protocol work, owner duration, locking and costs per
family in the Ledger integration. The counter measures a different workload.
