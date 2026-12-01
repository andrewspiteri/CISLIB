using CIS.Security;
using CIS.Transactions;

namespace CIS.Operations;

/// <summary>Selected journal capability for explicit lifecycle retention and detached inspection.</summary>
/// <remarks>All methods participate through the provided context, retain no handles and never complete the owner.
/// Requests are resolved and authorized by the coordinator before the caller enters lock-bearing work.</remarks>
public interface IOperationProtectionJournal : IOperationRetentionJournal
{
    /// <summary>Locks and verifies the exact committed operation before any lifecycle header is acquired.</summary>
    Task<OperationProtectionChangeDisposition> LockTargetAsync(ILocalTransactionContext context, ProtectionOperationBinding operation,
        CancellationToken cancellationToken);

    /// <summary>Validates retained evidence under the required locks and applies one canonical bounded change set.</summary>
    Task<OperationProtectionChangeResult> ApplyAsync(ILocalTransactionContext context, IReadOnlyList<BoundProtectionChange> changes,
        ProtectionOperationBinding? operation, CancellationToken cancellationToken);

    /// <summary>Reads authoritative detached metadata under a separately authorized read scope.</summary>
    Task<OperationProtectionInspectionBatch> InspectAsync(ILocalTransactionContext context, BoundProtectionInspection inspection,
        CancellationToken cancellationToken);

    /// <summary>Records anchors for one bounded page of committed terminal headers.</summary>
    Task<OperationProtectionAnchorBatch> AnchorReleasedAsync(ILocalTransactionContext context, BoundProtectionAnchor request,
        CancellationToken cancellationToken);
}

/// <summary>Original-context relationship the adapter must verify for an exact operation.</summary>
public enum ProtectionOperationSource
{
    /// <summary>The same native owner holds its freshly prepared final result.</summary>
    OwnPrepared,

    /// <summary>The existing committed occupation is locked on the same native owner.</summary>
    ExistingLocked,

    /// <summary>One matching replay is only confirming the original attachment or closed intent.</summary>
    ReplayedConfirmation
}

/// <summary>The actual and exact operation binding passed by the coordinator to its selected journal.</summary>
/// <remarks>The decoder predicate accepts detached original bytes and must not access native handles or lifecycle state.</remarks>
public sealed record ProtectionOperationBinding(OperationReference Reference, string DatabaseName, CapabilityTarget Resource,
    ProtectionOperationSource Source, OperationFingerprint? Fingerprint, IReadOnlyList<OperationContract> ReadableResultContracts,
    int MaximumResultBytes, Func<OperationStoredResult, bool> CanReadResult);

/// <summary>A resolved mutation plus its immutable configured ownership boundary and explicit policy selection.</summary>
public sealed record BoundProtectionChange(OperationProtectionChangeKind Kind, ProtectionReference Reference,
    IReadOnlyList<string> AllowedOperationNames, OperationContract? ExpectedPolicy, OperationProtectionPolicy? CreationPolicy);

/// <summary>One resolved detached metadata inspection.</summary>
public sealed record BoundProtectionInspection(OperationProtectionInspectionKind Kind, ProtectionReference? Protection,
    ProtectionOperationBinding? Operation, int MaximumRows, Guid? AfterIncarnationId, IReadOnlyList<string>? AllowedOperationNames = null);

/// <summary>Adapter evidence for the exact requested inspection and optional last applicable membership key.</summary>
public sealed record OperationProtectionInspectionBatch(OperationProtectionInspectionDisposition Disposition,
    OperationProtectionHeader? Header = null, IReadOnlyList<OperationProtectionMembership>? Memberships = null,
    OperationJournalTimes? BaseTimes = null, OperationJournalTimes? EffectiveTimes = null, Guid? AfterIncarnationId = null,
    OperationRetainedRepresentation? Representation = null);

/// <summary>A resolved, bounded anchor batch for one actual resource and registered kind.</summary>
public sealed record BoundProtectionAnchor(string DatabaseName, string Kind, string Scope, CapabilityTarget Resource,
    IReadOnlyList<string> AllowedOperationNames, int MaximumRows, string? AfterLifecycleId);

/// <summary>Adapter anchor candidates and bounded traversal progress before completion of the owned batch.</summary>
public sealed record OperationProtectionAnchorBatch(int CandidateAnchors, int IncompatibleCandidates, string? AfterLifecycleId,
    int ConsideredCandidates = 0, int SkippedLocked = 0);
