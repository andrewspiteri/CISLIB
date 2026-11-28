using CIS.Operations.Hosting;
using CIS.Security;
using CIS.Security.Hosting;
using CIS.Transactions;

namespace CIS.Operations;

internal sealed partial class OperationProtectionService(IServiceProvider services, OperationDefinition[] operations,
    OperationProtectionKindDefinition[] kinds, LocalApplicationIdentity application, ICapabilityAuthorizer authorizer,
    ICallerContextAccessor callers, IOperationJournal selectedJournal, ILocalTransactionFactory transactions)
    : IOperationProtectionService, IOperationProtectionMaintenance
{
    private readonly object origin = new();
    private readonly ILocalTransactionFactory transactionFactory = transactions;

    public async Task<OperationProtectionAuthorization> AuthorizeChangeAsync(OperationProtectionChangeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (ProtectionJournal is null)
        {
            return new(OperationProtectionAuthorizationDisposition.Unsupported);
        }

        if (CaptureCaller() is not { } caller)
        {
            return new(OperationProtectionAuthorizationDisposition.Denied);
        }

        ResolvedProtectionTarget? target = null;
        if (request.Target is { } requestedTarget)
        {
            OperationDefinition definition = GetOperation(requestedTarget.Operation.OperationName);
            if (definition.RetentionCapabilities.Count == 0)
            {
                return new(OperationProtectionAuthorizationDisposition.Disabled);
            }

            target = await ResolveOperationAsync(definition, requestedTarget.Operation, requestedTarget.ExistingReference,
                caller, cancellationToken).ConfigureAwait(false);
            if (!await AuthorizeAsync(definition.RetentionCapabilities, target.Resource, caller, cancellationToken).ConfigureAwait(false)
                || (target.ExistingReference is { } existingReference && existingReference.Identity != target.Identity))
            {
                return new(OperationProtectionAuthorizationDisposition.Denied);
            }
        }

        var resolved = new List<BoundProtectionChange>(request.Changes.Count);
        string? databaseName = target?.Definition.DatabaseName;
        foreach (OperationProtectionChange item in request.Changes)
        {
            OperationProtectionKindDefinition kind = GetKind(item.Protection.Kind);
            bool attaches = item.Kind != OperationProtectionChangeKind.CloseAndRelease;
            IReadOnlyList<string> capabilities = attaches ? kind.AttachCapabilities : kind.ReleaseCapabilities;
            if (capabilities.Count == 0)
            {
                return new(OperationProtectionAuthorizationDisposition.Disabled);
            }

            OperationScope scope = await ResolveScopeAsync(kind.ScopeResolver, kind.Kind, item.Protection.RequestedScope,
                caller, cancellationToken).ConfigureAwait(false);
            var protection = new ProtectionReference(kind.DatabaseName, scope.Scope, Resource(scope),
                kind.Kind, item.Protection.LifecycleId, item.Protection.GenerationId);
            if (!await AuthorizeAsync(capabilities, protection.Resource, caller, cancellationToken).ConfigureAwait(false))
            {
                return new(OperationProtectionAuthorizationDisposition.Denied);
            }

            databaseName ??= kind.DatabaseName;
            if (databaseName != kind.DatabaseName || (target is not null && !MatchesBoundary(target, kind, protection)))
            {
                return new(OperationProtectionAuthorizationDisposition.Denied);
            }

            OperationProtectionPolicy? creation = item.Kind == OperationProtectionChangeKind.CreateAndAttach
                && kind.AcceptNewProtections && kind.CreationPolicy?.Contract == item.Policy ? kind.CreationPolicy : null;
            resolved.Add(new(item.Kind, protection, kind.AllowedOperationNames, item.Policy, creation));
        }

        if (!HasValidChangeGroups(resolved) || !ReferenceEquals(CurrentAuthority, caller.Authority))
        {
            return new(OperationProtectionAuthorizationDisposition.Denied);
        }

        resolved.Sort(CompareChanges);
        var authorized = new AdmittedProtectionChange(origin, caller.Authority, databaseName!, resolved.AsReadOnly(), target);
        return new(OperationProtectionAuthorizationDisposition.Authorized, authorized);
    }

    public async Task<OperationProtectionLockResult> LockTargetAsync(ILocalTransactionContext context,
        AuthorizedProtectionChange authorizedChange, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizedChange);
        try
        {
            if (authorizedChange is not AdmittedProtectionChange admitted || !CurrentAuthorization(admitted)
                || ProtectionJournal is not { } journal
                || Interlocked.CompareExchange(ref admitted.Spent, 1, 0) != 0
                || !ContextMatches(context, admitted.DatabaseName)
                || admitted.Operation is not { ExistingReference: { } reference } target
                || !OperationAdmission.TryReserveExistingProtection(context, admitted))
            {
                OperationAdmission.MarkRollbackOnly(context, "operations.protection_binding");
                return new(OperationProtectionChangeDisposition.InvalidBinding);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (context.IsRollbackOnly)
            {
                return new(OperationProtectionChangeDisposition.RollbackOnly);
            }

            OperationProtectionChangeDisposition disposition = await journal.LockTargetAsync(context,
                target.Bind(reference, ProtectionOperationSource.ExistingLocked), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!ValidContext(context, admitted))
            {
                disposition = OperationProtectionChangeDisposition.InvalidBinding;
            }
            else if (context.IsRollbackOnly)
            {
                disposition = OperationProtectionChangeDisposition.RollbackOnly;
            }

            if (disposition == OperationProtectionChangeDisposition.Locked)
            {
                return new(disposition, new BoundOperationTarget(context, admitted));
            }

            OperationAdmission.MarkRollbackOnly(context, "operations.protection_target_refused");
            return new(disposition);
        }
        catch
        {
            OperationAdmission.MarkRollbackOnly(context, "operations.protection_target_failed");
            throw;
        }
    }

    public async Task<OperationProtectionChangeResult> ApplyAsync(ILocalTransactionContext context,
        AuthorizedProtectionChange authorizedChange, OperationReference? initialOperation = null,
        LockedOperationTarget? lockedTarget = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizedChange);
        try
        {
            if (authorizedChange is not AdmittedProtectionChange admitted)
            {
                OperationAdmission.MarkRollbackOnly(context, "operations.protection_binding");
                return new([new(OperationProtectionChangeDisposition.InvalidBinding, RequestedGuaranteeSatisfied: false)]);
            }

            bool attachesExisting = admitted.Operation?.ExistingReference is not null;
            int expectedPhase = attachesExisting ? 1 : 0;
            if (!CurrentAuthorization(admitted)
                || Interlocked.CompareExchange(ref admitted.Spent, 2, expectedPhase) != expectedPhase
                || !ContextMatches(context, admitted.DatabaseName)
                || !TryBindOperation(context, admitted, initialOperation, lockedTarget, out ProtectionOperationBinding? operation)
                || ProtectionJournal is not { } journal
                || !OperationAdmission.TryEnterProtection(context, attachesExisting ? admitted : null))
            {
                OperationAdmission.MarkRollbackOnly(context, "operations.protection_binding");
                return Refused(admitted, OperationProtectionChangeDisposition.InvalidBinding);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (context.IsRollbackOnly)
            {
                return Refused(admitted, OperationProtectionChangeDisposition.RollbackOnly);
            }

            OperationProtectionChangeResult result = await journal.ApplyAsync(context, admitted.Changes, operation,
                cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The selected journal returned no protection outcome.");
            cancellationToken.ThrowIfCancellationRequested();
            if (!ValidContext(context, admitted))
            {
                OperationAdmission.MarkRollbackOnly(context, "operations.protection_binding");
                return Refused(admitted, OperationProtectionChangeDisposition.InvalidBinding);
            }

            if (result.Changes.Count != admitted.Changes.Count)
            {
                throw new InvalidOperationException("The selected journal must report one outcome for each declared protection change.");
            }

            if (!result.RequestedGuaranteeSatisfied)
            {
                OperationAdmission.MarkRollbackOnly(context, "operations.protection_change_refused");
                return result;
            }

            return context.IsRollbackOnly ? Refused(admitted, OperationProtectionChangeDisposition.RollbackOnly) : result;
        }
        catch
        {
            OperationAdmission.MarkRollbackOnly(context, "operations.protection_change_failed");
            throw;
        }
    }

    private IOperationProtectionJournal? ProtectionJournal
        => selectedJournal is IOperationProtectionJournal { SupportsLifecycleRetention: true } journal ? journal : null;

    private object? CurrentAuthority
        => callers is SecurityCallerState native ? native.CurrentAuthority : callers.Current;

    private AuthorizedCaller? CaptureCaller()
    {
        if (callers is SecurityCallerState native)
        {
            return native.CurrentAuthority is { Caller: { } caller } authority ? new(caller, authority) : null;
        }

        return callers.Current is { } projectedCaller ? new(projectedCaller, projectedCaller) : null;
    }

    private bool CurrentAuthorization(AdmittedProtectionChange change)
        => ReferenceEquals(change.Origin, origin) && ReferenceEquals(change.Authority, CurrentAuthority);

    private bool ValidContext(ILocalTransactionContext context, AdmittedProtectionChange change)
        => CurrentAuthorization(change) && ContextMatches(context, change.DatabaseName);

    private static bool ContextMatches(ILocalTransactionContext context, string databaseName)
        => context.DatabaseName == databaseName && context.Isolation == TransactionIsolation.ReadCommitted;

    private OperationDefinition GetOperation(string name) => operations.SingleOrDefault(item => item.Name == name)
        ?? throw new ArgumentException("Use a registered operation alias.", nameof(name));

    private OperationProtectionKindDefinition GetKind(string name) => kinds.SingleOrDefault(item => item.Kind == name)
        ?? throw new ArgumentException("Use a registered protection kind.", nameof(name));

    private CapabilityTarget Resource(OperationScope scope)
        => new(application.Application, application.Environment, scope.ResourceType, scope.ResourceIdentifier);

    private async ValueTask<OperationScope> ResolveScopeAsync(Func<IServiceProvider, IOperationScopeResolver> factory,
        string name, string requestedScope, AuthorizedCaller caller, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IOperationScopeResolver resolver = factory(services)
            ?? throw new InvalidOperationException("The scope resolver factory returned no resolver.");
        OperationScope scope = await resolver.ResolveAsync(name, requestedScope, caller.Caller, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The scope resolver returned no trusted scope.");
        cancellationToken.ThrowIfCancellationRequested();
        return scope;
    }

    private async ValueTask<ResolvedProtectionTarget> ResolveOperationAsync(OperationDefinition definition, OperationLookupRequest request,
        OperationReference? reference, AuthorizedCaller caller, CancellationToken cancellationToken)
    {
        OperationScope scope = await ResolveScopeAsync(definition.ScopeResolver, definition.Name, request.RequestedScope,
            caller, cancellationToken).ConfigureAwait(false);
        var identity = new OperationIdentity(application.Application, application.Environment, scope.Scope, definition.Name, request.Key);
        return new(definition, identity, Resource(scope), reference);
    }

    private async ValueTask<bool> AuthorizeAsync(IReadOnlyList<string> capabilities, CapabilityTarget resource,
        AuthorizedCaller caller, CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(caller.Authority, CurrentAuthority))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        AuthorizationDecision decision = await authorizer.AuthorizeAsync(capabilities, resource, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The capability authorizer returned no complete decision.");
        cancellationToken.ThrowIfCancellationRequested();
        return decision.IsAllowed && ReferenceEquals(caller.Authority, CurrentAuthority);
    }

    private static bool MatchesBoundary(ResolvedProtectionTarget target, OperationProtectionKindDefinition kind, ProtectionReference reference)
        => kind.AllowedOperationNames.Contains(target.Identity.OperationName, StringComparer.Ordinal)
            && target.Identity.Scope == reference.Scope && target.Resource == reference.Resource;

    private static bool HasValidChangeGroups(IEnumerable<BoundProtectionChange> changes)
    {
        foreach (IGrouping<(string Scope, string Kind, string LifecycleId), BoundProtectionChange> group in
            changes.GroupBy(change => (change.Reference.Scope, change.Reference.Kind, change.Reference.LifecycleId)))
        {
            BoundProtectionChange first = group.First();
            if (group.Any(item => item.Reference != first.Reference)
                || group.Count(item => item.Kind == OperationProtectionChangeKind.CloseAndRelease) > 1
                || group.Count(item => item.Kind != OperationProtectionChangeKind.CloseAndRelease) > 1)
            {
                return false;
            }
        }

        return true;
    }

    private static int CompareChanges(BoundProtectionChange left, BoundProtectionChange right)
    {
        int scopeOrder = OperationText.Utf8Encoding.GetBytes(left.Reference.Scope).AsSpan()
            .SequenceCompareTo(OperationText.Utf8Encoding.GetBytes(right.Reference.Scope));
        if (scopeOrder != 0)
        {
            return scopeOrder;
        }

        int kindOrder = string.CompareOrdinal(left.Reference.Kind, right.Reference.Kind);
        if (kindOrder != 0)
        {
            return kindOrder;
        }

        int lifecycleOrder = string.CompareOrdinal(left.Reference.LifecycleId, right.Reference.LifecycleId);
        return lifecycleOrder != 0 ? lifecycleOrder : left.Kind.CompareTo(right.Kind);
    }

    private static bool TryBindOperation(ILocalTransactionContext context, AdmittedProtectionChange change, OperationReference? initial,
        LockedOperationTarget? locked, out ProtectionOperationBinding? binding)
    {
        binding = null;
        if (change.Operation is not { } target)
        {
            return initial is null && locked is null;
        }

        if (target.ExistingReference is { } existing)
        {
            if (initial is not null || locked is not BoundOperationTarget bound
                || !ReferenceEquals(bound.Context, context) || !ReferenceEquals(bound.Change, change))
            {
                return false;
            }

            binding = target.Bind(existing, ProtectionOperationSource.ExistingLocked);
            return true;
        }

        if (initial is null || locked is not null || initial.Identity != target.Identity
            || OperationAdmission.FindExecution(context, initial) is not { } execution
            || execution.DatabaseName != target.Definition.DatabaseName || execution.Resource != target.Resource)
        {
            return false;
        }

        ProtectionOperationSource source = execution.Prepared ? ProtectionOperationSource.OwnPrepared : ProtectionOperationSource.ReplayedConfirmation;
        binding = target.Bind(initial, source, execution.Fingerprint);
        return true;
    }

    private static OperationProtectionChangeResult Refused(AdmittedProtectionChange change, OperationProtectionChangeDisposition disposition)
        => new(change.Changes.Select((_, index) => new OperationProtectionChangeOutcome(
            index == 0 ? disposition : OperationProtectionChangeDisposition.NotApplied, RequestedGuaranteeSatisfied: false)));

    private sealed record AuthorizedCaller(CallerContext Caller, object Authority);
}

internal sealed record ResolvedProtectionTarget(OperationDefinition Definition, OperationIdentity Identity, CapabilityTarget Resource,
    OperationReference? ExistingReference)
{
    internal ProtectionOperationBinding Bind(OperationReference reference, ProtectionOperationSource source, OperationFingerprint? fingerprint = null)
        => new(reference, Definition.DatabaseName, Resource, source, fingerprint, Definition.ReadableResultContracts,
            Definition.MaximumResultBytes, Definition.CanReadRetainedResult);
}
