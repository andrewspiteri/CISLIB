using System.Data.Common;
using System.Runtime.ExceptionServices;
using CIS.Operations.Hosting;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Operations;

internal sealed partial class OperationProtectionService
{
    public async Task<OperationProtectionInspection> InspectAsync(OperationProtectionInspectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (ProtectionJournal is not { } journal)
        {
            return new(OperationProtectionInspectionDisposition.Unsupported);
        }

        if (CaptureCaller() is not { } caller)
        {
            return new(OperationProtectionInspectionDisposition.Denied);
        }

        string databaseName;
        BoundProtectionInspection inspection;
        if (request.Protection is { } locator)
        {
            OperationProtectionKindDefinition kind = GetKind(locator.Kind);
            if (kind.InspectCapabilities.Count == 0)
            {
                return new(OperationProtectionInspectionDisposition.Disabled);
            }

            OperationScope scope = await ResolveScopeAsync(kind.ScopeResolver, kind.Kind, locator.RequestedScope,
                caller, cancellationToken).ConfigureAwait(false);
            var reference = new ProtectionReference(kind.DatabaseName, scope.Scope, Resource(scope), kind.Kind, locator.LifecycleId, locator.GenerationId);
            if (!await AuthorizeAsync(kind.InspectCapabilities, reference.Resource, caller, cancellationToken).ConfigureAwait(false))
            {
                return new(OperationProtectionInspectionDisposition.Denied);
            }

            if (request.Continuation is { } continuation && continuation.Protection != reference)
            {
                throw new ArgumentException("Use a member continuation only for the same resolved protection.", nameof(request));
            }

            databaseName = kind.DatabaseName;
            inspection = new(request.Kind, reference, null, request.MaximumRows, request.Continuation?.AfterIncarnationId, kind.AllowedOperationNames);
        }
        else
        {
            OperationLookupRequest lookup = request.OperationRequest!;
            OperationReference reference = request.Reference!;
            OperationDefinition definition = GetOperation(lookup.OperationName);
            if (definition.RetentionInspectionCapabilities.Count == 0)
            {
                return new(OperationProtectionInspectionDisposition.Disabled);
            }

            ResolvedProtectionTarget target = await ResolveOperationAsync(definition, lookup, reference, caller, cancellationToken).ConfigureAwait(false);
            if (!await AuthorizeAsync(definition.RetentionInspectionCapabilities, target.Resource, caller, cancellationToken).ConfigureAwait(false)
                || target.Identity != reference.Identity)
            {
                return new(OperationProtectionInspectionDisposition.Denied);
            }

            databaseName = definition.DatabaseName;
            inspection = new(request.Kind, null, target.Bind(reference, ProtectionOperationSource.ExistingLocked), request.MaximumRows, null);
        }

        ILocalTransaction owner;
        try
        {
            owner = await BeginOwnerAsync(databaseName, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException error) when (error.IsTransient && !cancellationToken.IsCancellationRequested)
        {
            return new(OperationProtectionInspectionDisposition.Unavailable);
        }

        OperationProtectionInspection? observed = null;
        ExceptionDispatchInfo? primary = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(caller.Authority, CurrentAuthority))
            {
                observed = new(OperationProtectionInspectionDisposition.Denied);
            }
            else
            {
                if (!ContextMatches(owner.Context, databaseName))
                {
                    throw new InvalidOperationException("The inspection owner must use the authorized database and ReadCommitted isolation.");
                }

                OperationProtectionInspectionBatch batch = await journal.InspectAsync(owner.Context, inspection, cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                observed = DetachInspection(inspection, batch);
            }
        }
        catch (DbException error) when (error.IsTransient && !cancellationToken.IsCancellationRequested)
        {
            observed = new(OperationProtectionInspectionDisposition.Unavailable);
        }
        catch (Exception error)
        {
            primary = ExceptionDispatchInfo.Capture(error);
        }

        ExceptionDispatchInfo? cleanup = await SettleReadAsync(owner).ConfigureAwait(false);
        primary?.Throw();
        if (observed?.Disposition == OperationProtectionInspectionDisposition.Denied
            || !ReferenceEquals(caller.Authority, CurrentAuthority))
        {
            return new(OperationProtectionInspectionDisposition.Denied);
        }

        if (observed?.Disposition != OperationProtectionInspectionDisposition.Found)
        {
            cleanup?.Throw();
        }

        return observed! with
        {
            ReadScopeCompletion = owner.Completion
        };
    }

    public async Task<OperationProtectionAnchorResult> AnchorReleasedAsync(OperationProtectionAnchorRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (ProtectionJournal is not { } journal)
        {
            return new(OperationMaintenanceDisposition.Disabled);
        }

        OperationProtectionKindDefinition kind = GetKind(request.Kind);
        if (kind.MaintenanceCapabilities.Count == 0)
        {
            return new(OperationMaintenanceDisposition.Disabled);
        }

        if (CaptureCaller() is not { } caller)
        {
            return new(OperationMaintenanceDisposition.Denied);
        }

        OperationScope scope = await ResolveScopeAsync(kind.ScopeResolver, kind.Kind, request.RequestedScope,
            caller, cancellationToken).ConfigureAwait(false);
        CapabilityTarget resource = Resource(scope);
        if (!await AuthorizeAsync(kind.MaintenanceCapabilities, resource, caller, cancellationToken).ConfigureAwait(false))
        {
            return new(OperationMaintenanceDisposition.Denied);
        }

        OperationProtectionAnchorContinuation? continuation = request.Continuation;
        if (continuation is not null && (continuation.DatabaseName != kind.DatabaseName || continuation.Kind != kind.Kind
            || continuation.Scope != scope.Scope || continuation.Resource != resource))
        {
            throw new ArgumentException("Use an anchor continuation only for the same resolved owner and kind.", nameof(request));
        }

        var bound = new BoundProtectionAnchor(kind.DatabaseName, kind.Kind, scope.Scope, resource, kind.AllowedOperationNames,
            request.MaximumRows, continuation?.AfterLifecycleId);
        ILocalTransaction owner = await BeginOwnerAsync(kind.DatabaseName, cancellationToken).ConfigureAwait(false);
        OperationProtectionAnchorResult? result = null;
        ExceptionDispatchInfo? primary = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(caller.Authority, CurrentAuthority))
            {
                if (!ContextMatches(owner.Context, kind.DatabaseName))
                {
                    throw new InvalidOperationException("The maintenance owner must use the authorized database and ReadCommitted isolation.");
                }

                OperationProtectionAnchorBatch batch = await journal.AnchorReleasedAsync(owner.Context, bound, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (ReferenceEquals(caller.Authority, CurrentAuthority))
                {
                    ValidateAnchorBatch(batch, bound.MaximumRows);
                    OperationProtectionAnchorContinuation? next = batch.AfterLifecycleId is { } after
                        ? new(bound, OperationText.Key(after, nameof(batch.AfterLifecycleId))) : null;
                    TransactionCompletion completion = await owner.CommitAsync(cancellationToken).ConfigureAwait(false);
                    result = new(OperationMaintenanceDisposition.Executed, batch.CandidateAnchors, batch.IncompatibleCandidates,
                        batch.ConsideredCandidates, batch.SkippedLocked, completion, next);
                }
            }

            if (result is null)
            {
                OperationAdmission.MarkRollbackOnly(owner.Context, "operations.protection_anchor_binding");
                _ = await owner.RollbackAsync().ConfigureAwait(false);
                result = new(OperationMaintenanceDisposition.Denied);
            }
        }
        catch (Exception error)
        {
            primary = ExceptionDispatchInfo.Capture(error);
        }
        finally
        {
            try
            {
                await owner.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                if (result is null)
                {
                    primary ??= ExceptionDispatchInfo.Capture(cleanup);
                }
            }
        }

        primary?.Throw();
        return result!;
    }

    private async Task<ILocalTransaction> BeginOwnerAsync(string databaseName, CancellationToken cancellationToken)
        => await transactionFactory.BeginAsync(databaseName, new LocalTransactionOptions { Isolation = TransactionIsolation.ReadCommitted },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The transaction factory returned no authoritative owner.");

    private static OperationProtectionInspection DetachInspection(BoundProtectionInspection inspection, OperationProtectionInspectionBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Disposition != OperationProtectionInspectionDisposition.Found)
        {
            return new(batch.Disposition);
        }

        IReadOnlyList<OperationProtectionMembership> memberships = batch.Memberships ?? [];
        if (memberships.Count > inspection.MaximumRows)
        {
            throw new InvalidOperationException("The journal exceeded the declared inspection bound.");
        }

        if (inspection.Protection is { } protection)
        {
            if (batch.Header?.Reference != protection
                || memberships.Any(member => member.Header.Reference != protection || !MemberMatchesResource(member, protection)))
            {
                return new(OperationProtectionInspectionDisposition.Incompatible);
            }

            var continuation = inspection.Kind == OperationProtectionInspectionKind.Members && batch.AfterIncarnationId is { } after
                ? new OperationProtectionMemberContinuation(protection, after) : null;
            return new(batch.Disposition, batch.Header, Array.AsReadOnly(memberships.ToArray()), Continuation: continuation);
        }

        ProtectionOperationBinding operation = inspection.Operation!;
        if (batch.BaseTimes is null || batch.EffectiveTimes is null || memberships.Any(member => member.Operation != operation.Reference
            || member.Header.Reference.DatabaseName != operation.DatabaseName || member.Header.Reference.Resource != operation.Resource
            || member.Header.Reference.Scope != operation.Reference.Identity.Scope))
        {
            return new(OperationProtectionInspectionDisposition.Incompatible);
        }

        return new(batch.Disposition, Memberships: Array.AsReadOnly(memberships.ToArray()), BaseTimes: batch.BaseTimes,
            EffectiveTimes: batch.EffectiveTimes, Representation: batch.Representation);
    }

    private static bool MemberMatchesResource(OperationProtectionMembership membership, ProtectionReference protection)
    {
        OperationIdentity identity = membership.Operation.Identity;
        return identity.Application == protection.Resource.Application && identity.Environment == protection.Resource.Environment
            && identity.Scope == protection.Scope;
    }

    private static void ValidateAnchorBatch(OperationProtectionAnchorBatch batch, int maximumRows)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.ConsideredCandidates < 0 || batch.ConsideredCandidates > maximumRows || batch.CandidateAnchors < 0
            || batch.IncompatibleCandidates < 0 || batch.SkippedLocked < 0
            || (long)batch.CandidateAnchors + batch.IncompatibleCandidates + batch.SkippedLocked > batch.ConsideredCandidates)
        {
            throw new InvalidOperationException("The journal reported invalid anchor batch counts.");
        }
    }

    private static async Task<ExceptionDispatchInfo?> SettleReadAsync(ILocalTransaction owner)
    {
        ExceptionDispatchInfo? first = null;
        try
        {
            _ = await owner.RollbackAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            first = ExceptionDispatchInfo.Capture(error);
        }

        try
        {
            await owner.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            first ??= ExceptionDispatchInfo.Capture(error);
        }

        return first;
    }
}
