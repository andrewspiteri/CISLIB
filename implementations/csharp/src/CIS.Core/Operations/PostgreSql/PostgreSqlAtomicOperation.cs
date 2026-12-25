using System.Data.Common;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Operations.Hosting;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Operations.PostgreSql;

/// <summary>Scoped, explicitly registered composition for a single authorized original. No transaction is opened by this adapter.</summary>
public sealed partial class PostgreSqlAtomicOperation<TRequest, TMutation, TResult, TEvent>
{
    private readonly IServiceProvider services;
    private readonly PostgreSqlAtomicContract contract;
    private readonly Func<TMutation, byte[]> encode;

    internal PostgreSqlAtomicOperation(IServiceProvider services, PostgreSqlAtomicContract contract, Func<TMutation, byte[]> encode)
    {
        this.services = services;
        this.contract = contract;
        this.encode = encode;
    }

    /// <summary>Authorizes the resolved original, plans over normalized input and owns all encoded data before writer acquisition.</summary>
    /// <remarks>The planner must be pure. Its proposed dependency, result and outgoing facts must be validated by the native participant.</remarks>
    public async Task<PostgreSqlAtomicPreparation<TResult>> PrepareAsync(OperationRequest<TRequest> request,
        Func<TRequest, PostgreSqlAtomicPlan<TMutation, TResult, TEvent>> plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.OperationName != contract.OperationName)
        {
            throw new ArgumentException("Use the registered participant's operation.", nameof(request));
        }

        if (services.GetService<IDurableOperationService>() is not ObservedDurableOperationService { Coordinator: { } coordinator } observed
            || coordinator.Definition(contract.OperationName) is not OperationDefinition<TRequest, TResult> definition
            || definition.DatabaseName != contract.DatabaseName
            || coordinator.Transactions is not LocalTransactionFactory factory
            || coordinator.Journal is not PostgreSqlOperationJournal { SupportsLifecycleRetention: true } journal
            || journal.Settings.Schema != contract.OperationSchema
            || services.GetService<IMessageOutbox>() is not MessageOutbox { Store: PostgreSqlMessagingStore store } outbox
            || outbox.DatabaseName != contract.DatabaseName || store.AtomicSettings.Schema != contract.MessagingSchema)
        {
            return new(null, PostgreSqlAtomicFailure.Incompatible);
        }

        object? authority = coordinator.Authority;
        OperationScope scope = await coordinator.ResolveScopeAsync(definition, request.RequestedScope, cancellationToken).ConfigureAwait(false);
        if (!await coordinator.AuthorizeAsync(definition.ExecuteCapabilities, scope, cancellationToken).ConfigureAwait(false)
            || !ReferenceEquals(authority, coordinator.Authority))
        {
            return new(null, PostgreSqlAtomicFailure.Denied);
        }

        OperationIdentity identity = coordinator.Identity(definition, scope, request.Key);
        var target = new CapabilityTarget(identity.Application, identity.Environment, scope.ResourceType, scope.ResourceIdentifier);
        NormalizedOperationInput<TRequest> normalized = definition.Normalizer.Normalize(request.Input, scope)
            ?? throw new InvalidOperationException("The operation normalizer returned no owned input.");
        OperationFingerprint[] fingerprints = DurableOperationService.Fingerprints(definition, normalized.Fingerprints);
        cancellationToken.ThrowIfCancellationRequested();
        var proposal = plan(normalized.Value) ?? throw new InvalidOperationException("A conditional proposal is required.");
        byte[] mutation = encode(proposal.Mutation);
        cancellationToken.ThrowIfCancellationRequested();
        if (mutation is not null && mutation.Length > contract.MaximumMutationBytes && contract.Phases is not null)
        {
            return new(null, PostgreSqlAtomicFailure.Capacity);
        }

        if (mutation is null || mutation.Length > contract.MaximumMutationBytes)
        {
            throw new ArgumentException("The encoded mutation exceeds its registered limit.", nameof(plan));
        }

        OperationStoredResult result = OperationResultReader.Encode(definition, definition.Codec, proposal.Decision);
        if (!OperationResultReader.TryDecode(definition, definition.Codec, result, out OperationDecision<TResult>? persisted))
        {
            throw new InvalidOperationException("The result codec cannot read its own encoding.");
        }

        // Charge detached domain and result storage separately from the outbox's own envelope admission.
        int bytes = checked(Math.Max(1, mutation.Length) + result.PayloadBytes);
        if (!outbox.TryReserveOriginal(bytes, out IDisposable? admission))
        {
            return new(null, PostgreSqlAtomicFailure.Capacity);
        }

        MessagePreparedStage? stage = null;
        try
        {
            var original = new AtomicOriginal(identity, target, request.RequestedScope, fingerprints,
                fingerprints.Single(item => item.Contract == definition.FingerprintContract), result, definition.Retention,
                mutation.ToArray(), proposal.Protection, authority);
            if (proposal.Outgoing is { } outgoing)
            {
                if (contract.EventRoute is null)
                {
                    throw new ArgumentException("This participant has no registered event route.", nameof(plan));
                }

                stage = outbox.Prepare(contract.EventRoute, MessageKind.Event, outgoing.Value, outgoing.Options, cancellationToken, out var failure);
                if (stage is null)
                {
                    admission!.Dispose();
                    return new(null, failure?.Disposition == MessageStageDisposition.Overloaded
                        ? PostgreSqlAtomicFailure.Capacity : PostgreSqlAtomicFailure.Unavailable);
                }
                if (stage.Record.Application != identity.Application || stage.Record.Environment != identity.Environment)
                {
                    throw new InvalidOperationException("The outbox and operation producer identities differ.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var execution = new Attempt(observed, coordinator, factory, definition, journal, store, original, persisted!, stage);
            return new(new((context, token) => ApplyAsync(execution, context, token), admission!, stage), PostgreSqlAtomicFailure.None);
        }
        catch
        {
            stage?.Dispose();
            admission?.Dispose();
            throw;
        }
    }

    private async Task<PostgreSqlAtomicResult<TResult>> ApplyAsync(Attempt attempt, ILocalTransactionContext context, CancellationToken token)
    {
        OperationObservation? observation = attempt.Observed.Capture(contract.OperationName, lookup: false);
        string outcome = "failed";
        try
        {
            var result = await ApplyCoreAsync(attempt, context, token).ConfigureAwait(false);
            outcome = ObservedDurableOperationService.ExecuteOutcome(result.Execution);
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally
        {
            OperationObservation.Attempt(() => observation?.Complete(outcome));
        }
    }

    private async Task<PostgreSqlAtomicResult<TResult>> ApplyCoreAsync(Attempt attempt, ILocalTransactionContext context, CancellationToken token)
    {
        AtomicOriginal original = attempt.Original;
        DurableOperationService coordinator = attempt.Coordinator;
        if (!attempt.Factory.Owns(context) || context.DatabaseName != contract.DatabaseName
            || context.Isolation != TransactionIsolation.ReadCommitted)
        {
            return Refuse(context, PostgreSqlAtomicFailure.Incompatible);
        }

        OperationAdmission.CheckBeforeExecute(context);
        OperationAdmission.CheckBinding(context, original.Identity, original.Target);
        OperationAdmission.Enter(context);
        bool protectedOriginal = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (context.IsRollbackOnly)
            {
                return new(new(OperationExecutionDisposition.RollbackOnly));
            }

            OperationScope scope = await coordinator.ResolveScopeAsync(attempt.Definition, original.RequestedScope, token).ConfigureAwait(false);
            if (!ReferenceEquals(attempt.Observed, services.GetService<IDurableOperationService>())
                || original.Identity.Scope != scope.Scope || original.Target.ResourceType != scope.ResourceType
                || original.Target.ResourceIdentifier != scope.ResourceIdentifier
                || !ReferenceEquals(coordinator.Authority, original.Authority)
                || !await coordinator.AuthorizeAsync(attempt.Definition.ExecuteCapabilities, scope, token).ConfigureAwait(false))
            {
                return Refuse(context, PostgreSqlAtomicFailure.Denied);
            }

            OperationProtectionService? protections = null;
            AuthorizedProtectionChange? changes = null;
            if (original.Protection is { } request)
            {
                protections = services.GetService<IOperationProtectionService>() as OperationProtectionService;
                if (protections is null)
                {
                    return Refuse(context, PostgreSqlAtomicFailure.Incompatible);
                }

                changes = (await protections.AuthorizeChangeAsync(request, token).ConfigureAwait(false)).Change;
                if (changes is null || !protections.CurrentAuthorization(changes)
                    || changes.DatabaseName != contract.DatabaseName
                    || changes.Operation is { } target && (target.ExistingReference is not null
                        || target.Identity != original.Identity || target.Resource != original.Target)
                    || changes.Changes.Any(item => item.Reference.Scope != original.Identity.Scope || item.Reference.Resource != original.Target)
                    || Interlocked.CompareExchange(ref changes.Spent, 2, 0) != 0)
                {
                    return Refuse(context, PostgreSqlAtomicFailure.Denied);
                }
            }

            if (!ReferenceEquals(coordinator.Authority, original.Authority))
            {
                return Refuse(context, PostgreSqlAtomicFailure.Denied);
            }

            token.ThrowIfCancellationRequested();
            PostgreSqlMessagingStore.ValidateContext(context);
            AtomicWrite write = await attempt.Journal.ApplyAtomicAsync(context, contract, original, changes?.Changes ?? [],
                attempt.Store, attempt.Stage, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(coordinator.Authority, original.Authority)
                || (changes is not null && !protections!.CurrentAuthorization(changes)))
            {
                return Refuse(context, PostgreSqlAtomicFailure.Denied);
            }

            if (context.IsRollbackOnly)
            {
                return new(new(OperationExecutionDisposition.RollbackOnly));
            }

            if (write.Existing is { } existing)
            {
                var replay = DurableOperationService.Replay(attempt.Definition, original.Identity, scope, original.Fingerprints, existing);
                if (replay.Reference is { } reference)
                {
                    OperationAdmission.RecordExecution(context, reference, contract.DatabaseName, original.Target, existing.Fingerprint!, false);
                }

                return new(replay);
            }

            if (write.Times?.IncarnationId is not Guid incarnation)
            {
                return new(new(OperationExecutionDisposition.Contended));
            }

            if (attempt.Stage is { } stage)
            {
                stage.Owner.ValidateReceipt(stage, write.Receipt ?? throw new InvalidOperationException("Missing native outbox receipt."));
            }

            var prepared = new OperationReference(original.Identity, incarnation);
            OperationAdmission.RecordExecution(context, prepared, contract.DatabaseName, original.Target, original.Fingerprint, true);
            protectedOriginal = changes is not null;
            return new(new(OperationExecutionDisposition.Prepared, attempt.Persisted, prepared), Receipt: write.Receipt, Times: write.Times);
        }
        catch (DbException error) when (context.IsRollbackOnly && !token.IsCancellationRequested && error.SqlState is string state)
        {
            if (PostgreSqlAtomicContract.TryClassifyRefusal(state, out var failure))
            {
                return Refuse(context, failure);
            }

            if (state == "55P03")
            {
                return new(new(OperationExecutionDisposition.Contended));
            }

            if (state is "40001" or "40P01")
            {
                return new(new(OperationExecutionDisposition.RetryRequired));
            }

            // Preserve the original provider failure for unrecognized states. RM-02 has already poisoned the owner.
            throw;
        }
        catch
        {
            OperationAdmission.MarkRollbackOnly(context, "operations.attempt_failed");
            throw;
        }
        finally
        {
            OperationAdmission.Exit(context, protectedOriginal);
        }
    }

    private static PostgreSqlAtomicResult<TResult> Refuse(ILocalTransactionContext context, PostgreSqlAtomicFailure reason)
    {
        OperationAdmission.MarkRollbackOnly(context, "operations.atomic_refused");
        return new(new(reason switch
        {
            PostgreSqlAtomicFailure.Denied => OperationExecutionDisposition.Denied,
            PostgreSqlAtomicFailure.Incompatible => OperationExecutionDisposition.Incompatible,
            _ => OperationExecutionDisposition.RollbackOnly
        }), reason);
    }

    private sealed record Attempt(ObservedDurableOperationService Observed, DurableOperationService Coordinator,
        LocalTransactionFactory Factory, OperationDefinition<TRequest, TResult> Definition, PostgreSqlOperationJournal Journal,
        PostgreSqlMessagingStore Store, AtomicOriginal Original, OperationDecision<TResult> Persisted, MessagePreparedStage? Stage);
}

internal sealed record AtomicOriginal(OperationIdentity Identity, CapabilityTarget Target, string RequestedScope,
    OperationFingerprint[] Fingerprints, OperationFingerprint Fingerprint, OperationStoredResult Result,
    OperationRetentionPolicy Retention, byte[] Mutation, OperationProtectionChangeRequest? Protection, object? Authority);

internal sealed record AtomicWrite(OperationJournalRecord? Existing = null, OperationJournalTimes? Times = null, MessageStageReceipt? Receipt = null);
