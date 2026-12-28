using CIS.Management.Wire;

namespace CIS.Management.Service.Scheduler;

internal sealed partial class ManagementSchedulerService
{
    internal async Task<ManagementSchedulerTrigger> ProjectTrigger(ManagementSchedulerTrigger source, CancellationToken token)
    {
        string id = SchedulerAuthority.Resource(source.ApplicationId, source.TriggerId);
        bool write = await Bundle(SchedulerAuthority.TriggerWrite, SchedulerAuthority.TriggerResource, id, token);
        bool lookup = await Allowed(SchedulerAuthority.OperationsRead, SchedulerAuthority.TriggerResource, id, token);
        bool live = source.State != "retired";
        return source with
        {
            Actions = new[]
        {
            Action("updateSchedulerTrigger", write, live),
            Action("changeSchedulerTriggerState", write, live),
            Action("getSchedulerTriggerOperation", lookup, true)
        }
        };
    }

    internal async Task<ManagementSchedulerTask> ProjectTask(ManagementSchedulerTask task, CancellationToken token)
    {
        string id = SchedulerAuthority.Resource(task.ApplicationId, task.TaskId);
        bool write = await Bundle(SchedulerAuthority.TaskWrite, SchedulerAuthority.TaskResource, id, token);
        bool manual = await Bundle(SchedulerAuthority.ManualRun, SchedulerAuthority.TaskResource, id, token);
        bool lookup = await Allowed(SchedulerAuthority.OperationsRead, SchedulerAuthority.TaskResource, id, token);
        bool live = task.State != "retired";
        bool manualReady = task.State is not ("disabled" or "retired") && task.ActiveRevision is not null && task.ActiveSnapshot is not null;
        if (manualReady)
        {
            ManagementSchedulerTaskDraft active = task.ActiveSnapshot!.Definition;
            var source = await store.ReadSchedulerTriggerAsync(active.Trigger.ApplicationId, active.Trigger.TriggerId, token);
            ManagementCapabilityDefinition? job = options.Scheduler!.Definitions.SingleOrDefault(item => item.Key == active.Job);
            ManagementCapabilityDefinition? provider = source.Value is { } current
                ? options.Scheduler.Definitions.SingleOrDefault(item => item.Key == current.Definition.Provider) : null;
            manualReady = source.IsKnownCommitted && source.Value?.State == "enabled" && job is not null && provider is not null
                && ManagementSchedulerAdmissionMapper.TryMapManual(active, job, provider, out _, out _);
        }
        return task with
        {
            Actions = new[]
        {
            Action("updateSchedulerTask", write, live),
            Action("changeSchedulerTaskState", write, live),
            Action("runSchedulerTaskNow", manual, manualReady),
            Action("getSchedulerTaskOperation", lookup, true)
        }
        };
    }

    private async Task<ManagementSchedulerRun> ProjectRun(ManagementSchedulerRun run, CancellationToken token)
    {
        string id = SchedulerAuthority.Resource(run.ApplicationId, run.RunId);
        bool cancel = await Bundle(SchedulerAuthority.RunCancel, SchedulerAuthority.RunResource, id, token);
        bool lookup = await Allowed(SchedulerAuthority.OperationsRead, SchedulerAuthority.RunResource, id, token);
        return run with
        {
            Actions = new[]
        {
            Action("cancelSchedulerRun", cancel, run.State == "pending" && run.AttemptCount == "0" && !run.CancellationRequested),
            Action("getSchedulerRunOperation", lookup, true)
        }
        };
    }

    private async ValueTask<bool> Bundle(string write, string type, string id, CancellationToken token)
        => (await authorizer.AuthorizeAsync(new[] { write, SchedulerAuthority.OperationsRead },
            new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, type, id), token)).IsAllowed;

    private async ValueTask<bool> CurrentWriteAllowed(ManagementSchedulerOperationInput input, bool trigger, bool run, CancellationToken token)
    {
        string write = run ? SchedulerAuthority.RunCancel : trigger ? SchedulerAuthority.TriggerWrite
            : input.Manual is not null ? SchedulerAuthority.ManualRun : SchedulerAuthority.TaskWrite;
        string type = run ? SchedulerAuthority.RunResource : trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource;
        return await Bundle(write, type, SchedulerAuthority.Resource(input.ApplicationId, input.ObjectId), token)
            && (input.Kind != "create" || await Allowed(write, "management.application", input.ApplicationId, token));
    }

    private static ManagementAdministrativeAction Action(string operation, bool allowed, bool eligible)
        => new(operation, true, allowed && eligible, !allowed ? "management.scheduler.authorization_denied"
            : !eligible ? "management.scheduler.state_unavailable" : null);
}
