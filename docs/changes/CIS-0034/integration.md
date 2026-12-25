---
title: PostgreSQL atomic operation contract v1
type: reference
status: draft
change_id: CIS-0034
---

# CIS-0034 · PostgreSQL atomic operation contract v1

The opt-in API lives in `CIS.Core`, namespace `CIS.Operations.PostgreSql`. The client keeps its existing Operations definition, resolver, result codec, ReadCommitted RM-02 owner, PostgreSQL journal, protection kinds and Messaging outbox. Core uses BCL ADO.NET. No Npgsql, broker or new coordinator dependency enters Core.

## Integration

1. Register a `PostgreSqlAtomicContract` and typed mutation encoder with `AddCisPostgreSqlAtomicOperation<TRequest,TMutation,TResult,TEvent>`. The immutable deployment selects one operation, one optional event route, one database alias and physical database, schema names, runtime login, participant function and deployment generation. Never derive them from a request. Install the application function and the generated `GetInstallationSql()` in a deployment transaction using the schema owner. Use a protected schema without runtime CREATE. Rotate the generation when replacing a participant or changing its meaning.
2. Resolve the scoped `PostgreSqlAtomicOperation<TRequest,TMutation,TResult,TEvent>` for that registration. Call `PrepareAsync` before leasing the writer. It normalizes the authorized request, frames all supported fingerprints and passes the owned input to a pure planner. Return a `PostgreSqlAtomicPlan<TMutation,TResult,TEvent>` with the conditional mutation, decision, optional initial protection request and optional typed event. The mutation is bounded separately from the original, result and message limits. Preparation holds a Messaging byte lease when needed. Dispose abandoned preparations.
3. Await the one-shot `PostgreSqlPreparedOperation<TResult>.ApplyAsync(owner.Context)`. Resolution, authorization and protection admission precede native work. A fresh eligible write invokes one installed VOLATILE SECURITY INVOKER function in one command. It checks the current login, database, generation and physical layout. It acquires scoped activation fences, arbitrates the journal key, calls the qualified domain function, accounts and inserts the outgoing record, locks headers in the coordinator's canonical order and finalizes the bounded membership and result. Conflicts take the existing fresh statement lock and authoritative read. Replays use the stored comparator and decoder, without calling the participant.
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
record and message IDs and digest, which the routine checks against the staged
record. The last three inputs are null for no outgoing event. The decision is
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
| 1 | Selected online lifecycle scope, shared xact lock before permission snapshot, then exact journal key | A losing INSERT returns no incarnation. A fresh row lock and independent retention observation see a committed winner or contention. |
| 2 | Current Messaging layout and marker when staging, then application dependency locks in a stable domain order | Stale or invalid evidence aborts, including on a speculative business rejection. |
| 3 | One finite owner debit or unlimited predicate, then the event row | Only a missing budget arbitrates initialization. A losing initializer inspects the new winner with a fresh snapshot. |
| 4 | New header or existing header by kind and lifecycle in ordinal order within one scope | Use shared attachment or exclusive create/closure locks. A collision requires a fresh read. |
| 5 | Sample native time and update the exact owned claim once, insert bounded memberships and then close terminal headers | Existing observation, release anchoring, cleanup and expiry maintenance remain separate. |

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

The mutation bound defaults to 1 MiB and can be set independently up to 20 MiB.
The original, result and message limits remain unchanged. The typed encoder must
bound temporary allocations. Core charges retained mutation and result bytes
to the existing ordinary Messaging process budget in addition to the outbox
envelope lease. Dispose abandoned proposals before stopping the host. A caller
that only wants a retained result should use the existing exact lookup directly,
without preparing a new candidate.

## Deployment and scope

The initial profile requires the native Operations v2 lifecycle layout or an activated prepared v1 scope, and the same PostgreSQL Messaging store (v2 ordinary, v3 or activated prepared expiry as configured). Select `UsePreparedSchema` for online Operations and retain the established Messaging expiry bindings. It covers one registered conditional mutation, zero to sixteen changes on the exact resolved resource and zero or one registered ordinary event. Other providers, interactive handlers, multi-event work, reply anchors and required extra Audit records continue through existing explicit APIs. An opt-in request never silently switches paths. No new journal tables, data conversion, automatic DDL, broker traffic or change to the publication scheduler is required. Roll back by draining the selected writers, revoking the routine and returning to the compatible handler path. Keep existing online migration procedures and role fences.

Ledger can continue independent work at its own dependency pin. Reconcile publisher changes at adoption, register its own bounded application function and require its own version and proof checks. The counter fixture establishes no financial or integrated throughput claim. This is a local review artifact, with no release, external handoff or product approval.
