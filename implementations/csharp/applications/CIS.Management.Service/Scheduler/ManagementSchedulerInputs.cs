namespace CIS.Management.Service.Scheduler;

internal sealed record ManagementSchedulerTriggerInput(string ApplicationId, string IfMatch, bool Create,
    ManagementSchedulerTriggerCommand Command);

internal sealed record ManagementSchedulerTaskInput(string ApplicationId, string IfMatch, bool Create,
    ManagementSchedulerTaskCommand Command);

internal sealed record ManagementSchedulerStateInput(string ApplicationId, string ObjectId, string IfMatch,
    ManagementSchedulerStateCommand Command);

internal sealed record SchedulerEffect(ManagementSchedulerDecision? Decision, string? RejectionCode = null,
    string? PreviousETag = null)
{
    internal static SchedulerEffect Reject(string code, string? previousETag = null) => new(null, code, previousETag);
}

// Produced only by the original native context while its catalog/reference locks remain owned.
internal sealed record SchedulerBindingAuthority(string BindingId, string? GenericApplicationId = null);

internal sealed record SchedulerAssociationTargets(string? SourceApplicationId, string? SourceTriggerId,
    string? JobApplicationId, IReadOnlyList<SchedulerBindingAuthority> Bindings);

/// <summary>The persisted scheduler deployment is explicit and independent of portable API presence.</summary>
public sealed record ManagementSchedulerCatalogState(string CatalogId, long Revision, string? ManifestDigest,
    long? QuotaBytes, long UsedBytes)
{
    public bool Ready => CIS.Management.Wire.ManagementWire.IsUuid(CatalogId) && Revision > 0
        && CIS.Management.Wire.ManagementConfigurationWire.IsSha256(ManifestDigest) && QuotaBytes is > 0
        && UsedBytes >= 0 && UsedBytes <= QuotaBytes;
}
