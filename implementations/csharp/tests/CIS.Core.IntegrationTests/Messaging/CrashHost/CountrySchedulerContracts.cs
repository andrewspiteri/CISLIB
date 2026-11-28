using CIS.Management;

namespace CIS.Tests.MessagingCrashFixture;

// Exact private parent-owned inputs for the existing CountryData crash-host branch.
public sealed record CountrySchedulerInput(int Version, string ManagementUrl, string CountrySourceUrl,
    string Schema, Guid CoordinationAuthority, string ApplicationId, string SettingsReleaseId, string SettingsGeneration);

public sealed record CountrySchedulerSources(string CalendarTaskId, string RequestedTaskId, string RequestedTriggerId);

public sealed record CountrySchedulerResult(int ProcessId, string InstanceId, string RegistrationId,
    string[] RunIds, string[] OriginalAttemptIds, string[] ContinuationAttemptIds, int Prefixes, int Completions,
    int CapturedBatchSize, bool ActualSettingsAdopted, bool NativeScopesJoined, string AcceptedReleaseId, string AcceptedGeneration,
    string RefusedCheckpointAttemptId);
