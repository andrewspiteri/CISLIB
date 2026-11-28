using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Backends;

internal sealed partial class PostgreSqlManagementBackend
{
    public Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadSchedulerRunsAsync(string applicationId,
        ManagementSchedulerHistoryQuery query, string? after, int take, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReadRunsAsync(applicationId, CaptureSchedulerHistory(query), after, take, token));
    public Task<ManagementSchedulerDataResponse<ManagementSchedulerRunDetail>> ReadSchedulerRunDetailAsync(string applicationId,
        string runId, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReadRunAsync(applicationId, runId, token));
    public Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerAttempt>>> ReadSchedulerAttemptsAsync(string applicationId,
        string runId, string? after, int take, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReadAttemptsAsync(applicationId, runId, after, take, token));
    public Task<ManagementSchedulerDataResponse<ManagementSchedulerEvent>> ReadSchedulerEventAsync(string applicationId,
        string triggerId, string eventId, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReadEventAsync(applicationId, triggerId, eventId, token));
    public Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadSchedulerReadyRunsAsync(string registrationId,
        string? after, int take, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReadReadyRunsAsync(registrationId, after, take, token));
    public Task<ManagementSchedulerDataResponse<ManagementSchedulerRunCapsule>> ReadSchedulerWorkerCapsuleAsync(string registrationId,
        string runId, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReadWorkerCapsuleAsync(registrationId, runId, token));
    public Task<ManagementSchedulerDataResponse<ManagementSchedulerAttemptAdmission>> AdmitSchedulerAttemptAsync(string applicationId,
        string runId, ManagementSchedulerAttemptCommand command, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.AdmitAttemptAsync(applicationId, runId, CaptureSchedulerHistory(command), token));
    public Task<ManagementSchedulerDataResponse<ManagementReportReceipt>> ReportSchedulerAttemptAsync(string applicationId,
        string runId, string attemptId, ManagementSchedulerAttemptReport report, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReportAttemptAsync(applicationId, runId, attemptId, CaptureSchedulerHistory(report), token));
    public Task<ManagementSchedulerDataResponse<ManagementSchedulerReconciliationResult>> ReconcileSchedulerRunAsync(string applicationId,
        string runId, ManagementSchedulerReconciliationCommand command, CancellationToken token = default)
        => SchedulerHistory(() => scheduler!.ReconcileRunAsync(applicationId, runId, CaptureSchedulerHistory(command), token));

    private T CaptureSchedulerHistory<T>(T command) where T : class
        => ManagementSchedulerWire.DecodeRequest<T>(ManagementSchedulerWire.EncodeRequest(command, SchedulerWireLimits), SchedulerWireLimits)!;

    private Task<ManagementSchedulerDataResponse<T>> SchedulerHistory<T>(Func<Task<ManagementSchedulerDataResponse<T>>> read) where T : class
        => SchedulerSelected && scheduler is not null ? read()
            : Task.FromResult(new ManagementSchedulerDataResponse<T>(503, Code: "management.scheduler.unselected"));
}
