using CIS.Security;
using CIS.Transactions;

namespace CIS.Operations;

/// <summary>Immutable elapsed-time guarantees captured by a newly created protection.</summary>
public sealed record OperationProtectionPolicy
{
    /// <summary>The supported lifecycle-retention interpretation.</summary>
    public const int RetentionFormat = 1;

    /// <summary>Copies a stable version and rounds positive tails up to whole microseconds.</summary>
    public OperationProtectionPolicy(OperationContract contract, TimeSpan resultTail, TimeSpan duplicateTail)
    {
        ArgumentNullException.ThrowIfNull(contract);
        if (resultTail <= TimeSpan.Zero || duplicateTail < resultTail)
        {
            throw new ArgumentOutOfRangeException(nameof(duplicateTail), "Use positive tails with duplicate retention at least as long as result retention.");
        }

        Contract = contract;
        ResultTail = RoundUp(resultTail);
        DuplicateTail = RoundUp(duplicateTail);
    }

    /// <summary>Gets the captured policy identifier and version.</summary>
    public OperationContract Contract
    {
        get;
    }

    /// <summary>Gets the full-result guarantee from the committed release anchor.</summary>
    public TimeSpan ResultTail
    {
        get;
    }

    /// <summary>Gets the duplicate-evidence guarantee from the committed release anchor.</summary>
    public TimeSpan DuplicateTail
    {
        get;
    }

    private static TimeSpan RoundUp(TimeSpan duration)
    {
        const long ticksPerMicrosecond = TimeSpan.TicksPerMicrosecond;
        long partialMicrosecond = duration.Ticks % ticksPerMicrosecond;
        return partialMicrosecond == 0
            ? duration
            : TimeSpan.FromTicks(checked(duration.Ticks + (ticksPerMicrosecond - partialMicrosecond)));
    }
}

/// <summary>Untrusted addressing for one lifecycle generation. The server resolves the actual resource.</summary>
public sealed record OperationProtectionLocator
{
    /// <summary>Copies a kind alias, requested scope, opaque lifecycle ID and exact generation.</summary>
    public OperationProtectionLocator(string kind, string requestedScope, string lifecycleId, Guid generationId)
    {
        Kind = OperationText.Alias(kind, nameof(kind));
        RequestedScope = OperationText.Utf8(requestedScope, 256, nameof(requestedScope));
        LifecycleId = OperationText.Key(lifecycleId, nameof(lifecycleId));
        GenerationId = generationId != Guid.Empty
            ? generationId
            : throw new ArgumentException("Supply the chosen nonempty lifecycle generation.", nameof(generationId));
    }

    /// <summary>Gets the registered protection kind.</summary>
    public string Kind
    {
        get;
    }

    /// <summary>Gets the requested scope for application resolution.</summary>
    public string RequestedScope
    {
        get;
    }

    /// <summary>Gets the immutable lifecycle identifier within its resolved owner and kind.</summary>
    public string LifecycleId
    {
        get;
    }

    /// <summary>Gets the exact generation chosen before first submission.</summary>
    public Guid GenerationId
    {
        get;
    }
}

/// <summary>Durable identity of one lifecycle generation. Constructing it grants no authority.</summary>
public sealed record ProtectionReference
{
    /// <summary>Copies an exact resolved database, scope, resource and lifecycle generation.</summary>
    public ProtectionReference(string databaseName, string scope, CapabilityTarget resource, string kind, string lifecycleId, Guid generationId)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (resource.ResourceType is null || resource.ResourceIdentifier is null)
        {
            throw new ArgumentException("A protection requires an exact resource.", nameof(resource));
        }

        DatabaseName = OperationText.Alias(databaseName, nameof(databaseName));
        Scope = OperationText.Utf8(scope, 256, nameof(scope));
        Resource = resource;
        Kind = OperationText.Alias(kind, nameof(kind));
        LifecycleId = OperationText.Key(lifecycleId, nameof(lifecycleId));
        GenerationId = generationId != Guid.Empty
            ? generationId
            : throw new ArgumentException("Supply the chosen nonempty lifecycle generation.", nameof(generationId));
    }

    /// <summary>Gets the authoritative registered database alias.</summary>
    public string DatabaseName
    {
        get;
    }

    /// <summary>Gets the canonical uniqueness scope.</summary>
    public string Scope
    {
        get;
    }

    /// <summary>Gets the server application/environment and exact authorized resource.</summary>
    public CapabilityTarget Resource
    {
        get;
    }

    /// <summary>Gets the registered protection kind.</summary>
    public string Kind
    {
        get;
    }

    /// <summary>Gets the immutable lifecycle identifier.</summary>
    public string LifecycleId
    {
        get;
    }

    /// <summary>Gets the immutable generation.</summary>
    public Guid GenerationId
    {
        get;
    }
}

/// <summary>One intended protection change.</summary>
public sealed class OperationProtectionChange
{
    private OperationProtectionChange(OperationProtectionChangeKind kind, OperationProtectionLocator protection, OperationContract? policy)
    {
        ArgumentNullException.ThrowIfNull(protection);
        Kind = kind;
        Protection = protection;
        Policy = policy;
    }

    /// <summary>Gets the requested mutation.</summary>
    public OperationProtectionChangeKind Kind
    {
        get;
    }

    /// <summary>Gets the untrusted address of the mutation target.</summary>
    public OperationProtectionLocator Protection
    {
        get;
    }

    /// <summary>Gets the expected captured policy for attachment.</summary>
    public OperationContract? Policy
    {
        get;
    }

    /// <summary>Requests atomic creation and attachment, or exact reuse of an existing protection.</summary>
    public static OperationProtectionChange CreateAndAttach(OperationProtectionLocator protection, OperationContract policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new(OperationProtectionChangeKind.CreateAndAttach, protection, policy);
    }

    /// <summary>Requests attachment to an existing protection generation and policy.</summary>
    public static OperationProtectionChange Attach(OperationProtectionLocator protection, OperationContract policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new(OperationProtectionChangeKind.Attach, protection, policy);
    }

    /// <summary>Requests terminal closure and release of the exact protection generation.</summary>
    public static OperationProtectionChange CloseAndRelease(OperationProtectionLocator protection)
        => new(OperationProtectionChangeKind.CloseAndRelease, protection, null);
}

/// <summary>The explicit protection mutations.</summary>
public enum OperationProtectionChangeKind
{
    /// <summary>Create and attach, or reuse an exact active header.</summary>
    CreateAndAttach,

    /// <summary>Attach to an existing active header.</summary>
    Attach,

    /// <summary>Close one header terminally and release all its members.</summary>
    CloseAndRelease
}

/// <summary>One operation target declared before the original lock-bearing work.</summary>
public sealed class OperationProtectionTarget
{
    private OperationProtectionTarget(OperationLookupRequest operation, OperationReference? existingReference)
    {
        ArgumentNullException.ThrowIfNull(operation);
        Operation = operation;
        ExistingReference = existingReference;
    }

    /// <summary>Gets the request to be resolved by the operation's resource policy.</summary>
    public OperationLookupRequest Operation
    {
        get;
    }

    /// <summary>Gets the exact preexisting incarnation, or null for an initial attempt.</summary>
    public OperationReference? ExistingReference
    {
        get;
    }

    /// <summary>Declares the operation to execute under the original context before attachment.</summary>
    public static OperationProtectionTarget Initial(OperationLookupRequest operation) => new(operation, null);

    /// <summary>Declares the exact committed operation to lock before application work.</summary>
    public static OperationProtectionTarget Existing(OperationLookupRequest operation, OperationReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return new(operation, reference);
    }
}

/// <summary>The complete set of requested changes and, for attachments, one declared operation target.</summary>
public sealed class OperationProtectionChangeRequest
{
    /// <summary>The maximum number of declared changes in one original context.</summary>
    public const int MaximumChanges = 16;

    /// <summary>Copies one bounded change set without starting any participant.</summary>
    public OperationProtectionChangeRequest(IEnumerable<OperationProtectionChange> changes, OperationProtectionTarget? target = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var copied = new List<OperationProtectionChange>();
        foreach (OperationProtectionChange change in changes)
        {
            ArgumentNullException.ThrowIfNull(change);
            if (copied.Count == MaximumChanges)
            {
                throw new ArgumentException("Declare at most sixteen changes in one context.", nameof(changes));
            }

            copied.Add(change);
        }

        bool attaches = copied.Any(change => change.Kind != OperationProtectionChangeKind.CloseAndRelease);
        if (copied.Count == 0 || attaches != (target is not null))
        {
            throw new ArgumentException("Declare a nonempty change set and an operation target exactly when attaching.", nameof(changes));
        }

        Changes = copied.AsReadOnly();
        Target = target;
    }

    /// <summary>Gets the complete immutable change set.</summary>
    public IReadOnlyList<OperationProtectionChange> Changes
    {
        get;
    }

    /// <summary>Gets the declared operation target, or null for header-only changes.</summary>
    public OperationProtectionTarget? Target
    {
        get;
    }
}

/// <summary>Admission outcome before any original-context lock or mutation.</summary>
public enum OperationProtectionAuthorizationDisposition
{
    /// <summary>Fresh authorization produced a request-local admission.</summary>
    Authorized,

    /// <summary>The actual caller, resource or operation boundary did not authorize the request.</summary>
    Denied,

    /// <summary>A required action lacks configured authority.</summary>
    Disabled,

    /// <summary>The selected journal does not support lifecycle retention.</summary>
    Unsupported
}

/// <summary>Result of authorizing one complete change set.</summary>
public sealed record OperationProtectionAuthorization(OperationProtectionAuthorizationDisposition Disposition, AuthorizedProtectionChange? Change = null);

/// <summary>Opaque one-attempt admission issued by the selected protection service.</summary>
/// <remarks>Derived substitute tokens confer no production authority.</remarks>
public abstract class AuthorizedProtectionChange
{
    /// <summary>Allows a substitute protection service to issue its own opaque tokens.</summary>
    protected AuthorizedProtectionChange()
    {
    }
}

internal sealed class AdmittedProtectionChange : AuthorizedProtectionChange
{
    internal AdmittedProtectionChange(object origin, object authority, string databaseName,
        IReadOnlyList<BoundProtectionChange> changes, ResolvedProtectionTarget? operation)
    {
        Origin = origin;
        Authority = authority;
        DatabaseName = databaseName;
        Changes = changes;
        Operation = operation;
    }

    internal object Origin
    {
        get;
    }
    internal object Authority
    {
        get;
    }
    internal string DatabaseName
    {
        get;
    }
    internal IReadOnlyList<BoundProtectionChange> Changes
    {
        get;
    }
    internal ResolvedProtectionTarget? Operation
    {
        get;
    }
    internal int Spent;
}

/// <summary>Opaque proof issued by the selected protection service for an existing operation target.</summary>
/// <remarks>Derived substitute tokens confer no production lock or authority.</remarks>
public abstract class LockedOperationTarget
{
    /// <summary>Allows a substitute protection service to issue its own opaque tokens.</summary>
    protected LockedOperationTarget()
    {
    }
}

internal sealed class BoundOperationTarget : LockedOperationTarget
{
    internal BoundOperationTarget(ILocalTransactionContext context, AdmittedProtectionChange change)
    {
        Context = context;
        Change = change;
    }

    internal ILocalTransactionContext Context
    {
        get;
    }
    internal AdmittedProtectionChange Change
    {
        get;
    }
}

/// <summary>The original-context binding result and its token when the operation was locked.</summary>
public sealed record OperationProtectionLockResult(OperationProtectionChangeDisposition Disposition, LockedOperationTarget? Target = null);

/// <summary>One protection fact, independent of application transaction completion.</summary>
public enum OperationProtectionChangeDisposition
{
    /// <summary>The exact existing operation was locked for attachment.</summary>
    Locked,

    /// <summary>The mutation is staged on the original context.</summary>
    Staged,

    /// <summary>The exact immutable association already existed.</summary>
    AlreadyAttached,

    /// <summary>The exact protection already had a terminal closure.</summary>
    AlreadyClosed,

    /// <summary>The terminal protection refuses a new association.</summary>
    Closed,

    /// <summary>The requested protection does not exist.</summary>
    MissingProtection,

    /// <summary>The lifecycle identifier is bound to another generation.</summary>
    GenerationMismatch,

    /// <summary>The captured policy differs from the requested immutable policy.</summary>
    PolicyMismatch,

    /// <summary>The committed original is logically expired for new attachment.</summary>
    ResultExpired,

    /// <summary>The original evidence or expected initial association is absent.</summary>
    OriginalEvidenceMissing,

    /// <summary>The full operation identity is occupied by another incarnation.</summary>
    StaleOperation,

    /// <summary>The operation has its maximum number of distinct memberships.</summary>
    AssociationLimit,

    /// <summary>The evidence or required metadata cannot be safely interpreted.</summary>
    Incompatible,

    /// <summary>The supplied context, target or admission differs from the authorized binding.</summary>
    InvalidBinding,

    /// <summary>The original context already prohibits commit.</summary>
    RollbackOnly,

    /// <summary>Another required change failed and this change was not attempted.</summary>
    NotApplied,

    /// <summary>New creation for this protection kind is disabled.</summary>
    Disabled
}

/// <summary>One staged, idempotent or refused change and its observed header when available.</summary>
public sealed record OperationProtectionChangeOutcome(OperationProtectionChangeDisposition Disposition, bool RequestedGuaranteeSatisfied,
    OperationProtectionHeader? Header = null);

/// <summary>Results in canonical header order, with attachment preceding closure of the same header.</summary>
public sealed class OperationProtectionChangeResult
{
    /// <summary>Copies a bounded nonempty outcome set without claiming commit.</summary>
    public OperationProtectionChangeResult(IEnumerable<OperationProtectionChangeOutcome> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var copied = new List<OperationProtectionChangeOutcome>();
        foreach (OperationProtectionChangeOutcome change in changes)
        {
            ArgumentNullException.ThrowIfNull(change);
            if (copied.Count == OperationProtectionChangeRequest.MaximumChanges)
            {
                throw new ArgumentException("A mutation result cannot exceed the change-set bound.", nameof(changes));
            }

            copied.Add(change);
        }

        if (copied.Count == 0)
        {
            throw new ArgumentException("A mutation result reports at least one outcome.", nameof(changes));
        }

        Changes = copied.AsReadOnly();
    }

    /// <summary>Gets the detached per-change outcomes.</summary>
    public IReadOnlyList<OperationProtectionChangeOutcome> Changes
    {
        get;
    }

    /// <summary>Gets whether all requested guarantees were staged or confirmed as already present.</summary>
    public bool RequestedGuaranteeSatisfied => Changes.All(change => change.RequestedGuaranteeSatisfied);
}

/// <summary>Durable protection state used to derive effective retention.</summary>
public enum OperationProtectionState
{
    /// <summary>Qualifying attachments are permitted and full evidence is protected.</summary>
    Active,

    /// <summary>Closure is terminal and full evidence remains protected pending a committed anchor.</summary>
    ClosedPendingAnchor,

    /// <summary>The immutable post-release anchor defines finite additional guarantees.</summary>
    ClosedAnchored
}

/// <summary>One detached header with its captured policy and closure facts.</summary>
public sealed record OperationProtectionHeader(ProtectionReference Reference, OperationProtectionPolicy Policy, OperationProtectionState State,
    DateTimeOffset? ClosedRecordedAtUtc = null, DateTimeOffset? ReleaseObservedAtUtc = null);

/// <summary>One immutable membership with detached metadata and no original result bytes.</summary>
public sealed record OperationProtectionMembership(OperationReference Operation, OperationProtectionHeader Header, DateTimeOffset AttachedAtUtc,
    OperationRetainedRepresentation? Representation = null);

/// <summary>Explicit lifecycle retention participation and authorized inspection.</summary>
public interface IOperationProtectionService
{
    /// <summary>Resolves and authorizes a complete change set before the original lock-bearing work.</summary>
    Task<OperationProtectionAuthorization> AuthorizeChangeAsync(OperationProtectionChangeRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Locks one exact existing operation on the original context before application or outgoing locks.</summary>
    Task<OperationProtectionLockResult> LockTargetAsync(ILocalTransactionContext context, AuthorizedProtectionChange authorizedChange,
        CancellationToken cancellationToken = default);

    /// <summary>Applies the authorized set on the original context after all earlier participant locks and work.</summary>
    Task<OperationProtectionChangeResult> ApplyAsync(ILocalTransactionContext context, AuthorizedProtectionChange authorizedChange,
        OperationReference? initialOperation = null, LockedOperationTarget? lockedTarget = null, CancellationToken cancellationToken = default);

    /// <summary>Reads detached metadata through a new authorized read scope.</summary>
    Task<OperationProtectionInspection> InspectAsync(OperationProtectionInspectionRequest request,
        CancellationToken cancellationToken = default);
}
