using CIS.Operations.Hosting;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Operations.PostgreSql;

/// <summary>Facts from a separate committed-original observation. No outcome grants a new claim.</summary>
public enum PostgreSqlOriginalDisposition
{
    /// <summary>No row was observed. In-flight and unknown outcomes remain possible.</summary>
    NotObserved,
    /// <summary>The retained comparator matched and the original decision was readable.</summary>
    Replayed,
    /// <summary>The same key belongs to a different comparable input.</summary>
    KeyConflict,
    /// <summary>Matching duplicate protection remains after the result expired.</summary>
    ResultExpired,
    /// <summary>The deployed binding, comparator, stored representation or result codec is incompatible.</summary>
    Incompatible,
    /// <summary>Current execution or disclosure authority is missing.</summary>
    Denied,
    /// <summary>The independent read could not establish a committed observation.</summary>
    Unavailable
}

/// <summary>Only a matching replay carries a decision. Completion belongs to the independent read owner.</summary>
public sealed record PostgreSqlOriginalClassification<TResult>(PostgreSqlOriginalDisposition Disposition,
    OperationDecision<TResult>? Decision = null, OperationReference? Reference = null,
    TransactionCompletion? ReadScopeCompletion = null);

public sealed partial class PostgreSqlAtomicOperation<TRequest, TMutation, TResult, TEvent>
{
    /// <summary>Compares normalized intent with a committed original without planning or reserving new work.</summary>
    /// <remarks>Use for an existing-key indication or after refusal of speculative work. This method never
    /// starts a writer, stages an event, acquires a protection or retries. Absence does not prove rollback.</remarks>
    public async Task<PostgreSqlOriginalClassification<TResult>> ClassifyOriginalAsync(OperationRequest<TRequest> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.OperationName != contract.OperationName)
        {
            throw new ArgumentException("Use the registered participant's operation.", nameof(request));
        }

        if (services.GetService<IDurableOperationService>() is not ObservedDurableOperationService { Coordinator: { } coordinator } observed
            || coordinator.Definition(contract.OperationName) is not OperationDefinition<TRequest, TResult> definition
            || definition.DatabaseName != contract.DatabaseName
            || coordinator.Transactions is not LocalTransactionFactory
            || coordinator.Journal is not PostgreSqlOperationJournal { SupportsLifecycleRetention: true } journal
            || journal.Settings.Schema != contract.OperationSchema)
        {
            return new(PostgreSqlOriginalDisposition.Incompatible);
        }

        OperationObservation? observation = observed.Capture(contract.OperationName, lookup: true);
        string outcome = "failed";
        try
        {
            object? authority = coordinator.Authority;
            var scope = await coordinator.ResolveScopeAsync(definition, request.RequestedScope, cancellationToken).ConfigureAwait(false);
            string[] required = definition.ExecuteCapabilities.Union(definition.LookupCapabilities, StringComparer.Ordinal).ToArray();
            if (!ReferenceEquals(authority, coordinator.Authority)
                || !await coordinator.AuthorizeAsync(required, scope, cancellationToken).ConfigureAwait(false)
                || !ReferenceEquals(authority, coordinator.Authority))
            {
                outcome = "denied";
                return new(PostgreSqlOriginalDisposition.Denied);
            }

            var identity = coordinator.Identity(definition, scope, request.Key);
            var input = definition.Normalizer.Normalize(request.Input, scope)
                ?? throw new InvalidOperationException("The operation normalizer returned no owned input.");
            var fingerprints = DurableOperationService.Fingerprints(definition, input.Fingerprints);
            var read = await coordinator.ReadRetainedAsync(definition, identity, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (!ReferenceEquals(authority, coordinator.Authority)
                || !await coordinator.AuthorizeAsync(required, scope, cancellationToken).ConfigureAwait(false)
                || !ReferenceEquals(authority, coordinator.Authority))
            {
                read.Cleanup?.Throw();
                outcome = "denied";
                return new(PostgreSqlOriginalDisposition.Denied, ReadScopeCompletion: read.Completion);
            }

            if (read.Row is null)
            {
                read.Cleanup?.Throw();
                outcome = read.Unavailable ? "unavailable" : "not_found";
                return new(read.Unavailable ? PostgreSqlOriginalDisposition.Unavailable : PostgreSqlOriginalDisposition.NotObserved,
                    ReadScopeCompletion: read.Completion);
            }

            var replay = DurableOperationService.Replay(definition, identity, scope, fingerprints, read.Row);
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(authority, coordinator.Authority))
            {
                read.Cleanup?.Throw();
                outcome = "denied";
                return new(PostgreSqlOriginalDisposition.Denied, ReadScopeCompletion: read.Completion);
            }

            if (replay.Disposition != OperationExecutionDisposition.Replayed)
            {
                read.Cleanup?.Throw();
            }

            var disposition = replay.Disposition switch
            {
                OperationExecutionDisposition.Replayed => PostgreSqlOriginalDisposition.Replayed,
                OperationExecutionDisposition.KeyConflict => PostgreSqlOriginalDisposition.KeyConflict,
                OperationExecutionDisposition.ResultExpired => PostgreSqlOriginalDisposition.ResultExpired,
                _ => PostgreSqlOriginalDisposition.Incompatible
            };
            // The lookup timer has no execution-only key_conflict label.
            outcome = disposition switch
            {
                PostgreSqlOriginalDisposition.Replayed =>
                    replay.Decision!.Decision == OperationBusinessDecision.Succeeded ? "found_succeeded" : "found_rejected",
                PostgreSqlOriginalDisposition.ResultExpired => "result_expired",
                _ => "incompatible"
            };
            return new(disposition, replay.Decision, replay.Reference, read.Completion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally
        {
            OperationObservation.Attempt(() => observation?.Complete(outcome));
        }
    }
}
