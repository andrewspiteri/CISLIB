using CIS.Management.Service.Scheduler;

namespace CIS.Management.Service.Backends;

public partial interface IManagementSchedulerBackend
{
    /// <summary>Optional registration-scoped responsibility inspection; no callback permit.</summary>
    Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadSchedulerResponsibilitiesAsync(string registrationId,
        string? after, int take, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>(503, Code: "management.scheduler.unsupported"));

    /// <summary>Optional separately charged actual-session diagnostic; original responsibility remains unchanged.</summary>
    Task<ManagementSchedulerDataResponse<ManagementSchedulerRun>> ReportSchedulerWaitingAsync(string registrationId, string runId,
        ManagementSchedulerWaitingObservation command, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<ManagementSchedulerRun>(503, Code: "management.scheduler.unsupported"));
}
