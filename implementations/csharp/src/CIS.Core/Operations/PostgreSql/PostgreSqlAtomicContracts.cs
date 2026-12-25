using CIS.Messaging;
using CIS.Transactions;

namespace CIS.Operations.PostgreSql;

/// <summary>Additional facts for an explicitly selected conditional operation. None confers commit authority.</summary>
public enum PostgreSqlAtomicFailure
{
    /// <summary>Use the ordinary operation disposition.</summary>
    None,
    /// <summary>Current execution or lifecycle authority was refused.</summary>
    Denied,
    /// <summary>The selected provider, installed generation or active scope cannot run this plan.</summary>
    Incompatible,
    /// <summary>Native conditional evidence no longer matches the proposed decision.</summary>
    Stale,
    /// <summary>The required lifecycle guarantee could not be established.</summary>
    Protection,
    /// <summary>Memory or retained-envelope capacity was unavailable.</summary>
    Capacity,
    /// <summary>The selected outbox is closing or unavailable.</summary>
    Unavailable
}

/// <summary>One event on the registered route. Omit the event for a receipt-only operation.</summary>
public sealed record PostgreSqlAtomicEvent<TEvent>(TEvent Value, MessageSendOptions? Options = null);

/// <summary>Pure proposal over the owned normalized input. Only the deployed conditional function can validate it.</summary>
public sealed record PostgreSqlAtomicPlan<TMutation, TResult, TEvent>(TMutation Mutation,
    OperationDecision<TResult> Decision, OperationProtectionChangeRequest? Protection = null,
    PostgreSqlAtomicEvent<TEvent>? Outgoing = null);

/// <summary>Preparation creates no claim. Dispose an unused preparation to release its bounded outbox admission.</summary>
public sealed record PostgreSqlAtomicPreparation<TResult>(PostgreSqlPreparedOperation<TResult>? Prepared, PostgreSqlAtomicFailure Failure);

/// <summary>Uncommitted original or independent replay. Only a new Prepared result carries native staging evidence.</summary>
public sealed record PostgreSqlAtomicResult<TResult>(OperationExecution<TResult> Execution,
    PostgreSqlAtomicFailure Failure = PostgreSqlAtomicFailure.None, MessageStageReceipt? Receipt = null,
    OperationJournalTimes? Times = null);

/// <summary>Owned, single-use normalized intent. Apply in the originating service scope and await before owner completion.</summary>
public sealed class PostgreSqlPreparedOperation<TResult> : IAsyncDisposable
{
    private readonly TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<ILocalTransactionContext, CancellationToken, Task<PostgreSqlAtomicResult<TResult>>>? apply;
    private IDisposable? admission;
    private MessagePreparedStage? stage;

    internal PostgreSqlPreparedOperation(Func<ILocalTransactionContext, CancellationToken, Task<PostgreSqlAtomicResult<TResult>>> apply,
        IDisposable admission, MessagePreparedStage? stage)
    {
        this.apply = apply;
        this.admission = admission;
        this.stage = stage;
    }

    /// <summary>Spends this intent once, without retrying work or completing the original owner.</summary>
    public async Task<PostgreSqlAtomicResult<TResult>> ApplyAsync(ILocalTransactionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var execute = Interlocked.Exchange(ref apply, null)
            ?? throw new InvalidOperationException("The prepared original has already been applied or disposed.");
        try
        {
            return await execute(context, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>Abandons an unused proposal or joins an in-flight submission before returning.</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref apply, null) is not null)
        {
            Release();
        }

        return new(settled.Task);
    }

    private void Release()
    {
        try
        {
            Interlocked.Exchange(ref stage, null)?.Dispose();
            Interlocked.Exchange(ref admission, null)?.Dispose();
        }
        finally
        {
            settled.TrySetResult();
        }
    }
}
