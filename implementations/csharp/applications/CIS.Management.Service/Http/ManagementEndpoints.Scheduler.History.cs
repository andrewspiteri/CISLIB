using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;

namespace CIS.Management.Service.Http;

internal static partial class ManagementEndpoints
{
    private static readonly ManagementFeature[] SchedulerHistoryFeatures =
    [
        new("getSchedulerRuns", 1, "GET", "/applications/{applicationId}/scheduler/runs", [SchedulerAuthority.RunRead]),
        new("getSchedulerRun", 1, "GET", "/applications/{applicationId}/scheduler/runs/{runId}", [SchedulerAuthority.RunRead]),
        new("getSchedulerAttempts", 1, "GET", "/applications/{applicationId}/scheduler/runs/{runId}/attempts", [SchedulerAuthority.RunRead]),
        new("getSchedulerEvent", 1, "GET", "/applications/{applicationId}/scheduler/triggers/{triggerId}/events/{eventId}", [SchedulerAuthority.EventRead]),
        new("getSchedulerEventRuns", 1, "GET", "/applications/{applicationId}/scheduler/triggers/{triggerId}/events/{eventId}/runs", [SchedulerAuthority.RunRead]),
        new("getSchedulerReadyRuns", 1, "GET", "/registrations/{registrationId}/scheduler/ready-runs", [SchedulerAuthority.WorkerRead]),
        new("getSchedulerRunCapsule", 1, "GET", "/registrations/{registrationId}/scheduler/runs/{runId}/capsule", [SchedulerAuthority.WorkerRead]),
        new("admitSchedulerAttempt", 1, "POST", "/applications/{applicationId}/scheduler/runs/{runId}/attempts", [SchedulerAuthority.WorkerAdmit]),
        new("reportSchedulerAttempt", 1, "PUT", "/applications/{applicationId}/scheduler/runs/{runId}/attempts/{attemptId}/report", [SchedulerAuthority.WorkerReport]),
        new("reconcileSchedulerRun", 1, "POST", "/applications/{applicationId}/scheduler/runs/{runId}/reconcile", [SchedulerAuthority.WorkerReconcile])
    ];

    private static void MapSchedulerHistory(RouteGroupBuilder group, ManagementServiceOptions options)
    {
        if (options.Scheduler is null)
        {
            return;
        }
        group.MapGet("/applications/{applicationId}/scheduler/runs", SchedulerRuns);
        group.MapGet("/applications/{applicationId}/scheduler/runs/{runId}", SchedulerRun);
        group.MapGet("/applications/{applicationId}/scheduler/runs/{runId}/attempts", SchedulerAttempts);
        group.MapGet("/applications/{applicationId}/scheduler/triggers/{triggerId}/events/{eventId}", SchedulerEvent);
        group.MapGet("/applications/{applicationId}/scheduler/triggers/{triggerId}/events/{eventId}/runs", SchedulerEventRuns);
        group.MapGet("/registrations/{registrationId}/scheduler/ready-runs", SchedulerReadyRuns);
        group.MapGet("/registrations/{registrationId}/scheduler/runs/{runId}/capsule", SchedulerWorkerCapsule);
        group.MapPost("/applications/{applicationId}/scheduler/runs/{runId}/attempts", SchedulerAttempt);
        group.MapPut("/applications/{applicationId}/scheduler/runs/{runId}/attempts/{attemptId}/report", SchedulerAttemptReport);
        group.MapPost("/applications/{applicationId}/scheduler/runs/{runId}/reconcile", SchedulerReconcile);
    }

    private static async Task<IResult> SchedulerRuns(HttpContext context, string applicationId,
        IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        string[] filters = ["taskId", "executionScope", "jobId", "eventId", "resourceId", "fromUtc", "untilUtc", "state",
            "applicationVersion", "buildId", "executionContractName", "executionContractVersion", "triggerApplicationId", "triggerId"];
        if (!ManagementWire.IsUuid(applicationId) || !SchedulerHistoryPage(context, filters, out int take, out string? raw)
            || !SchedulerHistoryQuery(context, out ManagementSchedulerHistoryQuery query))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        return await SchedulerRunPage(context, backend, cursors, applicationId, query, take, raw, "scheduler.runs");
    }

    private static async Task<IResult> SchedulerEventRuns(HttpContext context, string applicationId, string triggerId,
        string eventId, IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        if (!ManagementWire.IsUuid(applicationId) || !ManagementWire.IsUuid(triggerId) || !ManagementWire.IsUuid(eventId)
            || !SchedulerHistoryPage(context, [], out int take, out string? raw))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        return await SchedulerRunPage(context, backend, cursors, applicationId,
            new(EventId: eventId, TriggerApplicationId: applicationId, TriggerId: triggerId), take, raw, "scheduler.event-runs");
    }

    private static async Task<IResult> SchedulerRunPage(HttpContext context, IManagementSchedulerBackend backend,
        ManagementCursor cursors, string applicationId, ManagementSchedulerHistoryQuery query, int take, string? raw, string endpoint)
    {
        string actor = SchedulerHistoryScope(context, applicationId + ":" + Convert.ToHexStringLower(
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(query))));
        if (!cursors.TryDecode(raw, endpoint, actor, take, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>> response = await backend.ReadSchedulerRunsAsync(
            applicationId, query, after, take, context.RequestAborted);
        if (response.Status != 200 || response.Value is not { } rows)
        {
            return SchedulerHistoryData(context, backend, response);
        }
        string? next = response.HasMore && rows.Count != 0 ? cursors.Encode(endpoint, actor, take, rows[^1].RunId) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<ManagementSchedulerRun>(rows, next), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerRun(HttpContext context, string applicationId, string runId,
        IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        if (!SchedulerHistoryRead(context, applicationId, runId))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerDataResponse<ManagementSchedulerRunDetail> response = await backend.ReadSchedulerRunDetailAsync(
            applicationId, runId, context.RequestAborted);
        if (response.Status != 200 || response.Value is not { } detail)
        {
            return SchedulerHistoryData(context, backend, response);
        }
        var attempts = new List<ManagementSchedulerAttempt>();
        foreach (ManagementSchedulerAttempt attempt in detail.Attempts)
        {
            var candidate = new ManagementSchedulerRunDetail(detail.Run, attempts.Append(attempt).ToArray(),
                detail.CapturedContentAccess, detail.Capsule)
            {
                OriginalEffectProvenance = detail.OriginalEffectProvenance
            };
            try
            {
                if (ManagementSchedulerWire.EncodeResponse(candidate, backend.SchedulerWireLimits).Length
                    > backend.SchedulerWireLimits.MaximumBodyBytes - 4096)
                {
                    break;
                }
            }
            catch (ArgumentException)
            {
                break;
            }
            attempts.Add(attempt);
        }
        if (attempts.Count == 0 && detail.Attempts.Count != 0)
        {
            return ManagementSchedulerHttp.Problem(context, 503, "management.scheduler.response_too_large", backend.SchedulerWireLimits);
        }
        string? next = attempts.Count < detail.Attempts.Count ? cursors.EncodeSchedulerAttempt("scheduler.attempts",
            SchedulerHistoryScope(context, applicationId + "/" + runId), ManagementSchedulerLimits.DefaultPageSize, attempts[^1].Number) : null;
        return ManagementSchedulerHttp.Json(new ManagementSchedulerRunDetail(detail.Run, attempts.AsReadOnly(),
            detail.CapturedContentAccess, detail.Capsule, next)
        {
            OriginalEffectProvenance = detail.OriginalEffectProvenance
        }, backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerAttempts(HttpContext context, string applicationId, string runId,
        IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        const string endpoint = "scheduler.attempts";
        if (!ManagementWire.IsUuid(applicationId) || !ManagementWire.IsUuid(runId)
            || !SchedulerHistoryPage(context, [], out int take, out string? raw))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        string actor = SchedulerHistoryScope(context, applicationId + "/" + runId);
        if (!cursors.TryDecodeSchedulerAttempt(raw, endpoint, actor, take, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerAttempt>> response = await backend.ReadSchedulerAttemptsAsync(
            applicationId, runId, after, take, context.RequestAborted);
        if (response.Status != 200 || response.Value is not { } rows)
        {
            return SchedulerHistoryData(context, backend, response);
        }
        string? next = response.HasMore && rows.Count != 0 ? cursors.EncodeSchedulerAttempt(endpoint, actor, take, rows[^1].Number) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<ManagementSchedulerAttempt>(rows, next), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerEvent(HttpContext context, string applicationId, string triggerId,
        string eventId, IManagementSchedulerBackend backend)
        => !SchedulerHistoryRead(context, applicationId, triggerId) || !ManagementWire.IsUuid(eventId)
            ? SchedulerHistoryProblem(context, backend)
            : SchedulerHistoryData(context, backend, await backend.ReadSchedulerEventAsync(applicationId, triggerId, eventId, context.RequestAborted));

    private static async Task<IResult> SchedulerReadyRuns(HttpContext context, string registrationId,
        IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        const string endpoint = "scheduler.ready";
        if (!ManagementWire.IsUuid(registrationId) || !SchedulerHistoryPage(context, [], out int take, out string? raw))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        string actor = SchedulerHistoryScope(context, registrationId);
        if (!cursors.TryDecode(raw, endpoint, actor, take, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>> response = await backend.ReadSchedulerReadyRunsAsync(
            registrationId, after, take, context.RequestAborted);
        if (response.Status != 200 || response.Value is not { } rows)
        {
            return SchedulerHistoryData(context, backend, response);
        }
        string? next = response.HasMore && rows.Count != 0 ? cursors.Encode(endpoint, actor, take, rows[^1].RunId) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<ManagementSchedulerRun>(rows, next), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerWorkerCapsule(HttpContext context, string registrationId, string runId, IManagementSchedulerBackend backend)
        => !SchedulerHistoryRead(context, registrationId, runId) ? SchedulerHistoryProblem(context, backend)
            : SchedulerHistoryData(context, backend, await backend.ReadSchedulerWorkerCapsuleAsync(registrationId, runId, context.RequestAborted));

    private static async Task<IResult> SchedulerAttempt(HttpContext context, string applicationId, string runId, IManagementSchedulerBackend backend)
    {
        if (!SchedulerHistoryWrite(context, applicationId, runId))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerAttemptCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerAttemptCommand>(context, backend.SchedulerWireLimits);
        return command is null ? SchedulerHistoryProblem(context, backend)
            : SchedulerHistoryData(context, backend, await backend.AdmitSchedulerAttemptAsync(applicationId, runId, command, context.RequestAborted));
    }

    private static async Task<IResult> SchedulerAttemptReport(HttpContext context, string applicationId, string runId,
        string attemptId, IManagementSchedulerBackend backend)
    {
        if (!SchedulerHistoryWrite(context, applicationId, runId) || !ManagementWire.IsUuid(attemptId))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerAttemptReport? report = await ManagementSchedulerHttp.Read<ManagementSchedulerAttemptReport>(context, backend.SchedulerWireLimits);
        return report is null ? SchedulerHistoryProblem(context, backend)
            : SchedulerHistoryData(context, backend, await backend.ReportSchedulerAttemptAsync(applicationId, runId, attemptId, report, context.RequestAborted));
    }

    private static async Task<IResult> SchedulerReconcile(HttpContext context, string applicationId, string runId, IManagementSchedulerBackend backend)
    {
        if (!SchedulerHistoryWrite(context, applicationId, runId))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerReconciliationCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerReconciliationCommand>(context, backend.SchedulerWireLimits);
        return command is null ? SchedulerHistoryProblem(context, backend)
            : SchedulerHistoryData(context, backend, await backend.ReconcileSchedulerRunAsync(applicationId, runId, command, context.RequestAborted));
    }

    private static bool SchedulerHistoryRead(HttpContext context, string app, string id)
        => SchedulerHistoryWrite(context, app, id) && !ManagementConfigurationHttp.HasRequestBody(context);

    private static bool SchedulerHistoryWrite(HttpContext context, string app, string id)
        => ManagementWire.IsUuid(app) && ManagementWire.IsUuid(id) && context.Request.Query.Count == 0;

    private static bool SchedulerHistoryPage(HttpContext context, IReadOnlyList<string> filters, out int take, out string? raw)
    {
        take = ManagementSchedulerLimits.DefaultPageSize;
        raw = context.Request.Query["cursor"].FirstOrDefault();
        return !ManagementConfigurationHttp.HasRequestBody(context)
            && context.Request.Query.All(item => item.Value.Count == 1 && (item.Key is "pageSize" or "cursor" || filters.Contains(item.Key)))
            && (!context.Request.Query.ContainsKey("pageSize") || int.TryParse(context.Request.Query["pageSize"].ToString(), NumberStyles.None,
                CultureInfo.InvariantCulture, out take)) && take is >= 1 and <= ManagementSchedulerLimits.MaximumPageSize;
    }

    private static bool SchedulerHistoryQuery(HttpContext context, out ManagementSchedulerHistoryQuery query)
    {
        string? Value(string key) => context.Request.Query[key].FirstOrDefault();
        query = null!;
        try
        {
            string? name = Value("executionContractName");
            string? version = Value("executionContractVersion");
            if ((name is null) != (version is null))
            {
                return false;
            }
            MessageContract? contract = name is null ? null : new(name, int.Parse(version!, NumberStyles.None, CultureInfo.InvariantCulture));
            query = new(Value("taskId"), Value("executionScope"), Value("jobId"), Value("eventId"), Value("resourceId"),
                Value("fromUtc"), Value("untilUtc"), Value("state"), Value("applicationVersion"), Value("buildId"), contract,
                Value("triggerApplicationId"), Value("triggerId"));
            _ = ManagementSchedulerWire.EncodeRequest(query);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private static string SchedulerHistoryScope(HttpContext context, string resource)
        => ManagementDiscoveryQuery.Scope(ManagementHttp.Caller(context)!, resource, principal: context.User);

    private static IResult SchedulerHistoryProblem(HttpContext context, IManagementSchedulerBackend backend)
        => ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", backend.SchedulerWireLimits);

    private static IResult SchedulerHistoryData<T>(HttpContext context, IManagementSchedulerBackend backend,
        ManagementSchedulerDataResponse<T> response) where T : class
        => response.Status == 200 && response.Value is not null ? ManagementSchedulerHttp.Json(response.Value, backend.SchedulerWireLimits)
            : ManagementSchedulerHttp.Problem(context, response.Status, response.Code ?? "management.scheduler.unavailable", backend.SchedulerWireLimits);
}
