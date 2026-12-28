using CIS.Management;
using CIS.Messaging;

namespace CIS.Tests.MessagingCrashFixture;

// Private parent-owned process inputs; no production configuration mode is introduced.
public sealed record SchedulerProcessInput(int Version, string Mode, string ManagementUrl,
    string DataSchema, string OperationsSchema, string OutboxSchema, Guid CoordinationAuthority,
    string RegistrationId, ManagementSchedulerRunCapsule Capsule, string MarkerPath, string ResultPath,
    string StopPath, string ReleasePath, string CleanupReleasePath, string CheckpointPath,
    string Subject, string Issuer, string Audience);

public sealed record SchedulerProcessResult(int ProcessId, string InstanceId, string Artifact,
    string AssemblySha256, string BuildId, string HandlerId, string RegistrationId,
    string Outcome, string? AttemptId, string? OriginalProducerAttemptId, string? Generation,
    string? BusinessCompletion, bool CallbackSettled, string? ReasonCode = null,
    ManagementSchedulerAttemptCommand? RefusedAdmission = null, SchedulerContinuousProcessResult? Continuous = null,
    string? CallbackFailure = null);

public sealed record SchedulerContinuousProcessResult(string Environment, string ExecutionScope, string JobId, string ResourceId,
    MessageContract ExecutionContract, string Generation, ManagementWorkerBuildReference Build, int Iterations, int ScopeCleanups,
    string? StateAtControlClose, string? AdmissionAfterControlClose, string? FiniteRenewalBefore, string? FiniteRenewalAfter);
