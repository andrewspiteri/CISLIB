using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Backends;

internal sealed partial class PostgreSqlManagementBackend : IManagementSchedulerBackend
{
    public bool SchedulerSelected => options.Scheduler is not null;
    public ManagementSchedulerWireLimits SchedulerWireLimits => options.Scheduler?.WireLimits ?? new();
    public IReadOnlyList<string> SupportedSchedulerOperations => SchedulerSelected ? SchedulerOperations : [];

    public Task<ManagementStoreResult<ManagementSchedulerCatalogState>> ReadSchedulerCatalogAsync(CancellationToken token = default)
        => options.Scheduler is { } selected ? store.ReadSchedulerCatalogAsync(selected, token)
            : Task.FromResult(Refused<ManagementSchedulerCatalogState>("management.scheduler.unselected"));

    public Task<ManagementStoreResult<IReadOnlyList<ManagementCapabilityDefinition>>> ReadSchedulerDefinitionsAsync(string applicationId,
        ManagementCapabilityQuery? query, string? after, int take, CancellationToken token = default)
        => ReadApplication(applicationId, SchedulerAuthority.DefinitionsRead,
            () => store.ReadSchedulerDefinitionsAsync(applicationId, query, after, take, token), token);

    public Task<ManagementStoreResult<ManagementCapabilityDefinition>> ReadSchedulerDefinitionAsync(string applicationId,
        ManagementCapabilityKey key, CancellationToken token = default)
        => ReadApplication(applicationId, SchedulerAuthority.DefinitionsRead,
            () => store.ReadSchedulerDefinitionAsync(applicationId, key, token), token);

    public Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>>> ReadSchedulerTriggersAsync(string applicationId,
        string? after, int take, CancellationToken token = default)
        => ReadSchedulerObjects(applicationId, after, take, true,
            id => store.ReadSchedulerTriggerAsync(applicationId, id, token),
            async value => await scheduler!.ProjectTrigger(value, token), token);

    public Task<ManagementStoreResult<ManagementSchedulerTrigger>> ReadSchedulerTriggerAsync(string applicationId, string triggerId,
        CancellationToken token = default)
        => ReadObject(applicationId, triggerId, true, SchedulerAuthority.TriggerRead,
            () => store.ReadSchedulerTriggerAsync(applicationId, triggerId, token), token);

    public Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>>> ReadSchedulerTasksAsync(string applicationId,
        string? after, int take, CancellationToken token = default)
        => ReadSchedulerObjects(applicationId, after, take, false,
            id => store.ReadSchedulerTaskAsync(applicationId, id, token),
            async value => await scheduler!.ProjectTask(value, token), token);

    public Task<ManagementStoreResult<ManagementSchedulerTask>> ReadSchedulerTaskAsync(string applicationId, string taskId,
        CancellationToken token = default)
        => ReadObject(applicationId, taskId, false, SchedulerAuthority.TaskRead,
            () => store.ReadSchedulerTaskAsync(applicationId, taskId, token), token);

    public async Task<ManagementStoreResult<ManagementSchedulerTaskPreview>> PreviewSchedulerTaskAsync(string applicationId,
        ManagementSchedulerTaskPreviewCommand command, CancellationToken token = default)
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return Refused<ManagementSchedulerTaskPreview>("management.scheduler.unselected");
        }
        byte[] bytes = ManagementSchedulerWire.EncodeRequest(command, SchedulerWireLimits);
        ManagementSchedulerTaskPreviewCommand captured = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerTaskPreviewCommand>(bytes, SchedulerWireLimits)!;
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        if (!application.IsKnownCommitted || application.Value is null)
        {
            return new(default, application.Code ?? "management.scheduler.unavailable", application.AttemptCompletion, false);
        }
        if (!await scheduler.Allowed(SchedulerAuthority.Preview, "management.application", applicationId, token))
        {
            return Refused<ManagementSchedulerTaskPreview>("management.scheduler.not_found");
        }
        return await store.PreviewSchedulerTaskAsync(applicationId, captured, options.Scheduler!, token,
            authorizeAssociations: scheduler.AssociationsAllowed);
    }

    public Task<ManagementSchedulerResponse> CreateSchedulerTriggerAsync(string applicationId, string key,
        ManagementSchedulerTriggerCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, command.TriggerId, "*", "create", Trigger: command), true, token);

    public Task<ManagementSchedulerResponse> UpdateSchedulerTriggerAsync(string applicationId, string triggerId, string key,
        string ifMatch, ManagementSchedulerTriggerCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, triggerId, ifMatch, "update", Trigger: command), true, token);

    public Task<ManagementSchedulerResponse> ChangeSchedulerTriggerStateAsync(string applicationId, string triggerId, string key,
        string ifMatch, ManagementSchedulerStateCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, triggerId, ifMatch, "state", State: command), true, token);

    public Task<ManagementSchedulerResponse> LookupSchedulerTriggerAsync(string applicationId, string triggerId, string key,
        CancellationToken token = default) => Lookup(applicationId, triggerId, key, true, token);

    public Task<ManagementSchedulerResponse> CreateSchedulerTaskAsync(string applicationId, string key,
        ManagementSchedulerTaskCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, command.TaskId, "*", "create", Task: command), false, token);

    public Task<ManagementSchedulerResponse> UpdateSchedulerTaskAsync(string applicationId, string taskId, string key,
        string ifMatch, ManagementSchedulerTaskCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, taskId, ifMatch, "update", Task: command), false, token);

    public Task<ManagementSchedulerResponse> ChangeSchedulerTaskStateAsync(string applicationId, string taskId, string key,
        string ifMatch, ManagementSchedulerStateCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, taskId, ifMatch, "state", State: command), false, token);

    public Task<ManagementSchedulerResponse> LookupSchedulerTaskAsync(string applicationId, string taskId, string key,
        CancellationToken token = default) => Lookup(applicationId, taskId, key, false, token);

    public Task<ManagementSchedulerResponse> RunSchedulerTaskNowAsync(string applicationId, string taskId, string key,
        string ifMatch, ManagementSchedulerManualRunCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, taskId, ifMatch, "manual", Manual: command), false, token);

    public Task<ManagementSchedulerResponse> CancelSchedulerRunAsync(string applicationId, string runId, string key,
        ManagementSchedulerStateCommand command, CancellationToken token = default)
        => Write(applicationId, key, new(applicationId, runId, "", "cancel", State: command), false, token, run: true);

    public Task<ManagementSchedulerResponse> LookupSchedulerRunAsync(string applicationId, string runId, string key,
        CancellationToken token = default) => Lookup(applicationId, runId, key, false, token, run: true);

    public async Task<ManagementSchedulerEventResponse> SubmitSchedulerEventAsync(string applicationId, string triggerId,
        ManagementSchedulerEventCommand command, CancellationToken token = default)
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return new(503, "management.scheduler.unselected");
        }
        RequireSchedulerSourceIdentity(applicationId, triggerId);
        byte[] bytes = ManagementSchedulerWire.EncodeRequest(command, SchedulerWireLimits);
        ManagementSchedulerEventCommand captured = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerEventCommand>(bytes, SchedulerWireLimits)!;
        return await scheduler.SubmitEventAsync(applicationId, triggerId, captured, token);
    }

    public async Task<ManagementSchedulerEventResponse> ReadSchedulerEventReceiptAsync(string applicationId, string triggerId,
        string eventId, CancellationToken token = default)
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return new(503, "management.scheduler.unselected");
        }
        RequireSchedulerSourceIdentity(applicationId, triggerId);
        if (!ManagementWire.IsUuid(eventId))
        {
            throw new ArgumentException("Retain the exact source event identity.", nameof(eventId));
        }
        return await scheduler.ReadReceiptAsync(applicationId, triggerId, eventId, token);
    }

    private static void RequireSchedulerSourceIdentity(string applicationId, string triggerId)
    {
        if (!ManagementWire.IsUuid(applicationId) || !ManagementWire.IsUuid(triggerId))
        {
            throw new ArgumentException("Select the exact source application and configured trigger.");
        }
    }

    private async Task<ManagementSchedulerResponse> Write(string applicationId, string key,
        ManagementSchedulerOperationInput input, bool trigger, CancellationToken token, bool run = false)
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return new(503, "management.scheduler.unselected");
        }
        if (!ManagementWire.IsOperationKey(key))
        {
            throw new ArgumentException("Retain the original bounded scheduler operation key.", nameof(key));
        }
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        return !application.IsKnownCommitted || application.Value is null
            ? ApplicationFailure(application)
            : await scheduler.WriteAsync(application.Value, key, input, trigger, token, run);
    }

    private async Task<ManagementSchedulerResponse> Lookup(string applicationId, string objectId, string key,
        bool trigger, CancellationToken token, bool run = false)
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return new(503, "management.scheduler.unselected");
        }
        if (!ManagementWire.IsUuid(objectId) || !ManagementWire.IsOperationKey(key))
        {
            throw new ArgumentException("Retain the exact scheduler resource and original operation key.");
        }
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        return !application.IsKnownCommitted || application.Value is null ? ApplicationFailure(application)
            : await scheduler.LookupAsync(application.Value, objectId, key, trigger, token, run);
    }

    private async Task<ManagementStoreResult<T>> ReadApplication<T>(string applicationId, string capability,
        Func<Task<ManagementStoreResult<T>>> read, CancellationToken token) where T : class
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return Refused<T>("management.scheduler.unselected");
        }
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        if (!application.IsKnownCommitted || application.Value is null)
        {
            return new(default, application.Code ?? "management.scheduler.unavailable", application.AttemptCompletion, false);
        }
        return await scheduler.Allowed(capability, "management.application", applicationId, token)
            ? await read() : Refused<T>("management.scheduler.not_found");
    }

    private async Task<ManagementStoreResult<T>> ReadObject<T>(string applicationId, string objectId, bool trigger,
        string capability, Func<Task<ManagementStoreResult<T>>> read, CancellationToken token) where T : class
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return Refused<T>("management.scheduler.unselected");
        }
        if (!ManagementWire.IsUuid(objectId))
        {
            throw new ArgumentException("Select an exact scheduler resource.", nameof(objectId));
        }
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        if (!application.IsKnownCommitted || application.Value is null)
        {
            return new(default, application.Code ?? "management.scheduler.unavailable", application.AttemptCompletion, false);
        }
        if (!await scheduler.Allowed(capability, trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
            SchedulerAuthority.Resource(applicationId, objectId), token))
        {
            return Refused<T>("management.scheduler.not_found");
        }
        ManagementStoreResult<T> result = await read();
        if (!result.IsKnownCommitted || result.Value is null)
        {
            return result;
        }
        T projected = result.Value;
        if (projected is ManagementSchedulerTrigger source)
        {
            projected = (T)(object)await scheduler.ProjectTrigger(source, token);
        }
        else if (projected is ManagementSchedulerTask task)
        {
            projected = (T)(object)await scheduler.ProjectTask(task, token);
        }
        return await scheduler.Allowed(capability, trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
            SchedulerAuthority.Resource(applicationId, objectId), token)
            ? result with
            {
                Value = projected
            } : Refused<T>("management.scheduler.not_found");
    }

    private static ManagementSchedulerResponse ApplicationFailure(ManagementStoreResult<ManagementApplication> application)
        => application.Code is "management.not_found" or "management.application.not_found"
            ? new(404, "management.scheduler.not_found") : new(503, application.Code ?? "management.scheduler.unavailable");

    private static ManagementStoreResult<T> Refused<T>(string code) => new(default, code, null, false);
}
