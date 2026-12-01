using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Backends;

internal sealed partial class PostgreSqlManagementBackend
{
    private static readonly IReadOnlyList<string> SchedulerOperations = Array.AsReadOnly(new[]
    {
        "listSchedulerTriggers", "createSchedulerTrigger", "getSchedulerTrigger", "updateSchedulerTrigger",
        "changeSchedulerTriggerState", "getSchedulerTriggerOperation", "listSchedulerTasks", "createSchedulerTask",
        "getSchedulerTask", "updateSchedulerTask", "changeSchedulerTaskState", "getSchedulerTaskOperation",
        "previewSchedulerTask", "getApplicationCapabilityDefinitions", "getApplicationCapabilityDefinition",
        "submitSchedulerEvent", "getSchedulerEventReceipt", "runSchedulerTaskNow", "cancelSchedulerRun",
        "getSchedulerRunOperation", "getSchedulerRuns", "getSchedulerRun", "getSchedulerAttempts", "getSchedulerEvent",
        "getSchedulerEventRuns", "getSchedulerReadyRuns", "getSchedulerRunCapsule", "admitSchedulerAttempt",
        "reportSchedulerAttempt", "reconcileSchedulerRun", "previewSchedulerCalendar", "getSchedulerResponsibilities", "reportSchedulerWaiting",
        "getApplicationCapabilityParticipation", "listAvailableSchedulerTriggers", "listAvailableSchedulerTriggerProviders"
    });

    private async Task<ManagementStoreResult<IReadOnlyList<T>>> ReadSchedulerObjects<T>(string applicationId,
        string? after, int take, bool trigger,
        Func<string, Task<ManagementStoreResult<T>>> read,
        Func<T, Task<T>> project, CancellationToken token) where T : class
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return Refused<IReadOnlyList<T>>("management.scheduler.unselected");
        }
        if (take is < 1 or > ManagementSchedulerLimits.MaximumPageSize
            || !ManagementWire.IsUuid(applicationId) || after is not null && !ManagementWire.IsUuid(after))
        {
            throw new ArgumentException("Retain the exact bounded Scheduler page position.");
        }
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        if (!application.IsKnownCommitted || application.Value is null)
        {
            return new(default, application.Code ?? "management.scheduler.unavailable", application.AttemptCompletion, false);
        }
        var visible = new List<T>();
        int remaining = SchedulerWireLimits.MaximumBodyBytes - 4096;
        string? position = after;
        int scanned = 0;
        while (true)
        {
            ManagementStoreResult<IReadOnlyList<string>> result = await store.ReadSchedulerObjectCandidatesAsync(applicationId, position, 128, trigger, token);
            if (!result.IsKnownCommitted || result.Value is null)
            {
                return new(default, result.Code ?? "management.scheduler.unavailable", result.AttemptCompletion, false);
            }
            foreach (string id in result.Value)
            {
                position = id;
                if (++scanned > 100_000)
                {
                    return Refused<IReadOnlyList<T>>("management.scheduler.read_bound_exceeded");
                }
                if (!await scheduler.Allowed(trigger ? SchedulerAuthority.TriggerRead : SchedulerAuthority.TaskRead,
                    trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
                    SchedulerAuthority.Resource(applicationId, position), token))
                {
                    continue;
                }
                ManagementStoreResult<T> item = await read(id);
                if (!item.IsKnownCommitted || item.Value is null)
                {
                    return new(default, item.Code ?? "management.scheduler.unavailable", item.AttemptCompletion, false);
                }
                T disclosed = await project(item.Value);
                if (!await scheduler.Allowed(trigger ? SchedulerAuthority.TriggerRead : SchedulerAuthority.TaskRead,
                    trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
                    SchedulerAuthority.Resource(applicationId, id), token))
                {
                    continue;
                }
                int bytes = ManagementSchedulerWire.EncodeResponse(disclosed, SchedulerWireLimits).Length + 32;
                if (visible.Count >= take || bytes > remaining)
                {
                    return visible.Count == 0 ? Refused<IReadOnlyList<T>>("management.scheduler.response_too_large")
                        : new(visible.AsReadOnly(), null, result.AttemptCompletion, true, HasMore: true);
                }
                remaining -= bytes;
                visible.Add(disclosed);
            }
            if (!result.HasMore)
            {
                return new(visible.AsReadOnly(), null, result.AttemptCompletion, true);
            }
            if (result.Value.Count == 0)
            {
                return Refused<IReadOnlyList<T>>("management.scheduler.unavailable");
            }
        }
    }
}
