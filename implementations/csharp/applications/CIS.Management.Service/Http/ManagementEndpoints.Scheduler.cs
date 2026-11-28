using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Http;

internal static partial class ManagementEndpoints
{
    private static readonly ManagementFeature[] SchedulerAdmissionFeatures =
    [
        new("submitSchedulerEvent", 1, "POST", "/applications/{applicationId}/scheduler/triggers/{triggerId}/events", [SchedulerAuthority.EventSubmit]),
        new("getSchedulerEventReceipt", 1, "GET", "/applications/{applicationId}/scheduler/triggers/{triggerId}/events/{eventId}/receipt", [SchedulerAuthority.ReceiptRead]),
        new("runSchedulerTaskNow", 1, "POST", "/applications/{applicationId}/scheduler/tasks/{taskId}/runs", [SchedulerAuthority.ManualRun, SchedulerAuthority.OperationsRead]),
        new("getSchedulerTaskOperation", 1, "GET", "/applications/{applicationId}/scheduler/tasks/{taskId}/operations/{key}", [SchedulerAuthority.OperationsRead]),
        new("cancelSchedulerRun", 1, "POST", "/applications/{applicationId}/scheduler/runs/{runId}/cancellation", [SchedulerAuthority.RunCancel, SchedulerAuthority.OperationsRead]),
        new("getSchedulerRunOperation", 1, "GET", "/applications/{applicationId}/scheduler/runs/{runId}/operations/{key}", [SchedulerAuthority.OperationsRead])
    ];

    private static void MapSchedulerAdmission(RouteGroupBuilder group, ManagementServiceOptions options)
    {
        if (options.Scheduler is null)
        {
            return;
        }
        group.MapPost("/applications/{applicationId}/scheduler/triggers/{triggerId}/events", SubmitSchedulerEvent);
        group.MapGet("/applications/{applicationId}/scheduler/triggers/{triggerId}/events/{eventId}/receipt", SchedulerEventReceipt);
        group.MapPost("/applications/{applicationId}/scheduler/tasks/{taskId}/runs", RunSchedulerTaskNow);
        group.MapGet("/applications/{applicationId}/scheduler/tasks/{taskId}/operations/{key}", SchedulerTaskOperation);
        group.MapPost("/applications/{applicationId}/scheduler/runs/{runId}/cancellation", CancelSchedulerRun);
        group.MapGet("/applications/{applicationId}/scheduler/runs/{runId}/operations/{key}", SchedulerRunOperation);
    }

    private static async Task<bool> SchedulerAllowed(HttpContext context, string applicationId, string objectId,
        bool trigger, string capability)
        => ManagementWire.IsUuid(applicationId) && ManagementWire.IsUuid(objectId)
            && await context.RequestServices.GetRequiredService<ManagementSchedulerService>().Allowed(capability,
                trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
                SchedulerAuthority.Resource(applicationId, objectId), context.RequestAborted);

    private static async Task<IResult> SubmitSchedulerEvent(HttpContext context, string applicationId, string triggerId,
        IManagementSchedulerBackend backend)
    {
        if (!await SchedulerAllowed(context, applicationId, triggerId, true, SchedulerAuthority.EventSubmit))
        {
            return ManagementSchedulerHttp.Problem(context, 404, "management.scheduler.not_found", backend.SchedulerWireLimits);
        }
        if (context.Request.Query.Count != 0)
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits);
        }
        ManagementSchedulerEventCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerEventCommand>(context, backend.SchedulerWireLimits);
        return command is null ? ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits)
            : ManagementSchedulerHttp.Event(context, await backend.SubmitSchedulerEventAsync(applicationId, triggerId, command, context.RequestAborted), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerEventReceipt(HttpContext context, string applicationId, string triggerId,
        string eventId, IManagementSchedulerBackend backend)
    {
        if (!await SchedulerAllowed(context, applicationId, triggerId, true, SchedulerAuthority.ReceiptRead))
        {
            return ManagementSchedulerHttp.Problem(context, 404, "management.scheduler.not_found", backend.SchedulerWireLimits);
        }
        if (!ManagementWire.IsUuid(eventId) || context.Request.Query.Count != 0 || ManagementConfigurationHttp.HasRequestBody(context))
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits);
        }
        return ManagementSchedulerHttp.Event(context, await backend.ReadSchedulerEventReceiptAsync(applicationId, triggerId, eventId,
            context.RequestAborted), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> RunSchedulerTaskNow(HttpContext context, string applicationId, string taskId,
        IManagementSchedulerBackend backend)
    {
        if (!await SchedulerAllowed(context, applicationId, taskId, false, SchedulerAuthority.ManualRun))
        {
            return ManagementSchedulerHttp.Problem(context, 404, "management.scheduler.not_found", backend.SchedulerWireLimits);
        }
        string key = context.Request.Headers["Idempotency-Key"].ToString();
        string match = context.Request.Headers.IfMatch.ToString();
        if (!context.Request.Headers.ContainsKey("If-Match"))
        {
            return ManagementSchedulerHttp.Problem(context, 428, "management.scheduler.precondition_required", backend.SchedulerWireLimits);
        }
        if (context.Request.Query.Count != 0 || context.Request.Headers["Idempotency-Key"].Count != 1
            || !ManagementWire.IsOperationKey(key) || context.Request.Headers.IfMatch.Count != 1 || !ManagementWire.IsStrongETag(match))
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits);
        }
        ManagementSchedulerManualRunCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerManualRunCommand>(context, backend.SchedulerWireLimits);
        return command is null ? ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits)
            : ManagementSchedulerHttp.Operation(context, await backend.RunSchedulerTaskNowAsync(applicationId, taskId, key, match, command,
                context.RequestAborted), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerTaskOperation(HttpContext context, string applicationId, string taskId,
        string key, IManagementSchedulerBackend backend)
    {
        if (!await SchedulerAllowed(context, applicationId, taskId, false, SchedulerAuthority.OperationsRead))
        {
            return ManagementSchedulerHttp.Problem(context, 404, "management.scheduler.not_found", backend.SchedulerWireLimits);
        }
        if (!ManagementWire.IsOperationKey(key) || context.Request.Query.Count != 0 || ManagementConfigurationHttp.HasRequestBody(context))
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits);
        }
        return ManagementSchedulerHttp.Operation(context, await backend.LookupSchedulerTaskAsync(applicationId, taskId, key,
            context.RequestAborted), backend.SchedulerWireLimits);
    }

    private static async Task<bool> SchedulerRunAllowed(HttpContext context, string applicationId, string runId, string capability)
        => ManagementWire.IsUuid(applicationId) && ManagementWire.IsUuid(runId)
            && await context.RequestServices.GetRequiredService<ManagementSchedulerService>().Allowed(capability,
                SchedulerAuthority.RunResource, SchedulerAuthority.Resource(applicationId, runId), context.RequestAborted);

    private static async Task<IResult> CancelSchedulerRun(HttpContext context, string applicationId, string runId,
        IManagementSchedulerBackend backend)
    {
        if (!await SchedulerRunAllowed(context, applicationId, runId, SchedulerAuthority.RunCancel))
        {
            return ManagementSchedulerHttp.Problem(context, 404, "management.scheduler.not_found", backend.SchedulerWireLimits);
        }
        string key = context.Request.Headers["Idempotency-Key"].ToString();
        if (context.Request.Query.Count != 0 || context.Request.Headers["Idempotency-Key"].Count != 1
            || !ManagementWire.IsOperationKey(key) || context.Request.Headers.ContainsKey("If-Match"))
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits);
        }
        ManagementSchedulerStateCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerStateCommand>(context, backend.SchedulerWireLimits);
        return command is null || !ManagementSchedulerWire.IsStateIntent(command.Intent, ManagementSchedulerStateTarget.Run)
            ? ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits)
            : ManagementSchedulerHttp.Operation(context, await backend.CancelSchedulerRunAsync(applicationId, runId, key, command,
                context.RequestAborted), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerRunOperation(HttpContext context, string applicationId, string runId,
        string key, IManagementSchedulerBackend backend)
    {
        if (!await SchedulerRunAllowed(context, applicationId, runId, SchedulerAuthority.OperationsRead))
        {
            return ManagementSchedulerHttp.Problem(context, 404, "management.scheduler.not_found", backend.SchedulerWireLimits);
        }
        if (!ManagementWire.IsOperationKey(key) || context.Request.Query.Count != 0 || ManagementConfigurationHttp.HasRequestBody(context))
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits);
        }
        return ManagementSchedulerHttp.Operation(context, await backend.LookupSchedulerRunAsync(applicationId, runId, key,
            context.RequestAborted), backend.SchedulerWireLimits);
    }
}
