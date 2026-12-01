using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Http;

internal static partial class ManagementEndpoints
{
    private static readonly ManagementFeature[] SchedulerAdministrationFeatures =
    [
        new("listSchedulerTriggers", 1, "GET", "/applications/{applicationId}/scheduler/triggers", [SchedulerAuthority.TriggerRead]),
        new("createSchedulerTrigger", 1, "POST", "/applications/{applicationId}/scheduler/triggers", [SchedulerAuthority.TriggerWrite, SchedulerAuthority.OperationsRead]),
        new("getSchedulerTrigger", 1, "GET", "/applications/{applicationId}/scheduler/triggers/{triggerId}", [SchedulerAuthority.TriggerRead]),
        new("updateSchedulerTrigger", 1, "PUT", "/applications/{applicationId}/scheduler/triggers/{triggerId}", [SchedulerAuthority.TriggerWrite, SchedulerAuthority.OperationsRead]),
        new("changeSchedulerTriggerState", 1, "POST", "/applications/{applicationId}/scheduler/triggers/{triggerId}/state", [SchedulerAuthority.TriggerWrite, SchedulerAuthority.OperationsRead]),
        new("getSchedulerTriggerOperation", 1, "GET", "/applications/{applicationId}/scheduler/triggers/{triggerId}/operations/{key}", [SchedulerAuthority.OperationsRead]),
        new("listSchedulerTasks", 1, "GET", "/applications/{applicationId}/scheduler/tasks", [SchedulerAuthority.TaskRead]),
        new("createSchedulerTask", 1, "POST", "/applications/{applicationId}/scheduler/tasks", [SchedulerAuthority.TaskWrite, SchedulerAuthority.OperationsRead]),
        new("getSchedulerTask", 1, "GET", "/applications/{applicationId}/scheduler/tasks/{taskId}", [SchedulerAuthority.TaskRead]),
        new("updateSchedulerTask", 1, "PUT", "/applications/{applicationId}/scheduler/tasks/{taskId}", [SchedulerAuthority.TaskWrite, SchedulerAuthority.OperationsRead]),
        new("changeSchedulerTaskState", 1, "POST", "/applications/{applicationId}/scheduler/tasks/{taskId}/state", [SchedulerAuthority.TaskWrite, SchedulerAuthority.OperationsRead]),
        new("previewSchedulerTask", 1, "POST", "/applications/{applicationId}/scheduler/tasks/preview", [SchedulerAuthority.Preview]),
        new("getApplicationCapabilityDefinitions", 1, "GET", "/applications/{applicationId}/capability-definitions", [SchedulerAuthority.DefinitionsRead]),
        new("getApplicationCapabilityDefinition", 1, "GET", "/applications/{applicationId}/capability-definition", [SchedulerAuthority.DefinitionsRead]),
        new("listAvailableSchedulerTriggers", 1, "GET", "/applications/{consumerAppId}/scheduler/available-triggers", [SchedulerAuthority.DefinitionsRead, SchedulerAuthority.TriggerRead]),
        new("listAvailableSchedulerTriggerProviders", 1, "GET", "/applications/{consumerAppId}/scheduler/available-trigger-providers", [SchedulerAuthority.DefinitionsRead])
    ];

    private static void MapSchedulerAdministration(RouteGroupBuilder group, ManagementServiceOptions options)
    {
        if (options.Scheduler is null)
        {
            return;
        }
        group.MapGet("/applications/{applicationId}/scheduler/triggers", SchedulerTriggers);
        group.MapPost("/applications/{applicationId}/scheduler/triggers", CreateSchedulerTrigger);
        group.MapGet("/applications/{applicationId}/scheduler/triggers/{triggerId}", SchedulerTrigger);
        group.MapPut("/applications/{applicationId}/scheduler/triggers/{triggerId}", UpdateSchedulerTrigger);
        group.MapPost("/applications/{applicationId}/scheduler/triggers/{triggerId}/state", ChangeSchedulerTrigger);
        group.MapGet("/applications/{applicationId}/scheduler/triggers/{triggerId}/operations/{key}", SchedulerTriggerOperation);
        group.MapGet("/applications/{applicationId}/scheduler/tasks", SchedulerTasks);
        group.MapPost("/applications/{applicationId}/scheduler/tasks", CreateSchedulerTask);
        group.MapGet("/applications/{applicationId}/scheduler/tasks/{taskId}", SchedulerTask);
        group.MapPut("/applications/{applicationId}/scheduler/tasks/{taskId}", UpdateSchedulerTask);
        group.MapPost("/applications/{applicationId}/scheduler/tasks/{taskId}/state", ChangeSchedulerTask);
        group.MapPost("/applications/{applicationId}/scheduler/tasks/preview", PreviewSchedulerTask);
        group.MapGet("/applications/{applicationId}/capability-definitions", SchedulerDefinitions);
        group.MapGet("/applications/{applicationId}/capability-definition", SchedulerDefinition);
        group.MapGet("/applications/{consumerAppId}/scheduler/available-triggers", AvailableSchedulerTriggers);
        group.MapGet("/applications/{consumerAppId}/scheduler/available-trigger-providers", AvailableSchedulerTriggerProviders);
    }

    private static Task<IResult> SchedulerTriggers(HttpContext context, string applicationId, IManagementSchedulerBackend backend, ManagementCursor cursors)
        => SchedulerObjectPage(context, applicationId, backend, cursors, true);

    private static Task<IResult> SchedulerTasks(HttpContext context, string applicationId, IManagementSchedulerBackend backend, ManagementCursor cursors)
        => SchedulerObjectPage(context, applicationId, backend, cursors, false);

    private static async Task<IResult> SchedulerObjectPage(HttpContext context, string app, IManagementSchedulerBackend backend,
        ManagementCursor cursors, bool trigger)
    {
        if (!ManagementWire.IsUuid(app) || !SchedulerAdminPage(context, [], out int take, out string? raw, out _))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        string endpoint = trigger ? "scheduler.triggers" : "scheduler.tasks";
        string actor = SchedulerHistoryScope(context, app);
        if (!cursors.TryDecode(raw, endpoint, actor, take, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        if (trigger)
        {
            ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>> result = await backend.ReadSchedulerTriggersAsync(app, after, take, context.RequestAborted);
            return SchedulerAdminPageResult(context, backend, cursors, endpoint, actor, take, result, item => item.TriggerId);
        }
        ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>> tasks = await backend.ReadSchedulerTasksAsync(app, after, take, context.RequestAborted);
        return SchedulerAdminPageResult(context, backend, cursors, endpoint, actor, take, tasks, item => item.TaskId);
    }

    private static IResult SchedulerAdminPageResult<T>(HttpContext context, IManagementSchedulerBackend backend, ManagementCursor cursors,
        string endpoint, string actor, int take, ManagementStoreResult<IReadOnlyList<T>> result, Func<T, string> id) where T : class
    {
        if (!result.IsKnownCommitted || result.Value is not { } rows)
        {
            return SchedulerAdminResult(context, backend, result);
        }
        string? next = result.HasMore && rows.Count != 0 ? cursors.Encode(endpoint, actor, take, id(rows[^1])) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<T>(rows, next), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerTrigger(HttpContext context, string applicationId, string triggerId, IManagementSchedulerBackend backend)
        => !SchedulerHistoryRead(context, applicationId, triggerId) ? SchedulerHistoryProblem(context, backend)
            : SchedulerAdminResult(context, backend, await backend.ReadSchedulerTriggerAsync(applicationId, triggerId, context.RequestAborted));

    private static async Task<IResult> SchedulerTask(HttpContext context, string applicationId, string taskId, IManagementSchedulerBackend backend)
        => !SchedulerHistoryRead(context, applicationId, taskId) ? SchedulerHistoryProblem(context, backend)
            : SchedulerAdminResult(context, backend, await backend.ReadSchedulerTaskAsync(applicationId, taskId, context.RequestAborted));

    private static Task<IResult> CreateSchedulerTrigger(HttpContext context, string applicationId, IManagementSchedulerBackend backend)
        => SchedulerAdminWrite(context, applicationId, null, backend, true, false);

    private static Task<IResult> CreateSchedulerTask(HttpContext context, string applicationId, IManagementSchedulerBackend backend)
        => SchedulerAdminWrite(context, applicationId, null, backend, false, false);

    private static Task<IResult> UpdateSchedulerTrigger(HttpContext context, string applicationId, string triggerId, IManagementSchedulerBackend backend)
        => SchedulerAdminWrite(context, applicationId, triggerId, backend, true, false);

    private static Task<IResult> UpdateSchedulerTask(HttpContext context, string applicationId, string taskId, IManagementSchedulerBackend backend)
        => SchedulerAdminWrite(context, applicationId, taskId, backend, false, false);

    private static Task<IResult> ChangeSchedulerTrigger(HttpContext context, string applicationId, string triggerId, IManagementSchedulerBackend backend)
        => SchedulerAdminWrite(context, applicationId, triggerId, backend, true, true);

    private static Task<IResult> ChangeSchedulerTask(HttpContext context, string applicationId, string taskId, IManagementSchedulerBackend backend)
        => SchedulerAdminWrite(context, applicationId, taskId, backend, false, true);

    private static async Task<IResult> SchedulerAdminWrite(HttpContext context, string app, string? id,
        IManagementSchedulerBackend backend, bool trigger, bool state)
    {
        if (!ManagementWire.IsUuid(app) || id is not null && !ManagementWire.IsUuid(id))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        bool create = id is null;
        string key = context.Request.Headers["Idempotency-Key"].ToString();
        string match = create ? context.Request.Headers.IfNoneMatch.ToString() : context.Request.Headers.IfMatch.ToString();
        if (!context.Request.Headers.ContainsKey(create ? "If-None-Match" : "If-Match"))
        {
            return ManagementSchedulerHttp.Problem(context, 428, "management.scheduler.precondition_required", backend.SchedulerWireLimits);
        }
        if (context.Request.Query.Count != 0 || context.Request.Headers["Idempotency-Key"].Count != 1 || !ManagementWire.IsOperationKey(key)
            || context.Request.Headers[create ? "If-None-Match" : "If-Match"].Count != 1
            || context.Request.Headers.ContainsKey(create ? "If-Match" : "If-None-Match")
            || (create ? match != "*" : !ManagementWire.IsStrongETag(match)))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerResponse response;
        if (state)
        {
            ManagementSchedulerStateCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerStateCommand>(context, backend.SchedulerWireLimits);
            if (command is null || !ManagementSchedulerWire.IsStateIntent(command.Intent,
                trigger ? ManagementSchedulerStateTarget.Trigger : ManagementSchedulerStateTarget.Task))
            {
                return SchedulerHistoryProblem(context, backend);
            }
            response = trigger ? await backend.ChangeSchedulerTriggerStateAsync(app, id!, key, match, command, context.RequestAborted)
                : await backend.ChangeSchedulerTaskStateAsync(app, id!, key, match, command, context.RequestAborted);
        }
        else if (trigger)
        {
            ManagementSchedulerTriggerCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerTriggerCommand>(context, backend.SchedulerWireLimits);
            if (command is null || id is not null && id != command.TriggerId)
            {
                return SchedulerHistoryProblem(context, backend);
            }
            response = create ? await backend.CreateSchedulerTriggerAsync(app, key, command, context.RequestAborted)
                : await backend.UpdateSchedulerTriggerAsync(app, id!, key, match, command, context.RequestAborted);
        }
        else
        {
            ManagementSchedulerTaskCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerTaskCommand>(context, backend.SchedulerWireLimits);
            if (command is null || id is not null && id != command.TaskId)
            {
                return SchedulerHistoryProblem(context, backend);
            }
            response = create ? await backend.CreateSchedulerTaskAsync(app, key, command, context.RequestAborted)
                : await backend.UpdateSchedulerTaskAsync(app, id!, key, match, command, context.RequestAborted);
        }
        return ManagementSchedulerHttp.Operation(context, response, backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerTriggerOperation(HttpContext context, string applicationId, string triggerId,
        string key, IManagementSchedulerBackend backend)
        => !SchedulerHistoryRead(context, applicationId, triggerId) || !ManagementWire.IsOperationKey(key)
            ? SchedulerHistoryProblem(context, backend)
            : ManagementSchedulerHttp.Operation(context, await backend.LookupSchedulerTriggerAsync(applicationId, triggerId, key,
                context.RequestAborted), backend.SchedulerWireLimits);

    private static async Task<IResult> PreviewSchedulerTask(HttpContext context, string applicationId, IManagementSchedulerBackend backend)
    {
        if (!ManagementWire.IsUuid(applicationId) || context.Request.Query.Count != 0)
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerTaskPreviewCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerTaskPreviewCommand>(context, backend.SchedulerWireLimits);
        return command is null ? SchedulerHistoryProblem(context, backend)
            : SchedulerAdminResult(context, backend, await backend.PreviewSchedulerTaskAsync(applicationId, command, context.RequestAborted));
    }

    private static async Task<IResult> SchedulerDefinitions(HttpContext context, string applicationId,
        IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        if (!ManagementWire.IsUuid(applicationId) || !SchedulerAdminPage(context,
            ["kind", "executionScope", "definitionId", "definitionVersion"], out int take, out string? raw, out Dictionary<string, string> values))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        var query = new ManagementCapabilityQuery(values.GetValueOrDefault("kind"), values.GetValueOrDefault("executionScope"),
            values.GetValueOrDefault("definitionId"), values.GetValueOrDefault("definitionVersion"));
        try
        {
            _ = ManagementSchedulerWire.EncodeRequest(query);
        }
        catch (ArgumentException)
        {
            return SchedulerHistoryProblem(context, backend);
        }
        string actor = SchedulerHistoryScope(context, applicationId + ":" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(query))));
        const string endpoint = "scheduler.definitions";
        if (!cursors.TryDecodeSchedulerDefinition(raw, endpoint, actor, take, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementStoreResult<IReadOnlyList<ManagementCapabilityDefinition>> result = await backend.ReadSchedulerDefinitionsAsync(applicationId, query, after, take, context.RequestAborted);
        if (!result.IsKnownCommitted || result.Value is not { } rows)
        {
            return SchedulerAdminResult(context, backend, result);
        }
        string? next = result.HasMore && rows.Count != 0 ? cursors.EncodeSchedulerDefinition(endpoint, actor, take,
            PostgreSqlManagementStore.SchedulerDefinitionPosition(rows[^1].Key)) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<ManagementCapabilityDefinition>(rows, next), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerDefinition(HttpContext context, string applicationId, IManagementSchedulerBackend backend)
    {
        if (!ManagementWire.IsUuid(applicationId) || ManagementConfigurationHttp.HasRequestBody(context)
            || !ManagementDiscoveryQuery.TryReadValues(context, ["ownerApplication", "kind", "executionScope", "definitionId", "definitionVersion"], out Dictionary<string, string> values)
            || values.Count != 5)
        {
            return SchedulerHistoryProblem(context, backend);
        }
        var key = new ManagementCapabilityKey(values["ownerApplication"], values["kind"], values["executionScope"], values["definitionId"], values["definitionVersion"]);
        try
        {
            _ = ManagementSchedulerWire.EncodeResponse(key);
        }
        catch (ArgumentException)
        {
            return SchedulerHistoryProblem(context, backend);
        }
        return SchedulerAdminResult(context, backend, await backend.ReadSchedulerDefinitionAsync(applicationId, key, context.RequestAborted));
    }

    private static bool SchedulerAdminPage(HttpContext context, string[] filters, out int take, out string? cursor,
        out Dictionary<string, string> values)
    {
        take = ManagementSchedulerLimits.DefaultPageSize;
        cursor = null;
        if (ManagementConfigurationHttp.HasRequestBody(context)
            || !ManagementDiscoveryQuery.TryReadValues(context, ["pageSize", "cursor", .. filters], out values))
        {
            values = new(StringComparer.Ordinal);
            return false;
        }
        values.TryGetValue("cursor", out cursor);
        return (!values.TryGetValue("pageSize", out string? size) || int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out take))
            && ManagementWire.IsPageRequest(new(take, cursor));
    }

    private static IResult SchedulerAdminResult<T>(HttpContext context, IManagementSchedulerBackend backend, ManagementStoreResult<T> result) where T : class
        => result.IsKnownCommitted && result.Value is not null ? ManagementSchedulerHttp.Json(result.Value, backend.SchedulerWireLimits)
            : ManagementSchedulerHttp.Problem(context, result.Code is "management.scheduler.not_found" or "management.not_found" or "management.application.not_found" ? 404 : 503,
                result.Code ?? "management.scheduler.unavailable", backend.SchedulerWireLimits);
}
