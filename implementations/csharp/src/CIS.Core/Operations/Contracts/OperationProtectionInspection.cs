using CIS.Security;
using CIS.Transactions;

namespace CIS.Operations;

/// <summary>One authorized inspection shape.</summary>
public enum OperationProtectionInspectionKind
{
    /// <summary>Inspect the exact lifecycle generation.</summary>
    Header,

    /// <summary>Inspect one exact operation incarnation and all of its bounded memberships.</summary>
    Operation,

    /// <summary>Inspect a bounded member page for one exact lifecycle generation.</summary>
    Members
}

/// <summary>Untrusted addressing for an explicitly authorized inspection.</summary>
public sealed class OperationProtectionInspectionRequest
{
    private OperationProtectionInspectionRequest(OperationProtectionInspectionKind kind, OperationProtectionLocator? protection,
        OperationLookupRequest? operationRequest, OperationReference? reference, int maximumRows, OperationProtectionMemberContinuation? continuation)
    {
        Kind = kind;
        Protection = protection;
        OperationRequest = operationRequest;
        Reference = reference;
        MaximumRows = OperationProtectionPage.Size(maximumRows);
        Continuation = continuation;
    }

    /// <summary>Gets the inspection shape.</summary>
    public OperationProtectionInspectionKind Kind
    {
        get;
    }

    /// <summary>Gets the header or member-page locator.</summary>
    public OperationProtectionLocator? Protection
    {
        get;
    }

    /// <summary>Gets the requested scope and identity for exact operation inspection.</summary>
    public OperationLookupRequest? OperationRequest
    {
        get;
    }

    /// <summary>Gets the exact operation incarnation to inspect.</summary>
    public OperationReference? Reference
    {
        get;
    }

    /// <summary>Gets the maximum page size.</summary>
    public int MaximumRows
    {
        get;
    }

    /// <summary>Gets the prior continuation for the same resolved header.</summary>
    public OperationProtectionMemberContinuation? Continuation
    {
        get;
    }

    /// <summary>Requests metadata about the exact header generation.</summary>
    public static OperationProtectionInspectionRequest Header(OperationProtectionLocator protection)
    {
        ArgumentNullException.ThrowIfNull(protection);
        return new(OperationProtectionInspectionKind.Header, protection, null, null, 1, null);
    }

    /// <summary>Requests a bounded page of detached membership metadata for the exact header generation.</summary>
    public static OperationProtectionInspectionRequest Members(OperationProtectionLocator protection,
        int maximumRows = 256, OperationProtectionMemberContinuation? continuation = null)
    {
        ArgumentNullException.ThrowIfNull(protection);
        return new(OperationProtectionInspectionKind.Members, protection, null, null, maximumRows, continuation);
    }

    /// <summary>Requests base and effective retention facts for one exact operation incarnation.</summary>
    public static OperationProtectionInspectionRequest Operation(OperationLookupRequest operation, OperationReference reference)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(reference);
        return new(OperationProtectionInspectionKind.Operation, null, operation, reference, 16, null);
    }
}

/// <summary>Opaque progress for one exact authorized lifecycle member listing.</summary>
public sealed class OperationProtectionMemberContinuation
{
    internal OperationProtectionMemberContinuation(ProtectionReference protection, Guid afterIncarnationId)
    {
        Protection = protection;
        AfterIncarnationId = afterIncarnationId;
    }

    internal ProtectionReference Protection
    {
        get;
    }
    internal Guid AfterIncarnationId
    {
        get;
    }
}

/// <summary>Result of authorized inspection of an exact identity.</summary>
public enum OperationProtectionInspectionDisposition
{
    /// <summary>The exact requested evidence was observed.</summary>
    Found,

    /// <summary>The exact target was absent in the fresh read.</summary>
    Missing,

    /// <summary>The operation key is occupied by another incarnation.</summary>
    StaleOperation,

    /// <summary>The retained evidence cannot be interpreted safely.</summary>
    Incompatible,

    /// <summary>The current caller did not authorize disclosure.</summary>
    Denied,

    /// <summary>This action has no configured inspection capability.</summary>
    Disabled,

    /// <summary>The selected journal cannot inspect lifecycle retention.</summary>
    Unsupported,

    /// <summary>The current attempt could not establish a read observation.</summary>
    Unavailable
}

/// <summary>Detached metadata for retained-reader rollout decisions, without payload bytes.</summary>
public sealed record OperationRetainedRepresentation(OperationContract FingerprintContract, OperationContract? ResultContract, int? ResultBytes);

/// <summary>A detached inspection and its fresh read owner's actual completion.</summary>
public sealed record OperationProtectionInspection(OperationProtectionInspectionDisposition Disposition,
    OperationProtectionHeader? Header = null, IReadOnlyList<OperationProtectionMembership>? Memberships = null,
    OperationJournalTimes? BaseTimes = null, OperationJournalTimes? EffectiveTimes = null,
    OperationRetainedRepresentation? Representation = null, OperationProtectionMemberContinuation? Continuation = null,
    TransactionCompletion? ReadScopeCompletion = null);

/// <summary>One explicit bounded release-anchor batch for one registered kind and trusted scope.</summary>
public sealed class OperationProtectionAnchorRequest
{
    /// <summary>Copies the untrusted request without selecting a schedule or opening a transaction.</summary>
    public OperationProtectionAnchorRequest(string kind, string requestedScope, int maximumRows = 256,
        OperationProtectionAnchorContinuation? continuation = null)
    {
        Kind = OperationText.Alias(kind, nameof(kind));
        RequestedScope = OperationText.Utf8(requestedScope, 256, nameof(requestedScope));
        MaximumRows = OperationProtectionPage.Size(maximumRows);
        Continuation = continuation;
    }

    /// <summary>Gets the registered protection kind.</summary>
    public string Kind
    {
        get;
    }

    /// <summary>Gets the requested scope for trusted resolution.</summary>
    public string RequestedScope
    {
        get;
    }

    /// <summary>Gets the maximum candidate window, up to 256.</summary>
    public int MaximumRows
    {
        get;
    }

    /// <summary>Gets optional progress from the same authorized owner and kind.</summary>
    public OperationProtectionAnchorContinuation? Continuation
    {
        get;
    }
}

/// <summary>Opaque progress for one authorized scope and kind.</summary>
public sealed class OperationProtectionAnchorContinuation
{
    internal OperationProtectionAnchorContinuation(BoundProtectionAnchor batch, string afterLifecycleId)
    {
        DatabaseName = batch.DatabaseName;
        Kind = batch.Kind;
        Scope = batch.Scope;
        Resource = batch.Resource;
        AfterLifecycleId = afterLifecycleId;
    }

    internal string DatabaseName
    {
        get;
    }
    internal string Kind
    {
        get;
    }
    internal string Scope
    {
        get;
    }
    internal CapabilityTarget Resource
    {
        get;
    }
    internal string AfterLifecycleId
    {
        get;
    }
}

/// <summary>Candidate anchor facts and the actual state of the explicitly owned maintenance batch.</summary>
public sealed record OperationProtectionAnchorResult(OperationMaintenanceDisposition Disposition, int? CandidateAnchors = null,
    int? IncompatibleCandidates = null, int? ConsideredCandidates = null, int? SkippedLocked = null,
    TransactionCompletion? Completion = null, OperationProtectionAnchorContinuation? Continuation = null)
{
    /// <summary>Gets confirmed anchors only when the owned maintenance transaction is known committed.</summary>
    public int? ConfirmedAnchors => Completion?.Outcome == TransactionOutcome.Committed ? CandidateAnchors : null;
}

/// <summary>Explicit maintenance for release-time anchoring, independent of original application participation.</summary>
public interface IOperationProtectionMaintenance
{
    /// <summary>Authorizes one target, then anchors and settles at most one candidate window on its own context.</summary>
    Task<OperationProtectionAnchorResult> AnchorReleasedAsync(OperationProtectionAnchorRequest request,
        CancellationToken cancellationToken = default);
}

internal static class OperationProtectionPage
{
    internal static int Size(int maximumRows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumRows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumRows, 256);
        return maximumRows;
    }
}
