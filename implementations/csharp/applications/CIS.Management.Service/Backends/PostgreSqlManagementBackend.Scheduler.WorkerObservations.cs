using CIS.Management.Service.Scheduler;

namespace CIS.Management.Service.Backends;

internal sealed partial class PostgreSqlManagementBackend
{
    public Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadSchedulerResponsibilitiesAsync(string registrationId,
        string? after, int take, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReadResponsibilitiesAsync(registrationId, after, take, token));

    public Task<ManagementSchedulerDataResponse<ManagementSchedulerRun>> ReportSchedulerWaitingAsync(string registrationId, string runId,
        ManagementSchedulerWaitingObservation command, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReportWaitingAsync(registrationId, runId, CaptureSchedulerHistory(command), token));
}
