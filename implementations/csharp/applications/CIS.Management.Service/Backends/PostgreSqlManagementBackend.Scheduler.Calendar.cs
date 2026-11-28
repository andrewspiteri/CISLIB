using System.Globalization;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Backends;

internal sealed partial class PostgreSqlManagementBackend : IManagementSchedulerCalendarBackend
{
    public async Task<ManagementStoreResult<ManagementSchedulerTaskPreview>> PreviewSchedulerCalendarAsync(string applicationId,
        ManagementSchedulerCalendarPreviewCommand command, CancellationToken token = default)
    {
        if (options.Scheduler is null || scheduler is null)
        {
            return Refused<ManagementSchedulerTaskPreview>("management.scheduler.unselected");
        }
        ManagementSchedulerWire.EncodeRequest(command, options.Scheduler.WireLimits);
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        if (!application.IsKnownCommitted || application.Value is null)
        {
            return new(null, application.Code ?? "management.scheduler.not_found", application.AttemptCompletion, false);
        }
        if (!await scheduler.Allowed(SchedulerAuthority.Preview, "management.application", applicationId, token))
        {
            return Refused<ManagementSchedulerTaskPreview>("management.scheduler.not_found");
        }
        ManagementSchedulerTaskPreview preview;
        try
        {
            IReadOnlyList<DateTimeOffset> next = ManagementSchedulerCalendarEvaluator.Preview(command.Calendar,
                DateTimeOffset.Parse(command.FromUtc, CultureInfo.InvariantCulture), command.Count);
            preview = new(true, [], [], false, next.Select(ManagementSchedulerCalendarProvider.Timestamp).ToArray(),
                command.Calendar.Form == "fixedDelay" ? "completionDependent" : "eligible");
        }
        catch (Exception error) when (error is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            preview = new(false, [new("/calendar", "management.scheduler.calendar_unavailable", "The complete calendar cannot be evaluated on this authority.")],
                [], false, [], "unsupported");
        }
        return new(preview, null, application.AttemptCompletion, true);
    }
}
