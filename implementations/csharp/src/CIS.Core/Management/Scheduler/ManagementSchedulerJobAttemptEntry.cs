using System.Globalization;
using System.Text;
using CIS.Jobs;
using CIS.Management.Wire;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Management;

/// <summary>One immutable native Scheduler occurrence and its original attempt/report identities; no background worker or retry owner.</summary>
public sealed partial class ManagementSchedulerJobAttemptEntry : IJobAttemptEntry, IJobAttemptObservation
{
    private readonly ManagementSchedulerJobRunSource source;
    private readonly IManagementSchedulerWorkerClient client;
    private readonly ManagementSchedulerRunCapsule capsule;
    private readonly string registrationId;
    private readonly string applicationVersion;
    private readonly string? sourceRevision;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim reporting = new(1, 1);
    private int attempted;
    private int entered;
    private bool enteredConfirmed;
    private bool settledConfirmed;
    private bool noEntrySettlementConfirmed;
    private ManagementSchedulerAttemptReport? enteredReport;
    private ManagementSchedulerAttemptReport? settlementReport;
    private int admissionDisposition = -1;
    private readonly ManagementSchedulerCheckpointReference? checkpoint;
    private int outcomeSelected;
    private int progressSelected;
    private int deliverySelected;
    private JobExecutionContext? execution;

    internal ManagementSchedulerJobAttemptEntry(ManagementSchedulerJobRunSource source,
        IManagementSchedulerWorkerClient client, ManagementSchedulerRunCapsule capsule, string registrationId,
        string applicationVersion, string? sourceRevision, JobAttemptRole role, TimeProvider clock,
        ManagementSchedulerCheckpointReference? checkpoint = null)
    {
        this.source = source;
        this.client = client;
        this.capsule = capsule;
        this.registrationId = registrationId;
        this.applicationVersion = applicationVersion;
        this.sourceRevision = sourceRevision;
        this.clock = clock;
        this.checkpoint = checkpoint;
        Role = role;
        AttemptId = Guid.NewGuid().ToString("D");
        BusinessSettings = new(capsule.JobSettings.Selection.SchemaVersion, capsule.JobSettings.PayloadJson, capsule.JobSettings.Sha256);
    }

    /// <summary>Gets the one original admission key, including after an unknown acknowledgement.</summary>
    public string AttemptId
    {
        get;
    }
    /// <summary>Gets the original registration captured for this handle, unaffected by later source rebinding.</summary>
    public string RegistrationId => registrationId;
    /// <inheritdoc />
    public JobAttemptRole Role
    {
        get;
    }
    /// <inheritdoc />
    public CIS.Messaging.MessageContract ExecutionContract => capsule.ExecutionContract;
    /// <inheritdoc />
    public CIS.Messaging.MessageContract? CheckpointContract => capsule.CheckpointContract;
    /// <inheritdoc />
    public CIS.Messaging.MessageContract? OriginalResultContract => capsule.OriginalResultContract;
    /// <inheritdoc />
    public JobCapturedBusinessSettings BusinessSettings
    {
        get;
    }
    /// <summary>Gets the exact retained entry report, or null before actual callback invocation.</summary>
    public ManagementSchedulerAttemptReport? EnteredReport => enteredReport;
    /// <summary>Gets the exact retained final report, or null before actual callback/scope settlement.</summary>
    public ManagementSchedulerAttemptReport? SettlementReport => settlementReport;
    /// <summary>Gets the original command after the native admission boundary has been attempted, including uncertainty.</summary>
    public ManagementSchedulerAttemptCommand? AdmissionCommand
    {
        get; private set;
    }

    /// <summary>Gets whether exact original reports still require confirmation; this is not permission to repeat business code.</summary>
    public bool HasUnconfirmedReports => enteredReport is not null && !Volatile.Read(ref enteredConfirmed)
        || settlementReport is not null && !Volatile.Read(ref settledConfirmed);
    /// <summary>Gets whether the original admission remains unresolved by its acknowledgement or an acknowledged original no-entry settlement.</summary>
    public bool HasUnconfirmedAdmission => Volatile.Read(ref admissionDisposition) == (int)JobAttemptAdmissionDisposition.Unknown
        && !Volatile.Read(ref noEntrySettlementConfirmed);

    internal bool BelongsTo(ManagementSchedulerJobRunSource expected, AdmittedJobRun run)
        => ReferenceEquals(source, expected) && ReferenceEquals(run.AttemptEntry, this)
            && run.SourceId == source.SourceId && run.AdmissionReference == capsule.RunId && run.OccurrenceId == capsule.RunId
            && run.ExecutionScope == capsule.Job.ExecutionScope && run.JobId == capsule.Job.DefinitionId
            && run.ResourceId == capsule.ResourceId && run.Operation == capsule.OriginalOperation
            && run.AdmissionRevision.ToString(CultureInfo.InvariantCulture) == capsule.TaskRevision
            && ManagementSchedulerExecutionSettings.FromRuntime(run.Settings) == capsule.ExecutionSettings
            && Encoding.UTF8.GetString(run.Input.CopyBytes()) == capsule.InputEnvelopeJson;

    /// <inheritdoc />
    public async ValueTask<JobAttemptAdmission> AdmitAsync(JobAttemptEntryContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Interlocked.CompareExchange(ref attempted, 1, 0) != 0)
        {
            return new(JobAttemptAdmissionDisposition.Refused, reasonCode: "management.scheduler.attempt_already_used");
        }
        CallerContext? caller = context.Execution.Services.GetRequiredService<ICallerContextAccessor>().Current;
        if (!BelongsTo(source, context.Run) || caller?.ActorKind != SecurityActorKind.Application
            || caller.Application != capsule.ExecutionIdentity.Application || caller.Environment != capsule.ExecutionIdentity.Environment
            || caller.Subject.Issuer != capsule.ExecutionIdentity.Issuer || caller.Subject.Identifier != capsule.ExecutionIdentity.Subject
            || context.Execution.Lease.State != CIS.Coordination.CoordinationLeaseState.Owned)
        {
            return new(JobAttemptAdmissionDisposition.Refused, reasonCode: "management.scheduler.native_worker_mismatch");
        }
        JobWorkerBuildIdentity actual = JobWorkerBuildIdentity.Capture(applicationVersion, context.HandlerType, sourceRevision);
        var build = new ManagementWorkerBuildReference(actual.ApplicationVersion, actual.BuildId, actual.HandlerId, actual.SourceRevision);
        var command = new ManagementSchedulerAttemptCommand(1, AttemptId, registrationId, Role switch
        {
            JobAttemptRole.Execution => "execution",
            JobAttemptRole.Recovery => "recovery",
            _ => "continuation"
        }, ExecutionContract, build, context.Execution.Lease.Grant.Generation.ToString(CultureInfo.InvariantCulture),
            context.Execution.Lease.Grant.Acquisition.AcquisitionId.ToString("D"))
        {
            Checkpoint = checkpoint
        };
        AdmissionCommand = command;
        Volatile.Write(ref admissionDisposition, (int)JobAttemptAdmissionDisposition.Unknown);
        ManagementSchedulerCallResult<ManagementSchedulerAttemptAdmission> result;
        try
        {
            result = await client.AdmitAttemptAsync(capsule.ApplicationId, capsule.RunId, command,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsOrdinary(error))
        {
            // A thrown transport/cancellation path may follow the actual remote commit.
            // Preserve its original key and grant no callback entry.
            return new(JobAttemptAdmissionDisposition.Unknown, reasonCode: "management.scheduler.admission_unknown");
        }
        if (!result.Exchange.Success || result.Exchange.Value is not { } value)
        {
            bool refused = result.Exchange.Context.HttpStatusCode is 400 or 401 or 403 or 404 or 409 or 413;
            if (refused)
            {
                Volatile.Write(ref admissionDisposition, (int)JobAttemptAdmissionDisposition.Refused);
            }
            return new(refused ? JobAttemptAdmissionDisposition.Refused : JobAttemptAdmissionDisposition.Unknown,
                reasonCode: refused ? "management.scheduler.admission_refused" : "management.scheduler.admission_unknown");
        }
        if (value.Disposition is "refused" or "deferred")
        {
            Volatile.Write(ref admissionDisposition, (int)JobAttemptAdmissionDisposition.Refused);
            return new(JobAttemptAdmissionDisposition.Refused, reasonCode: value.ReasonCode);
        }
        if (value.Disposition != "admitted" || value.Attempt is not { } accepted
            || accepted.AttemptId != AttemptId || accepted.RunId != capsule.RunId || accepted.Build != build
            || accepted.RegistrationId != registrationId || accepted.Executor != capsule.ExecutionIdentity
            || accepted.Role != command.Role || accepted.AcquisitionId != command.AcquisitionId
            || accepted.AdmissionKind != "execution" || accepted.State != "admitted" || accepted.Sequence != "1"
            || accepted.EnteredAtUtc is not null || accepted.SettledAtUtc is not null || accepted.CallbackEntered is not null
            || !ManagementWire.IsOrderedInteger(accepted.Number)
            || !long.TryParse(accepted.Number, NumberStyles.None, CultureInfo.InvariantCulture, out long number)
            || number > ManagementSchedulerLimits.MaximumOrdinaryAttemptAdmissions)
        {
            return new(JobAttemptAdmissionDisposition.Unknown, reasonCode: "management.scheduler.admission_unconfirmed");
        }
        Volatile.Write(ref admissionDisposition, (int)JobAttemptAdmissionDisposition.Admitted);
        execution = context.Execution;
        return new(JobAttemptAdmissionDisposition.Admitted, this);
    }

    /// <inheritdoc />
    public async ValueTask EnteredAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref entered, 1) != 0)
        {
            throw new InvalidOperationException("Observe actual entry once for the original attempt.");
        }
        enteredReport = new(1, "2", EntryTimestamp(), "entered");
        await FlushReportsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask SettledAsync(ScheduledJobResult result, bool callbackEntered, bool scopeCleanupSucceeded,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (settlementReport is not null || callbackEntered != (Volatile.Read(ref entered) != 0))
        {
            throw new InvalidOperationException("Preserve the original actual entry and final settlement facts.");
        }
        string completion = !callbackEntered ? "notCommitted" : result.Completion?.Outcome switch
        {
            TransactionOutcome.Committed => "committed",
            TransactionOutcome.NotCommitted => "notCommitted",
            _ => "unknown"
        };
        string outcome = result.Outcome switch
        {
            ScheduledJobOutcome.Completed or ScheduledJobOutcome.PreviouslyCompleted => "succeeded",
            ScheduledJobOutcome.Cancelled => "cancelled",
            ScheduledJobOutcome.Busy => "busy",
            ScheduledJobOutcome.Deferred => "deferred",
            _ => "failed"
        };
        settlementReport = new(1, Volatile.Read(ref deliverySelected) == 0 ? "3" : "4", Timestamp(), "settled", outcome, completion, true, scopeCleanupSucceeded)
        {
            CallbackEntered = callbackEntered
        };
        await FlushReportsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Explicitly retries retained original reports in order; it creates no new key and never invokes business code.</summary>
    public async ValueTask FlushReportsAsync(CancellationToken cancellationToken = default)
    {
        await reporting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!enteredConfirmed && enteredReport is { } entry)
            {
                await ReportAsync(entry, cancellationToken).ConfigureAwait(false);
                enteredConfirmed = true;
            }
            if (!settledConfirmed && settlementReport is { } settlement)
            {
                await ReportAsync(settlement, cancellationToken).ConfigureAwait(false);
                settledConfirmed = true;
                if (settlement is { CallbackEntered: false, CallbackSettled: true, BusinessCompletion: "notCommitted" })
                {
                    // This acknowledges the retained original attempt's completed
                    // no-entry responsibility. It grants no callback permission and
                    // leaves the one-shot admission guard and command untouched.
                    Volatile.Write(ref noEntrySettlementConfirmed, true);
                }
            }
        }
        finally
        {
            reporting.Release();
        }
    }

    private async Task ReportAsync(ManagementSchedulerAttemptReport report, CancellationToken token)
    {
        ManagementSchedulerCallResult<ManagementReportReceipt> result = await client.ReportAttemptAsync(capsule.ApplicationId,
            capsule.RunId, AttemptId, report, cancellationToken: token).ConfigureAwait(false);
        if (!result.Exchange.Success || result.Exchange.Value is not { } receipt || receipt.RegistrationId != registrationId
            || receipt.Stream != "scheduler-attempt" || receipt.SubmittedSequence != report.Sequence
            || receipt.Disposition is not ("accepted" or "replayed")
            || !ManagementWire.IsOrderedInteger(receipt.AcceptedSequence)
            || !long.TryParse(receipt.AcceptedSequence, NumberStyles.None, CultureInfo.InvariantCulture, out long accepted)
            || accepted != long.Parse(report.Sequence, CultureInfo.InvariantCulture)
                && !(accepted > long.Parse(report.Sequence, CultureInfo.InvariantCulture)
                    && (report.Phase == "settled" && report.BusinessCompletion == "committed"
                        && report.BusinessOutcome is "succeeded" or "failed" or "cancelled"
                        || report.Phase == "entered" && report.Sequence == "2"
                        || report.Phase == "settled" && report.Sequence == "4" && report.CallbackSettled == true
                            && report.BusinessCompletion == "unknown")))
        {
            throw new InvalidOperationException("The original Scheduler report remains unconfirmed; retain its exact attempt and report.");
        }
    }

    private string Timestamp() => clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private string EntryTimestamp() => execution?.CallbackEnteredAtUtc is { } actual
        ? actual.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture)
        : throw new InvalidOperationException("The actual Jobs callback has not been invoked.");

    private static bool IsOrdinary(Exception error) => error is not OutOfMemoryException
        and not StackOverflowException and not AccessViolationException;
}
