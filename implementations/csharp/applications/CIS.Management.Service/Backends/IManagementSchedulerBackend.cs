using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Backends;

/// <summary>Optional native Scheduler authority. Existing backend substitutes gain no required members.</summary>
public partial interface IManagementSchedulerBackend
{
    bool SchedulerSelected
    {
        get;
    }
    ManagementSchedulerWireLimits SchedulerWireLimits
    {
        get;
    }
    /// <summary>Fixed operations this initialized companion actually implements; older substitutes advertise none.</summary>
    IReadOnlyList<string> SupportedSchedulerOperations => [];
    Task<ManagementStoreResult<ManagementSchedulerCatalogState>> ReadSchedulerCatalogAsync(CancellationToken token = default);
    Task<ManagementStoreResult<IReadOnlyList<ManagementCapabilityDefinition>>> ReadSchedulerDefinitionsAsync(string applicationId,
        ManagementCapabilityQuery? query, string? after, int take, CancellationToken token = default);
    Task<ManagementStoreResult<ManagementCapabilityDefinition>> ReadSchedulerDefinitionAsync(string applicationId,
        ManagementCapabilityKey key, CancellationToken token = default);
    /// <summary>Authorized published sources in the consumer's environment, independently of application-list visibility.</summary>
    Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>>> ReadAvailableSchedulerTriggersAsync(string consumerApplicationId,
        string? after, int take, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>>(
            null, "management.scheduler.unsupported", null, false));
    }
    /// <summary>Authorized immutable provider definitions, retaining their actual publisher application.</summary>
    Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTriggerProviderChoice>>> ReadAvailableSchedulerTriggerProvidersAsync(string consumerApplicationId,
        string? after, int take, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new ManagementStoreResult<IReadOnlyList<ManagementSchedulerTriggerProviderChoice>>(
            null, "management.scheduler.unsupported", null, false));
    }
    Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>>> ReadSchedulerTriggersAsync(string applicationId,
        string? after, int take, CancellationToken token = default);
    Task<ManagementStoreResult<ManagementSchedulerTrigger>> ReadSchedulerTriggerAsync(string applicationId, string triggerId,
        CancellationToken token = default);
    Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>>> ReadSchedulerTasksAsync(string applicationId,
        string? after, int take, CancellationToken token = default);
    Task<ManagementStoreResult<ManagementSchedulerTask>> ReadSchedulerTaskAsync(string applicationId, string taskId,
        CancellationToken token = default);
    Task<ManagementStoreResult<ManagementSchedulerTaskPreview>> PreviewSchedulerTaskAsync(string applicationId,
        ManagementSchedulerTaskPreviewCommand command, CancellationToken token = default);
    Task<ManagementSchedulerResponse> CreateSchedulerTriggerAsync(string applicationId, string key,
        ManagementSchedulerTriggerCommand command, CancellationToken token = default);
    Task<ManagementSchedulerResponse> UpdateSchedulerTriggerAsync(string applicationId, string triggerId, string key,
        string ifMatch, ManagementSchedulerTriggerCommand command, CancellationToken token = default);
    Task<ManagementSchedulerResponse> ChangeSchedulerTriggerStateAsync(string applicationId, string triggerId, string key,
        string ifMatch, ManagementSchedulerStateCommand command, CancellationToken token = default);
    Task<ManagementSchedulerResponse> LookupSchedulerTriggerAsync(string applicationId, string triggerId, string key,
        CancellationToken token = default);
    Task<ManagementSchedulerResponse> CreateSchedulerTaskAsync(string applicationId, string key,
        ManagementSchedulerTaskCommand command, CancellationToken token = default);
    Task<ManagementSchedulerResponse> UpdateSchedulerTaskAsync(string applicationId, string taskId, string key,
        string ifMatch, ManagementSchedulerTaskCommand command, CancellationToken token = default);
    Task<ManagementSchedulerResponse> ChangeSchedulerTaskStateAsync(string applicationId, string taskId, string key,
        string ifMatch, ManagementSchedulerStateCommand command, CancellationToken token = default);
    Task<ManagementSchedulerResponse> LookupSchedulerTaskAsync(string applicationId, string taskId, string key,
        CancellationToken token = default);
    Task<ManagementSchedulerEventResponse> SubmitSchedulerEventAsync(string applicationId, string triggerId,
        ManagementSchedulerEventCommand command, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerEventResponse(503, "management.scheduler.unsupported"));
    Task<ManagementSchedulerEventResponse> ReadSchedulerEventReceiptAsync(string applicationId, string triggerId,
        string eventId, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerEventResponse(503, "management.scheduler.unsupported"));
    Task<ManagementSchedulerResponse> RunSchedulerTaskNowAsync(string applicationId, string taskId, string key,
        string ifMatch, ManagementSchedulerManualRunCommand command, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerResponse(503, "management.scheduler.unsupported"));
    Task<ManagementSchedulerResponse> CancelSchedulerRunAsync(string applicationId, string runId, string key,
        ManagementSchedulerStateCommand command, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerResponse(503, "management.scheduler.unsupported"));
    Task<ManagementSchedulerResponse> LookupSchedulerRunAsync(string applicationId, string runId, string key,
        CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerResponse(503, "management.scheduler.unsupported"));
}
