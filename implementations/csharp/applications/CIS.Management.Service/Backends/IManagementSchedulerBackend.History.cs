using CIS.Management.Service.Scheduler;

namespace CIS.Management.Service.Backends;

public partial interface IManagementSchedulerBackend
{
    Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadSchedulerRunsAsync(string applicationId,
        ManagementSchedulerHistoryQuery query, string? after, int take, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<ManagementSchedulerRunDetail>> ReadSchedulerRunDetailAsync(string applicationId,
        string runId, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<ManagementSchedulerRunDetail>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerAttempt>>> ReadSchedulerAttemptsAsync(string applicationId,
        string runId, string? after, int take, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerAttempt>>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<ManagementSchedulerEvent>> ReadSchedulerEventAsync(string applicationId,
        string triggerId, string eventId, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<ManagementSchedulerEvent>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadSchedulerReadyRunsAsync(string registrationId,
        string? after, int take, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<ManagementSchedulerRunCapsule>> ReadSchedulerWorkerCapsuleAsync(string registrationId,
        string runId, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<ManagementSchedulerRunCapsule>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<ManagementSchedulerAttemptAdmission>> AdmitSchedulerAttemptAsync(string applicationId,
        string runId, ManagementSchedulerAttemptCommand command, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<ManagementSchedulerAttemptAdmission>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<ManagementReportReceipt>> ReportSchedulerAttemptAsync(string applicationId,
        string runId, string attemptId, ManagementSchedulerAttemptReport report, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<ManagementReportReceipt>(503, Code: "management.scheduler.unsupported"));
    Task<ManagementSchedulerDataResponse<ManagementSchedulerReconciliationResult>> ReconcileSchedulerRunAsync(string applicationId,
        string runId, ManagementSchedulerReconciliationCommand command, CancellationToken token = default)
        => Task.FromResult(new ManagementSchedulerDataResponse<ManagementSchedulerReconciliationResult>(503, Code: "management.scheduler.unsupported"));
}
