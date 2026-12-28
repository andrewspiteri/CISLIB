namespace CIS.Management;

public sealed partial class ManagementSchedulerClient : IManagementSchedulerWorkerObservationClient
{
    /// <inheritdoc />
    public Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>> GetResponsibilitiesAsync(string registrationId,
        ManagementPageRequest? page = null, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
        => CallAsync<ManagementPage<ManagementSchedulerRun>>("GET", Registration(registrationId) + "/responsibilities",
            page: page ?? new(), options: options, token: cancellationToken);

    /// <inheritdoc />
    public Task<ManagementSchedulerCallResult<ManagementSchedulerRun>> ReportWaitingAsync(string registrationId, string runId,
        ManagementSchedulerWaitingObservation command, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
        => CallAsync<ManagementSchedulerRun>("PUT", Registration(registrationId) + "/runs/" + Uuid(runId) + "/waiting", command,
            check: value => Require(value is ManagementSchedulerRun run && run.RunId == runId), options: options, token: cancellationToken);
}
