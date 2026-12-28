using CIS.Messaging;

namespace CIS.Management;

/// <summary>A bounded application-owned committed checkpoint reference, not stored state or permission to resume arbitrary code.</summary>
public sealed record ManagementSchedulerCheckpointReference(string RunId, MessageOperationReference OriginalOperation,
    MessageContract Contract, string OriginalAttemptId, string Boundary, string Sha256);

/// <summary>One retained original event submitted through the common port; transport retries preserve this exact meaning.</summary>
public sealed record ManagementSchedulerEventSubmission(string ApplicationId, string TriggerId, ManagementSchedulerEventCommand Command);

/// <summary>A committed original business or checkpoint-progress intent; physical callback and scope settlement are deliberately absent.</summary>
public sealed record ManagementSchedulerOutcomeIntent(string ApplicationId, string RunId, string AttemptId,
    string RegistrationId, ManagementSchedulerExecutionIdentity Executor, ManagementSchedulerAttemptReport Entered,
    ManagementSchedulerAttemptReport Report);
