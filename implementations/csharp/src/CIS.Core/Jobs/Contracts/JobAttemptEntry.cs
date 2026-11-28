using CIS.Messaging;

namespace CIS.Jobs;

/// <summary>An explicitly selected durable start boundary for one trusted immutable occurrence.</summary>
/// <remarks>The source still validates the complete occurrence. This port grants neither native authority nor a lease.</remarks>
public interface IJobAttemptEntry
{
    /// <summary>Gets the exact requested execution, recovery or checkpoint continuation role.</summary>
    JobAttemptRole Role { get; }
    /// <summary>Gets the exact captured execution semantics, independent of current release labels.</summary>
    MessageContract ExecutionContract { get; }
    /// <summary>Gets the captured checkpoint agreement, or null when none was captured.</summary>
    MessageContract? CheckpointContract { get; }
    /// <summary>Gets the captured typed original result agreement, or null when none was captured.</summary>
    MessageContract? OriginalResultContract { get; }
    /// <summary>Gets detached captured business values, never a replacement live Configuration root.</summary>
    JobCapturedBusinessSettings? BusinessSettings { get; }
    /// <summary>Serializes the actual resolved worker's admission after native authorization and lease acquisition.</summary>
    ValueTask<JobAttemptAdmission> AdmitAsync(JobAttemptEntryContext context, CancellationToken cancellationToken = default);
}

/// <summary>An explicit callback role; terminal-only reconciliation never invokes a Jobs callback.</summary>
public enum JobAttemptRole
{
    /// <summary>A selected new business start.</summary>
    Execution,
    /// <summary>Application-owned original-result recovery under explicit binding compatibility.</summary>
    Recovery,
    /// <summary>A continuation with an exact captured checkpoint agreement.</summary>
    Continuation
}

/// <summary>Actual native execution-scope facts supplied to the selected durable admission adapter.</summary>
public sealed class JobAttemptEntryContext
{
    internal JobAttemptEntryContext(AdmittedJobRun run, JobExecutionContext execution, Type handlerType,
        JobExecutionContract bindingContract)
    {
        Run = run;
        Execution = execution;
        HandlerType = handlerType;
        BindingContract = bindingContract;
    }

    /// <summary>Gets the exact source-validated run and original operation.</summary>
    public AdmittedJobRun Run { get; }
    /// <summary>Gets the independently authorized scope, exact lease and captured settings.</summary>
    public JobExecutionContext Execution { get; }
    /// <summary>Gets the actual resolved callback object's runtime class; this is not registered-type attestation.</summary>
    public Type HandlerType { get; }
    /// <summary>Gets the exact immutable declarations owned by the selected registered binding.</summary>
    public JobExecutionContract BindingContract { get; }
}

/// <summary>A durable start decision; an unknown acknowledgement grants no callback entry.</summary>
public enum JobAttemptAdmissionDisposition
{
    /// <summary>The selected adapter established exact durable admission.</summary>
    Admitted,
    /// <summary>The selected adapter refused admission.</summary>
    Refused,
    /// <summary>The actual durable decision cannot currently be established.</summary>
    Unknown
}

/// <summary>One established admission and its independently owned observation handle.</summary>
public sealed class JobAttemptAdmission
{
    /// <summary>Preserves the three decisions without treating uncertainty as refusal or permission.</summary>
    public JobAttemptAdmission(JobAttemptAdmissionDisposition disposition, IJobAttemptObservation? observation = null,
        string? reasonCode = null)
    {
        if (!Enum.IsDefined(disposition) || (disposition == JobAttemptAdmissionDisposition.Admitted) != (observation is not null))
        {
            throw new ArgumentException("Only an established admission owns an observation handle.");
        }

        Disposition = disposition;
        Observation = observation;
        ReasonCode = reasonCode is null ? null : JobText.Text(reasonCode, 128, nameof(reasonCode));
    }

    /// <summary>Gets established admission, refusal or uncertainty.</summary>
    public JobAttemptAdmissionDisposition Disposition { get; }
    /// <summary>Gets an observation handle that remains valid after actual execution-scope disposal.</summary>
    public IJobAttemptObservation? Observation { get; }
    /// <summary>Gets an optional bounded safe diagnostic.</summary>
    public string? ReasonCode { get; }
}

/// <summary>Observes real callback entry and settlement; it cannot authorize or invoke business work.</summary>
/// <remarks>Implementations own immutable facts and borrowed lifetime-safe clients, never a disposed scoped provider.</remarks>
public interface IJobAttemptObservation
{
    /// <summary>Publishes entry only after the callback has actually been invoked; publication is not an entry prerequisite.</summary>
    ValueTask EnteredAsync(CancellationToken cancellationToken = default);
    /// <summary>Publishes actual callback and scope settlement, including an admitted attempt that never entered.</summary>
    ValueTask SettledAsync(ScheduledJobResult result, bool callbackEntered, bool scopeCleanupSucceeded,
        CancellationToken cancellationToken = default);
}
