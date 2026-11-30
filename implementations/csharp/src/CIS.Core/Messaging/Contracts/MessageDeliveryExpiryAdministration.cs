namespace CIS.Messaging;

/// <summary>Detached finite source evidence. A closed or missing payload proves neither delivery nor non-delivery.</summary>
public sealed record MessageDeliveryExpiryInspection
{
    /// <summary>Gets the institution policy identifier.</summary>
    public required string PolicyId
    {
        get; init;
    }

    /// <summary>Gets the captured immutable policy revision.</summary>
    public required int PolicyVersion
    {
        get; init;
    }

    /// <summary>Gets the captured SHA-256 policy fingerprint in hexadecimal.</summary>
    public required string PolicyFingerprint
    {
        get; init;
    }

    /// <summary>Gets safe provenance for the selected configuration snapshot.</summary>
    public required string ConfigurationRevision
    {
        get; init;
    }

    /// <summary>Gets the selected store alias.</summary>
    public required string StoreAlias
    {
        get; init;
    }

    /// <summary>Gets the original message contract name.</summary>
    public required string ContractName
    {
        get; init;
    }

    /// <summary>Gets the original message contract version.</summary>
    public required int ContractVersion
    {
        get; init;
    }

    /// <summary>Gets the original full-wire SHA-256 in hexadecimal.</summary>
    public required string WireDigest
    {
        get; init;
    }

    /// <summary>Gets the original encoded envelope length.</summary>
    public required int EncodedLength
    {
        get; init;
    }

    /// <summary>Gets the database recording time used as the original transaction's lifetime anchor.</summary>
    public required DateTimeOffset DatabaseRecordedAtUtc
    {
        get; init;
    }

    /// <summary>Gets the exact captured source window in database microseconds.</summary>
    public required long WindowMicroseconds
    {
        get; init;
    }

    /// <summary>Gets the immutable source delivery and payload-retention cutoff.</summary>
    public required DateTimeOffset DeadlineUtc
    {
        get; init;
    }

    /// <summary>Gets the explicit metadata retention in database microseconds, when selected.</summary>
    public long? MetadataRetentionMicroseconds
    {
        get; init;
    }

    /// <summary>Gets the explicit finite metadata cutoff, when selected.</summary>
    public DateTimeOffset? MetadataDeadlineUtc
    {
        get; init;
    }

    /// <summary>Gets whether the deadline has elapsed or was durably materialized earlier.</summary>
    public required bool DeadlineElapsed
    {
        get; init;
    }

    /// <summary>Gets the actual database time of the durable retirement observation.</summary>
    public DateTimeOffset? ExpiryRecordedAtUtc
    {
        get; init;
    }

    /// <summary>Gets the actual database time of staged payload removal when retained.</summary>
    public DateTimeOffset? PayloadRemovedAtUtc
    {
        get; init;
    }

    /// <summary>Gets whether the complete envelope is still present at this observation.</summary>
    public required bool HasPayload
    {
        get; init;
    }

    /// <summary>Gets whether the payload remains present beyond the captured cutoff.</summary>
    public bool PayloadCleanupDue => HasPayload && DeadlineElapsed;

    /// <summary>Gets whether the captured metadata cutoff is due.</summary>
    public required bool MetadataCleanupDue
    {
        get; init;
    }

    /// <summary>Gets the last active or retired reservation fence version without claiming publication.</summary>
    public required long ReservationVersion
    {
        get; init;
    }

    /// <summary>Gets the highest committed or currently visible admission sequence at this observation.</summary>
    public required long AdmissionSequence
    {
        get; init;
    }

    /// <summary>Gets the latest retained admitted reservation version, if any.</summary>
    public long? AdmittedVersion
    {
        get; init;
    }

    /// <summary>Gets the latest final admission's database decision time, if retained.</summary>
    public DateTimeOffset? LastAdmittedAtUtc
    {
        get; init;
    }

    /// <summary>Gets the actual native disposition of the latest settled attempt, if retained.</summary>
    public MessagePublicationDisposition? LastPublication
    {
        get; init;
    }

    /// <summary>Gets the safe reason an admitted attempt did not invoke the native sender, if retained.</summary>
    public string? LastNotInvokedReason
    {
        get; init;
    }

    /// <summary>Gets when the latest attempt's observation was recorded by the database.</summary>
    public DateTimeOffset? LastOutcomeRecordedAtUtc
    {
        get; init;
    }

    /// <summary>Gets safe context for the latest outcome, when retained.</summary>
    public string? LastOutcomeCode
    {
        get; init;
    }

    /// <summary>Gets whether at least one actual native confirmation has been retained.</summary>
    public required bool ConfirmationObserved
    {
        get; init;
    }

    /// <summary>Gets whether any retained evidence is uncertain or an admitted result is incomplete.</summary>
    public required bool UncertaintyOrIncompleteObserved
    {
        get; init;
    }
}

/// <summary>Distinct finite rows changed and transitions prepared within one shared bounded maintenance batch.</summary>
/// <param name="AffectedRecords">Distinct physical rows changed by the finite path.</param>
/// <param name="ResponsibilitiesExpired">Unresolved delivery responsibilities retired.</param>
/// <param name="PayloadsCleared">Envelope cells removed, including by metadata deletion.</param>
/// <param name="MetadataDeleted">Whole finite records removed after the captured metadata cutoff.</param>
/// <param name="IncompatibleReferences">Candidate rows preserved because an independent obligation references them.</param>
public sealed record MessageExpiryMaintenanceCounts(int AffectedRecords, int ResponsibilitiesExpired,
    int PayloadsCleared, int MetadataDeleted, int IncompatibleReferences = 0);

/// <summary>Bounded due work and age for one source expiry phase. An absent count indicates overflow or an incomplete observation.</summary>
/// <param name="DueCount">Exact due count where the bounded observation is complete.</param>
/// <param name="OldestAgeSeconds">Age measured from the oldest captured cutoff with due work.</param>
public sealed record MessageExpiryQueueObservation(int? DueCount, double? OldestAgeSeconds);

/// <summary>One database-time observation of the finite-source queues and the selected store's most recent committed maintenance.</summary>
/// <param name="ObservedAtUtc">The authoritative database observation time.</param>
/// <param name="Retirement">Due unresolved responsibility.</param>
/// <param name="Payload">Due physical envelope removal.</param>
/// <param name="Metadata">Due physical metadata removal.</param>
/// <param name="LastSuccessfulMaintenanceAtUtc">Database observation recorded by the last known committed batch, when present.</param>
public sealed record MessageExpiryBacklogObservation(DateTimeOffset ObservedAtUtc, MessageExpiryQueueObservation Retirement,
    MessageExpiryQueueObservation Payload, MessageExpiryQueueObservation Metadata, DateTimeOffset? LastSuccessfulMaintenanceAtUtc);
