using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Http;

internal static partial class ManagementEndpoints
{
    private static readonly ManagementFeature[] SchedulerWorkerObservationFeatures =
    [
        new("getSchedulerResponsibilities", 1, "GET", "/registrations/{registrationId}/scheduler/responsibilities", [SchedulerAuthority.WorkerRead]),
        new("reportSchedulerWaiting", 1, "PUT", "/registrations/{registrationId}/scheduler/runs/{runId}/waiting", [SchedulerAuthority.WorkerReport])
    ];

    private static void MapSchedulerWorkerObservations(RouteGroupBuilder group, ManagementServiceOptions options)
    {
        if (options.Scheduler is not null)
        {
            group.MapGet("/registrations/{registrationId}/scheduler/responsibilities", SchedulerResponsibilities);
            group.MapPut("/registrations/{registrationId}/scheduler/runs/{runId}/waiting", SchedulerWaiting);
        }
    }

    private static async Task<IResult> SchedulerResponsibilities(HttpContext context, string registrationId,
        IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        const string endpoint = "scheduler.responsibilities";
        if (!ManagementWire.IsUuid(registrationId) || !SchedulerAdminPage(context, [], out int take, out string? raw, out _))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        string actor = SchedulerHistoryScope(context, registrationId);
        if (!cursors.TryDecode(raw, endpoint, actor, take, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>> response = await backend.ReadSchedulerResponsibilitiesAsync(registrationId, after, take, context.RequestAborted);
        if (response.Status != 200 || response.Value is not { } rows)
        {
            return SchedulerHistoryData(context, backend, response);
        }
        string? next = response.HasMore && rows.Count != 0 ? cursors.Encode(endpoint, actor, take, rows[^1].RunId) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<ManagementSchedulerRun>(rows, next), backend.SchedulerWireLimits);
    }

    private static async Task<IResult> SchedulerWaiting(HttpContext context, string registrationId, string runId, IManagementSchedulerBackend backend)
    {
        if (!SchedulerHistoryWrite(context, registrationId, runId))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementSchedulerWaitingObservation? command = await ManagementSchedulerHttp.Read<ManagementSchedulerWaitingObservation>(context, backend.SchedulerWireLimits);
        return command is null ? SchedulerHistoryProblem(context, backend)
            : SchedulerHistoryData(context, backend, await backend.ReportSchedulerWaitingAsync(registrationId, runId, command, context.RequestAborted));
    }
}
