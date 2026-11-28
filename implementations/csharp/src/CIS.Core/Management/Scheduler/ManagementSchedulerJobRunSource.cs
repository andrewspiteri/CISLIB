using System.Globalization;
using System.Text;
using CIS.Jobs;
using CIS.Management.Wire;
using CIS.Messaging;

namespace CIS.Management;

/// <summary>Adapts one explicitly selected native worker session to immutable Jobs occurrences without polling or starting work.</summary>
/// <remarks>Constructing a run grants no authority. Jobs independently authenticates and authorizes its execution scope,
/// acquires its actual native lease, and calls the durable attempt boundary before final local entry checks.</remarks>
public sealed class ManagementSchedulerJobRunSource : IJobRunSource
{
    private readonly IManagementSchedulerWorkerClient client;
    private readonly object sessionGate = new();
    private string? registrationId;
    private readonly string applicationVersion;
    private readonly string? sourceRevision;
    private readonly TimeProvider clock;

    /// <summary>Captures the actual host-selected registration and release observations, borrowing its existing native client.</summary>
    public ManagementSchedulerJobRunSource(IManagementSchedulerWorkerClient client, string registrationId,
        string applicationVersion, string? sourceRevision = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!ManagementWire.IsUuid(registrationId))
        {
            throw new ArgumentException("Supply the original native worker registration.", nameof(registrationId));
        }
        _ = new ManagementWorkerBuildReference(applicationVersion, "validation", "validation", sourceRevision);
        this.client = client;
        this.registrationId = registrationId;
        this.applicationVersion = applicationVersion;
        this.sourceRevision = sourceRevision;
        clock = timeProvider ?? TimeProvider.System;
    }

    private ManagementSchedulerJobRunSource(IManagementSchedulerWorkerClient client, string applicationVersion,
        string? sourceRevision, TimeProvider? timeProvider)
    {
        ArgumentNullException.ThrowIfNull(client);
        _ = new ManagementWorkerBuildReference(applicationVersion, "validation", "validation", sourceRevision);
        this.client = client;
        this.applicationVersion = applicationVersion;
        this.sourceRevision = sourceRevision;
        clock = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Creates a passive source awaiting the existing managed control owner's actual registration confirmation.</summary>
    public static ManagementSchedulerJobRunSource CreateUnbound(IManagementSchedulerWorkerClient client,
        string applicationVersion, string? sourceRevision = null, TimeProvider? timeProvider = null)
        => new(client, applicationVersion, sourceRevision, timeProvider);

    /// <summary>Binds future runs to a host-validated current registration, preserving every previously created entry and report.</summary>
    /// <remarks>This observed registration grants no authority; native admission independently verifies its actual owner.</remarks>
    public void RebindRegistration(string currentRegistrationId)
    {
        if (!ManagementWire.IsUuid(currentRegistrationId))
        {
            throw new ArgumentException("Supply the actual confirmed native registration.", nameof(currentRegistrationId));
        }
        lock (sessionGate)
        {
            registrationId = currentRegistrationId;
        }
    }

    /// <inheritdoc />
    public string SourceId => "cis.management.scheduler";

    /// <inheritdoc />
    public JobRunSourceCapabilities Capabilities => JobRunSourceCapabilities.ExternallyAdmittedOccurrences;

    internal bool UsesClient(IManagementSchedulerWorkerClient expected) => ReferenceEquals(client, expected);

    /// <summary>Copies the complete capsule and exact trusted five-part Job binding; no current alias can reinterpret it.</summary>
    public AdmittedJobRun CreateRun(ManagementSchedulerRunCapsule capsule, ManagementCapabilityKey registeredJob,
        JobAttemptRole role = JobAttemptRole.Execution)
        => CreateRunCore(capsule, registeredJob, role, null);

    /// <summary>Creates an explicit continuation only after the authorized application resolves original outcome and validates its own committed guarded checkpoint.</summary>
    /// <remarks>The reference is passive metadata, not Management attestation of application SQL, a lease or an automatic replay decision.</remarks>
    public AdmittedJobRun CreateContinuation(ManagementSchedulerRunCapsule capsule, ManagementCapabilityKey registeredJob,
        ManagementSchedulerCheckpointReference checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        _ = ManagementSchedulerWire.EncodeRequest(checkpoint);
        return CreateRunCore(capsule, registeredJob, JobAttemptRole.Continuation, checkpoint);
    }

    private AdmittedJobRun CreateRunCore(ManagementSchedulerRunCapsule capsule, ManagementCapabilityKey registeredJob,
        JobAttemptRole role, ManagementSchedulerCheckpointReference? checkpoint)
    {
        ArgumentNullException.ThrowIfNull(capsule);
        ArgumentNullException.ThrowIfNull(registeredJob);
        ManagementSchedulerRunCapsule captured = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(
            ManagementSchedulerWire.EncodeResponse(capsule))
            ?? throw new ArgumentException("Supply a complete captured Scheduler occurrence.", nameof(capsule));
        if (!Enum.IsDefined(role) || captured.Job != registeredJob || registeredJob.Kind != "job"
            || registeredJob.OwnerApplication != EnvironmentOptions.ApplicationName
            || captured.ExecutionIdentity.Application != EnvironmentOptions.ApplicationName
            || captured.ExecutionIdentity.Environment != EnvironmentOptions.EnvironmentName)
        {
            throw new ArgumentException("Select the exact captured Job owned by this actual application and environment.", nameof(registeredJob));
        }
        if ((role == JobAttemptRole.Continuation) != (checkpoint is not null)
            || checkpoint is not null && (captured.CheckpointContract is null || checkpoint.Contract != captured.CheckpointContract
                || checkpoint.RunId != captured.RunId || checkpoint.OriginalOperation != captured.OriginalOperation))
        {
            throw new ArgumentException("Continuation requires the exact captured application checkpoint and original run/operation agreement.", nameof(checkpoint));
        }
        if (!MessageWire.TryDecode(Encoding.UTF8.GetBytes(captured.InputEnvelopeJson), out EncodedMessage? input, out _)
            || input is null || input.Envelope.Kind != MessageKind.Command || input.Envelope.Operation != captured.OriginalOperation)
        {
            throw new ArgumentException("Preserve the captured original Command and operation.", nameof(capsule));
        }
        string selectedRegistration;
        lock (sessionGate)
        {
            selectedRegistration = registrationId ?? throw new InvalidOperationException("The current native worker registration has not been confirmed.");
        }
        var entry = new ManagementSchedulerJobAttemptEntry(this, client, captured, selectedRegistration,
            applicationVersion, sourceRevision, role, clock, checkpoint);
        return new(registeredJob.ExecutionScope, registeredJob.DefinitionId, captured.ResourceId, captured.RunId,
            captured.OriginalOperation, long.Parse(captured.TaskRevision, NumberStyles.None, CultureInfo.InvariantCulture),
            captured.ExecutionSettings.ToRuntime(), input, SourceId, captured.RunId,
            captured.ScheduledAtUtc is null ? null : DateTimeOffset.ParseExact(captured.ScheduledAtUtc,
                "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal))
        {
            AttemptEntry = entry
        };
    }

    /// <summary>Gets this run's original bounded attempt/report handle for explicit same-key recovery after uncertainty.</summary>
    public ManagementSchedulerJobAttemptEntry GetAttempt(AdmittedJobRun run)
        => run?.AttemptEntry is ManagementSchedulerJobAttemptEntry entry && entry.BelongsTo(this, run)
            ? entry : throw new ArgumentException("Use a run created by this exact selected source.", nameof(run));

    /// <inheritdoc />
    public ValueTask<JobAdmissionValidation> ValidateAsync(AdmittedJobRun run, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool exact = run?.AttemptEntry is ManagementSchedulerJobAttemptEntry entry && entry.BelongsTo(this, run);
        return ValueTask.FromResult(new JobAdmissionValidation(exact, exact ? null : "management.scheduler.occurrence_mismatch"));
    }
}
