using System.Security.Cryptography;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Messaging;

/// <summary>One institution-selected immutable window for original delivery and source payload.</summary>
public sealed record MessageDeliveryExpiryPolicy
{
    /// <summary>Captures a positive finite database-representable delivery window and optional metadata-only retention.</summary>
    public MessageDeliveryExpiryPolicy(string policyId, int policyVersion, TimeSpan window, TimeSpan? expiryMetadataRetention = null)
    {
        PolicyId = MessageText.Alias(policyId, nameof(policyId));
        PolicyVersion = MessageText.Range(policyVersion, 1, int.MaxValue, nameof(policyVersion));
        Window = ValidateDuration(window, nameof(window));
        ExpiryMetadataRetention = expiryMetadataRetention is { } retention ? ValidateDuration(retention, nameof(expiryMetadataRetention)) : null;

        string content = FormattableString.Invariant($"CIS.Messaging.DeliveryExpiry/1\n{PolicyId}\n{PolicyVersion}\n{WindowMicroseconds}\n{MetadataMicroseconds ?? 0}");
        Fingerprint = new(SHA256.HashData(MessageText.Utf8.GetBytes(content)));
    }

    /// <summary>Gets the stable institution policy alias.</summary>
    public string PolicyId
    {
        get;
    }

    /// <summary>Gets the immutable policy revision.</summary>
    public int PolicyVersion
    {
        get;
    }

    /// <summary>Gets the original source delivery and payload window.</summary>
    public TimeSpan Window
    {
        get;
    }

    /// <summary>Gets the optional metadata-only duration measured from the deadline.</summary>
    public TimeSpan? ExpiryMetadataRetention
    {
        get;
    }

    /// <summary>Gets a stable digest of the normalized policy revision and duration values.</summary>
    public MessageDigest Fingerprint
    {
        get;
    }

    internal long WindowMicroseconds => Window.Ticks / TimeSpan.TicksPerMicrosecond;

    internal long? MetadataMicroseconds => ExpiryMetadataRetention?.Ticks / TimeSpan.TicksPerMicrosecond;

    private static TimeSpan ValidateDuration(TimeSpan value, string name)
    {
        _ = MessageText.Duration(value, TimeSpan.FromMicroseconds(1), TimeSpan.FromDays(36_500), name);
        if (value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
        {
            throw new ArgumentOutOfRangeException(name, "Use integral PostgreSQL microseconds.");
        }

        return value;
    }
}

/// <summary>One trusted ordinary-event binding for the selected application, environment and store.</summary>
public sealed record MessageDeliveryExpiryBinding
{
    /// <summary>Captures explicit route, contract, selected expiry policy and safe configuration revision.</summary>
    public MessageDeliveryExpiryBinding(string application, string environment, string storeAlias, string routeAlias, MessageContract contract,
        MessageDeliveryExpiryPolicy policy, string configurationRevision)
    {
        var target = new CapabilityTarget(application, environment);
        Application = target.Application;
        Environment = target.Environment;
        StoreAlias = MessageText.Alias(storeAlias, nameof(storeAlias));
        RouteAlias = MessageText.Alias(routeAlias, nameof(routeAlias));
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(policy);
        if (IsModuleOwnedContract(contract))
        {
            throw new ArgumentException("A module-owned event cannot select finite source expiry.", nameof(contract));
        }

        Contract = contract;
        Policy = policy;
        ConfigurationRevision = MessageText.Code(configurationRevision, nameof(configurationRevision));
    }

    /// <summary>Gets the captured server application.</summary>
    public string Application
    {
        get;
    }

    /// <summary>Gets the captured server environment.</summary>
    public string Environment
    {
        get;
    }

    /// <summary>Gets the exact logical store alias.</summary>
    public string StoreAlias
    {
        get;
    }

    /// <summary>Gets the exact ordinary-event route alias.</summary>
    public string RouteAlias
    {
        get;
    }

    /// <summary>Gets the exact event contract name and version.</summary>
    public MessageContract Contract
    {
        get;
    }

    /// <summary>Gets the institution-selected immutable policy values.</summary>
    public MessageDeliveryExpiryPolicy Policy
    {
        get;
    }

    /// <summary>Gets the accepted configuration or deployment revision.</summary>
    public string ConfigurationRevision
    {
        get;
    }

    internal static IReadOnlyList<MessageDeliveryExpiryBinding> Capture(IEnumerable<MessageDeliveryExpiryBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var selected = new List<MessageDeliveryExpiryBinding>();
        var routes = new HashSet<string>(StringComparer.Ordinal);
        var versions = new Dictionary<(string, int), MessageDeliveryExpiryPolicy>();
        foreach (MessageDeliveryExpiryBinding binding in bindings)
        {
            ArgumentNullException.ThrowIfNull(binding);
            if (selected.Count == MessagingSnapshot.MaximumAliases || !routes.Add(binding.RouteAlias))
            {
                throw new ArgumentException("Choose at most sixteen exact, unique finite event routes.", nameof(bindings));
            }
            if (selected.Count != 0 && (selected[0].StoreAlias != binding.StoreAlias || selected[0].Application != binding.Application
                || selected[0].Environment != binding.Environment))
            {
                throw new ArgumentException("Finite event routes must share one configured application, environment and store.", nameof(bindings));
            }

            var revision = (binding.Policy.PolicyId, binding.Policy.PolicyVersion);
            if (versions.TryGetValue(revision, out MessageDeliveryExpiryPolicy? previous) && previous != binding.Policy)
            {
                throw new ArgumentException("A policy revision must identify one exact set of immutable values.", nameof(bindings));
            }

            versions[revision] = binding.Policy;
            selected.Add(binding);
        }

        return Array.AsReadOnly(selected.OrderBy(binding => binding.RouteAlias, StringComparer.Ordinal).ToArray());
    }

    internal static void ValidateSelectedRecord(MessageOutgoingRecord record, MessageDeliveryExpiryBinding binding)
    {
        MessageEnvelope envelope = record.Message.Envelope;
        if (record.Application != binding.Application || record.Environment != binding.Environment
            || record.Destination.RouteAlias != binding.RouteAlias || envelope.Contract != binding.Contract
            || envelope.Kind != MessageKind.Event || record.Purpose != MessageRecordPurpose.Application
            || record.DeliveryOrdinal != 1 || record.Generation != 0 || record.ProcessingKey is not null || record.TargetSubscription is not null
            || record.OriginalProvenance is not null || record.RejectionId is not null || record.Destination.ReplyRoute is not null
            || envelope.ReplyRoute is not null || envelope.RequestAttemptId is not null || envelope.InReplyToMessageId is not null
            || envelope.Operation is not null)
        {
            throw new ArgumentException("Finite delivery expiry requires the exact configured original ordinary event.", nameof(record));
        }

        ValidateHeaders(envelope.Headers);
    }

    internal static void ValidateHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is not null && headers.Keys.Any(key => key.StartsWith("cis-delivery-expiry-", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Producer headers cannot control delivery expiry on a finite route.", nameof(headers));
        }
    }

    internal static bool IsModuleOwnedContract(MessageContract contract)
        => contract.Name == "cis.audit.record";
}

/// <summary>Explicit deployment inputs for an independently invoked finite cleanup owner.</summary>
public sealed class MessageDeliveryExpiryMaintenance
{
    /// <summary>Captures maintenance cadence, per-call row bound, cooperative timeout and lag warning threshold.</summary>
    public MessageDeliveryExpiryMaintenance(TimeSpan cadence, int maximumRecords, TimeSpan timeout, TimeSpan lagWarningThreshold)
    {
        Cadence = MessageText.Duration(cadence, TimeSpan.FromTicks(1), TimeSpan.FromDays(36_500), nameof(cadence));
        MaximumRecords = MessageText.Range(maximumRecords, 1, 256, nameof(maximumRecords));
        Timeout = MessageText.Duration(timeout, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(5), nameof(timeout));
        LagWarningThreshold = MessageText.Duration(lagWarningThreshold, TimeSpan.FromTicks(1), TimeSpan.FromDays(36_500), nameof(lagWarningThreshold));
    }

    /// <summary>Gets the operator-owned cadence. Selecting it does not start a scheduler.</summary>
    public TimeSpan Cadence
    {
        get;
    }

    /// <summary>Gets the shared affected-row bound per call.</summary>
    public int MaximumRecords
    {
        get;
    }

    /// <summary>Gets the cooperative owner timeout. Actual settlement must still complete.</summary>
    public TimeSpan Timeout
    {
        get;
    }

    /// <summary>Gets the selected database cleanup lag warning threshold.</summary>
    public TimeSpan LagWarningThreshold
    {
        get;
    }
}

/// <summary>Authoritative immutable lifetime facts recorded with one outgoing event.</summary>
public sealed record MessageDeliveryExpiry
{
    /// <summary>Copies exact persisted policy, anchor and deadlines without claiming an observed commit time.</summary>
    public MessageDeliveryExpiry(string policyId, int policyVersion, MessageDigest policyFingerprint, string configurationRevision,
        TimeSpan window, TimeSpan? expiryMetadataRetention, DateTimeOffset databaseRecordedAtUtc, DateTimeOffset deadlineUtc,
        DateTimeOffset? metadataDeadlineUtc)
    {
        var policy = new MessageDeliveryExpiryPolicy(policyId, policyVersion, window, expiryMetadataRetention);
        ArgumentNullException.ThrowIfNull(policyFingerprint);
        if (!policy.Fingerprint.Equals(policyFingerprint))
        {
            throw new ArgumentException("Retained finite policy values do not match their captured revision fingerprint.", nameof(policyFingerprint));
        }
        if (databaseRecordedAtUtc.UtcTicks % TimeSpan.TicksPerMicrosecond != 0 || databaseRecordedAtUtc + window != deadlineUtc
            || (expiryMetadataRetention is { } retention ? deadlineUtc + retention : (DateTimeOffset?)null) != metadataDeadlineUtc)
        {
            throw new ArgumentException("Retained expiry deadlines must exactly match the original database observation.", nameof(deadlineUtc));
        }

        PolicyId = policyId;
        PolicyVersion = policyVersion;
        PolicyFingerprint = policyFingerprint;
        ConfigurationRevision = MessageText.Code(configurationRevision, nameof(configurationRevision));
        Window = window;
        ExpiryMetadataRetention = expiryMetadataRetention;
        DatabaseRecordedAtUtc = databaseRecordedAtUtc.ToUniversalTime();
        DeadlineUtc = deadlineUtc.ToUniversalTime();
        MetadataDeadlineUtc = metadataDeadlineUtc?.ToUniversalTime();
    }

    /// <summary>Gets the captured institution policy identity.</summary>
    public string PolicyId
    {
        get;
    }

    /// <summary>Gets the immutable selected revision.</summary>
    public int PolicyVersion
    {
        get;
    }

    /// <summary>Gets the stable fingerprint of the captured values.</summary>
    public MessageDigest PolicyFingerprint
    {
        get;
    }

    /// <summary>Gets the recorded configuration or deployment revision.</summary>
    public string ConfigurationRevision
    {
        get;
    }

    /// <summary>Gets one captured window for delivery and the source payload.</summary>
    public TimeSpan Window
    {
        get;
    }

    /// <summary>Gets optional finite metadata-only retention from the original deadline.</summary>
    public TimeSpan? ExpiryMetadataRetention
    {
        get;
    }

    /// <summary>Gets the authoritative database time observed during the initial insert.</summary>
    public DateTimeOffset DatabaseRecordedAtUtc
    {
        get;
    }

    /// <summary>Gets the original inclusive expiry and payload cleanup deadline.</summary>
    public DateTimeOffset DeadlineUtc
    {
        get;
    }

    /// <summary>Gets optional metadata deletion eligibility.</summary>
    public DateTimeOffset? MetadataDeadlineUtc
    {
        get;
    }

    /// <summary>Gets the authoritative configured store alias for this source.</summary>
    public string? StoreAlias
    {
        get; init;
    }

    /// <summary>Gets the exact captured ordinary event contract.</summary>
    public MessageContract? Contract
    {
        get; init;
    }

    internal bool Matches(MessageDeliveryExpiryBinding binding)
        => StoreAlias == binding.StoreAlias && Contract == binding.Contract && PolicyId == binding.Policy.PolicyId && PolicyVersion == binding.Policy.PolicyVersion
            && PolicyFingerprint.Equals(binding.Policy.Fingerprint) && ConfigurationRevision == binding.ConfigurationRevision
            && Window == binding.Policy.Window && ExpiryMetadataRetention == binding.Policy.ExpiryMetadataRetention;
}

/// <summary>Result of a fenced body read for publication.</summary>
public enum MessagePublicationBodyDisposition
{
    /// <summary>The immutable body was copied under a usable fence.</summary>
    Available,
    /// <summary>The original finite lifetime ended.</summary>
    Expired,
    /// <summary>The reservation no longer owns the row.</summary>
    StaleFence,
    /// <summary>The exact retained body is unavailable.</summary>
    ContentUnavailable
}

/// <summary>A fenced store observation containing the body only when available.</summary>
public sealed record MessagePublicationBodyRead(MessagePublicationBodyDisposition Disposition, EncodedMessage? Body = null);

/// <summary>Store admission for one possible finite native invocation, before owner completion.</summary>
public enum MessagePublicationAdmissionDisposition
{
    /// <summary>A new admission was staged and requires a known commit.</summary>
    Prepared,
    /// <summary>This exact reservation already admitted an attempt.</summary>
    AlreadyAdmitted,
    /// <summary>The retained admission conflicts with the requested evidence.</summary>
    Conflict,
    /// <summary>The original finite lifetime ended.</summary>
    Expired,
    /// <summary>A previous native confirmation is retained.</summary>
    AlreadyConfirmed,
    /// <summary>The source no longer has active delivery responsibility.</summary>
    Closed,
    /// <summary>The selected claim no longer owns the row.</summary>
    StaleFence,
    /// <summary>The required immutable body is unavailable.</summary>
    ContentUnavailable,
    /// <summary>The store cannot prepare a new admission.</summary>
    Unavailable
}

/// <summary>One store-prepared admission receipt. Possession alone confers no authority or commit fact.</summary>
public sealed record MessagePublicationAdmission(MessageReservation Reservation, long Sequence, DateTimeOffset AdmittedAtUtc);

/// <summary>Store admission disposition and optional exact prepared or retained receipt.</summary>
public sealed record MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition Disposition, MessagePublicationAdmission? Admission = null);

/// <summary>The reason a prepared finite attempt never invoked the native publisher.</summary>
public enum MessagePublicationNotInvokedReason
{
    /// <summary>The original finite window is already exhausted.</summary>
    Expired,
    /// <summary>The reservation fence is already unusable.</summary>
    StaleFence,
    /// <summary>The owner canceled before invoking native publication.</summary>
    Cancelled
}

/// <summary>A request to record an actual broker result or an explicit native non-invocation for an admitted attempt.</summary>
public sealed record MessagePublicationOutcomeUpdate(MessagePublicationAdmission Admission, MessagePublicationResult? Result,
    TimeSpan RetryDelay = default, MessagePublicationNotInvokedReason? NotInvoked = null);

/// <summary>Scheduling effect of a store settlement, independently of actual broker evidence.</summary>
public enum MessagePublicationSchedulingDisposition
{
    /// <summary>The active fence staged a scheduling update.</summary>
    Updated,
    /// <summary>The original finite lifetime ended.</summary>
    Expired,
    /// <summary>The responsibility is already closed.</summary>
    Closed,
    /// <summary>The admitted publication no longer owns scheduling changes.</summary>
    StaleFence,
    /// <summary>The exact source record is unavailable.</summary>
    RecordUnavailable
}

/// <summary>Bounded retained broker evidence effect of a store settlement.</summary>
public enum MessagePublicationEvidenceDisposition
{
    /// <summary>The attempt evidence was retained.</summary>
    Recorded,
    /// <summary>The supplied outcome was already represented.</summary>
    AlreadyRecorded,
    /// <summary>Only the monotonic bounded summary could be updated.</summary>
    SummaryOnly,
    /// <summary>The supplied definitive outcome conflicts with retained evidence.</summary>
    Conflict,
    /// <summary>The source cannot associate a retained result with this attempt.</summary>
    EvidenceUnavailable
}

/// <summary>Independent scheduling and broker evidence effects, contingent on owner commit.</summary>
public sealed record MessagePublicationOutcomeResult(MessagePublicationSchedulingDisposition Scheduling, MessagePublicationEvidenceDisposition Evidence);

/// <summary>Explicit store capability required for finite expiry without changing legacy store contracts.</summary>
public interface IMessageDeliveryExpiryStore
{
    /// <summary>Gets whether a finite body read can release its dedicated owner by explicit rollback.</summary>
    /// <remarks>Opt in only if the read and every decorator make no changes that need to persist,
    /// and the copied body remains valid after release. The publisher still requires separate
    /// committed reservation, admission and outcome owners. The default retains commit on read.</remarks>
    /// <example>A store that writes a read receipt must leave this false. A fenced SELECT can opt in.</example>
    bool IsPublicationBodyReadOnly => false;

    /// <summary>Gets whether the selected persistent schema enforces finite lifetimes, including already captured rows.</summary>
    bool SupportsDeliveryExpiry
    {
        get;
    }

    /// <summary>Gets the configured exact finite selections for new events.</summary>
    IReadOnlyList<MessageDeliveryExpiryBinding> DeliveryExpiryBindings
    {
        get;
    }

    /// <summary>Reserves legacy and eligible finite outbox rows without materializing bytes.</summary>
    Task<IReadOnlyList<MessageReservation>> ReserveForPublicationAsync(ILocalTransactionContext context, MessageReservationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Copies the exact body under its current fence and original finite lifetime.</summary>
    Task<MessagePublicationBodyRead> ReadReservedPublicationAsync(ILocalTransactionContext context, MessageReservation reservation,
        CancellationToken cancellationToken = default);

    /// <summary>Stages one newly authorized attempt after locking and sampling authoritative database time.</summary>
    Task<MessagePublicationAdmissionResult> TryAdmitPublicationAsync(ILocalTransactionContext context, MessageReservation reservation,
        CancellationToken cancellationToken = default);

    /// <summary>Stages settlement and bounded evidence without reopening expired responsibility.</summary>
    Task<MessagePublicationOutcomeResult> RecordPublicationOutcomeAsync(ILocalTransactionContext context, MessagePublicationOutcomeUpdate update,
        CancellationToken cancellationToken = default);
}

/// <summary>Native publisher whose finite path honors cooperative cancellation while retaining borrowed bytes through actual completion.</summary>
/// <remarks>The store and owned publisher coordinator decide admission. This capability adds no wire field or broker expiry policy.</remarks>
public interface IMessageDeliveryExpiryPublisher : IMessagePublisher
{
}
