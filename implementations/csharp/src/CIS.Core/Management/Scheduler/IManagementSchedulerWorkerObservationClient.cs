namespace CIS.Management;

/// <summary>Optional native worker observations; reads and diagnostics grant no entry or recovery permission.</summary>
public interface IManagementSchedulerWorkerObservationClient
{
    /// <summary>Reads protected unsettled responsibilities without admitting entry or inferring closure.</summary>
    Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>> GetResponsibilitiesAsync(string registrationId,
        ManagementPageRequest? page = null, ManagementCallOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Reports or clears only this actual current session's bounded local compatibility diagnostic.</summary>
    Task<ManagementSchedulerCallResult<ManagementSchedulerRun>> ReportWaitingAsync(string registrationId, string runId,
        ManagementSchedulerWaitingObservation command, ManagementCallOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>A current session's local compatibility observation, never a statement about all fleet workers.</summary>
public sealed record ManagementSchedulerWaitingObservation(int CommandVersion, string ReasonCode);
