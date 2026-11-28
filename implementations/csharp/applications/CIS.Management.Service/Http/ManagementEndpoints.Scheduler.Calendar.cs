using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Http;

internal static partial class ManagementEndpoints
{
    private static readonly ManagementFeature[] SchedulerCalendarFeatures =
    [new("previewSchedulerCalendar", 1, "POST", "/applications/{applicationId}/scheduler/calendar/preview", [SchedulerAuthority.Preview])];

    private static void MapSchedulerCalendar(RouteGroupBuilder group, ManagementServiceOptions options)
    {
        if (options.Scheduler is not null)
        {
            group.MapPost("/applications/{applicationId}/scheduler/calendar/preview", PreviewSchedulerCalendar);
        }
    }

    private static async Task<IResult> PreviewSchedulerCalendar(HttpContext context, string applicationId,
        IManagementSchedulerCalendarBackend backend, IManagementSchedulerBackend scheduler)
    {
        if (!ManagementWire.IsUuid(applicationId) || !await context.RequestServices.GetRequiredService<ManagementSchedulerService>()
            .Allowed(SchedulerAuthority.Preview, "management.application", applicationId, context.RequestAborted))
        {
            return ManagementSchedulerHttp.Problem(context, 404, "management.scheduler.not_found", scheduler.SchedulerWireLimits);
        }
        if (context.Request.Query.Count != 0)
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", scheduler.SchedulerWireLimits);
        }
        ManagementSchedulerCalendarPreviewCommand? command = await ManagementSchedulerHttp.Read<ManagementSchedulerCalendarPreviewCommand>(context, scheduler.SchedulerWireLimits);
        if (command is null)
        {
            return ManagementSchedulerHttp.Problem(context, 400, "management.scheduler.invalid_request", scheduler.SchedulerWireLimits);
        }
        Persistence.ManagementStoreResult<ManagementSchedulerTaskPreview> result = await backend.PreviewSchedulerCalendarAsync(applicationId, command, context.RequestAborted);
        return result.IsKnownCommitted && result.Value is { } preview ? ManagementSchedulerHttp.Json(preview, scheduler.SchedulerWireLimits)
            : ManagementSchedulerHttp.Problem(context, result.Code == "management.scheduler.not_found" ? 404 : 503,
                result.Code ?? "management.scheduler.unavailable", scheduler.SchedulerWireLimits);
    }
}
