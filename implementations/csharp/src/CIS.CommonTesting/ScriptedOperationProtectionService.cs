using CIS.Operations;
using CIS.Transactions;

namespace CIS.CommonTesting;

/// <summary>The public protection-service method invoked by an application test.</summary>
public enum ScriptedOperationProtectionCallKind
{
    /// <summary>Request the admission for a declared change set.</summary>
    Authorize,

    /// <summary>Bind the existing target on the original context.</summary>
    LockTarget,

    /// <summary>Apply the declared changes on the original context.</summary>
    Apply,

    /// <summary>Inspect detached protection facts.</summary>
    Inspect
}

/// <summary>Bounded call metadata for observing order and exact original-context participation.</summary>
/// <param name="Kind">The invoked public method.</param>
/// <param name="Context">The original context for LockTarget and Apply.</param>
/// <param name="InitialOperation">The supplied operation reference for an initial attachment.</param>
public sealed record ScriptedOperationProtectionCall(ScriptedOperationProtectionCallKind Kind,
    ILocalTransactionContext? Context = null, OperationReference? InitialOperation = null);

/// <summary>Supplies ordered logical lifecycle protection outcomes through the public application port.</summary>
/// <remarks>The handles bind scripted calls together and carry no production authority. This substitute performs no
/// authorization, native locking, inspection or persistence, and never marks or completes a transaction.</remarks>
public sealed class ScriptedOperationProtectionService : IOperationProtectionService
{
    private readonly object gate = new();
    private readonly Queue<Step> scripts = new();
    private readonly List<ScriptedOperationProtectionCall> calls = [];
    private readonly int scriptCapacity;
    private readonly int recordingCapacity;

    /// <summary>Bounds the ordered script queue and the retained call list independently.</summary>
    public ScriptedOperationProtectionService(int scriptCapacity = 16, int recordingCapacity = 16)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scriptCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scriptCapacity, 65_536);
        ArgumentOutOfRangeException.ThrowIfLessThan(recordingCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(recordingCapacity, 65_536);

        this.scriptCapacity = scriptCapacity;
        this.recordingCapacity = recordingCapacity;
    }

    /// <summary>Gets a detached snapshot with no retained requests, results or authorization handles.</summary>
    public IReadOnlyList<ScriptedOperationProtectionCall> Calls
    {
        get
        {
            lock (gate)
            {
                return Array.AsReadOnly(calls.ToArray());
            }
        }
    }

    /// <summary>Gets the number of unconsumed steps.</summary>
    public int PendingScripts
    {
        get
        {
            lock (gate)
            {
                return scripts.Count;
            }
        }
    }

    /// <summary>Queues a disposition. Authorized issues an inert handle for the supplied request.</summary>
    public void EnqueueAuthorization(OperationProtectionAuthorizationDisposition disposition)
    {
        if (!Enum.IsDefined(disposition))
        {
            throw new ArgumentOutOfRangeException(nameof(disposition));
        }

        Add(new(ScriptedOperationProtectionCallKind.Authorize, disposition, null));
    }

    /// <summary>Queues a disposition. Locked issues an inert handle for the exact context and admission.</summary>
    public void EnqueueLock(OperationProtectionChangeDisposition disposition)
    {
        if (!Enum.IsDefined(disposition))
        {
            throw new ArgumentOutOfRangeException(nameof(disposition));
        }

        Add(new(ScriptedOperationProtectionCallKind.LockTarget, disposition, null));
    }

    /// <summary>Queues the supplied mutation outcomes without changing the transaction.</summary>
    public void EnqueueApply(OperationProtectionChangeResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Add(new(ScriptedOperationProtectionCallKind.Apply, result, null));
    }

    /// <summary>Queues the supplied inspection outcome without opening a read owner.</summary>
    public void EnqueueInspection(OperationProtectionInspection result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Add(new(ScriptedOperationProtectionCallKind.Inspect, result, null));
    }

    /// <summary>Queues an original fault for the selected method, including faulted scripted cancellation.</summary>
    public void EnqueueFailure(ScriptedOperationProtectionCallKind kind, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        Add(new(kind, null, exception));
    }

    /// <inheritdoc />
    public Task<OperationProtectionAuthorization> AuthorizeChangeAsync(OperationProtectionChangeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Take(new(ScriptedOperationProtectionCallKind.Authorize), value =>
        {
            var disposition = (OperationProtectionAuthorizationDisposition)value;
            TargetMode mode = request.Target switch
            {
                null => TargetMode.None,
                { ExistingReference: not null } => TargetMode.Existing,
                _ => TargetMode.Initial
            };

            return new OperationProtectionAuthorization(disposition,
                disposition == OperationProtectionAuthorizationDisposition.Authorized ? new ScriptedAuthorization(this, mode) : null);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<OperationProtectionLockResult> LockTargetAsync(ILocalTransactionContext context, AuthorizedProtectionChange authorizedChange,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizedChange);
        return Take(new(ScriptedOperationProtectionCallKind.LockTarget, context), value =>
        {
            var disposition = (OperationProtectionChangeDisposition)value;
            return new OperationProtectionLockResult(disposition,
                disposition == OperationProtectionChangeDisposition.Locked ? new ScriptedLock(context, authorizedChange) : null);
        }, cancellationToken, () => TryBeginLock(authorizedChange));
    }

    /// <inheritdoc />
    public Task<OperationProtectionChangeResult> ApplyAsync(ILocalTransactionContext context, AuthorizedProtectionChange authorizedChange,
        OperationReference? initialOperation = null, LockedOperationTarget? lockedTarget = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizedChange);
        return Take(new(ScriptedOperationProtectionCallKind.Apply, context, initialOperation), value => (OperationProtectionChangeResult)value,
            cancellationToken, () => TryBeginApply(context, authorizedChange, initialOperation, lockedTarget));
    }

    /// <inheritdoc />
    public Task<OperationProtectionInspection> InspectAsync(OperationProtectionInspectionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Take(new(ScriptedOperationProtectionCallKind.Inspect), value => (OperationProtectionInspection)value, cancellationToken);
    }

    private void Add(Step step)
    {
        lock (gate)
        {
            if (scripts.Count == scriptCapacity)
            {
                throw new InvalidOperationException("The configured protection script capacity has been reached.");
            }

            scripts.Enqueue(step);
        }
    }

    private Task<T> Take<T>(ScriptedOperationProtectionCall call, Func<object, T> result, CancellationToken token, Func<bool>? admit = null)
    {
        if (token.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(token);
        }

        lock (gate)
        {
            if (token.IsCancellationRequested)
            {
                return Task.FromCanceled<T>(token);
            }
            if (calls.Count == recordingCapacity)
            {
                return Task.FromException<T>(new InvalidOperationException("The configured protection recording capacity has been reached."));
            }
            if (!scripts.TryPeek(out Step? step) || step.Kind != call.Kind)
            {
                return Task.FromException<T>(new InvalidOperationException("No matching protection outcome is scripted for this call."));
            }
            if (admit is not null && !admit())
            {
                return Task.FromException<T>(new InvalidOperationException("Use the original scripted protection admission and target context."));
            }

            scripts.Dequeue();
            calls.Add(call);
            return step.Exception is { } fault ? Task.FromException<T>(fault) : Task.FromResult(result(step.Result!));
        }
    }

    private bool TryBeginLock(AuthorizedProtectionChange change)
    {
        if (change is not ScriptedAuthorization { Mode: TargetMode.Existing, Phase: ScriptPhase.Authorized } scripted
            || !ReferenceEquals(scripted.Issuer, this))
        {
            return false;
        }

        scripted.Phase = ScriptPhase.LockAttempted;
        return true;
    }

    private bool TryBeginApply(ILocalTransactionContext context, AuthorizedProtectionChange change, OperationReference? initial, LockedOperationTarget? locked)
    {
        if (change is not ScriptedAuthorization scripted || !ReferenceEquals(scripted.Issuer, this))
        {
            return false;
        }

        bool bound = scripted.Mode switch
        {
            TargetMode.Existing => scripted.Phase == ScriptPhase.LockAttempted && initial is null && locked is ScriptedLock proof
                && ReferenceEquals(proof.Change, change) && ReferenceEquals(proof.Context, context),
            TargetMode.Initial => scripted.Phase == ScriptPhase.Authorized && initial is not null && locked is null,
            _ => scripted.Phase == ScriptPhase.Authorized && initial is null && locked is null
        };
        if (bound)
        {
            scripted.Phase = ScriptPhase.ApplyAttempted;
        }

        return bound;
    }

    private sealed record Step(ScriptedOperationProtectionCallKind Kind, object? Result, Exception? Exception);

    private enum TargetMode
    {
        None,
        Initial,
        Existing
    }

    private enum ScriptPhase
    {
        Authorized,
        LockAttempted,
        ApplyAttempted
    }

    private sealed class ScriptedAuthorization(ScriptedOperationProtectionService issuer, TargetMode mode) : AuthorizedProtectionChange
    {
        internal ScriptedOperationProtectionService Issuer { get; } = issuer;
        internal TargetMode Mode { get; } = mode;
        internal ScriptPhase Phase
        {
            get; set;
        }
    }

    private sealed class ScriptedLock(ILocalTransactionContext context, AuthorizedProtectionChange change) : LockedOperationTarget
    {
        internal ILocalTransactionContext Context { get; } = context;
        internal AuthorizedProtectionChange Change { get; } = change;
    }
}
