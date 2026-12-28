using CIS.Coordination;
using System.Globalization;
using CIS.Jobs;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Management;

public sealed partial class ManagementSchedulerJobAttemptEntry
{
    /// <summary>Gets the original staged business fact, without implying that the caller's transaction committed.</summary>
    public ManagementSchedulerOutcomeIntent? StagedOutcome
    {
        get; private set;
    }

    /// <summary>Gets the original finite checkpoint-progress intent, without implying transaction completion or global business success.</summary>
    public ManagementSchedulerOutcomeIntent? StagedProgress
    {
        get; private set;
    }

    /// <summary>Stages one original committed-business intent beside the application's protected effects and RM03 result.</summary>
    /// <remarks>Call inside the actual handler's existing original Operations participant after its ownership guard.
    /// The application retains completion ownership; rollback removes this outgoing intent as well.
    /// This records no physical callback or scope settlement and starts no publisher or retry owner.</remarks>
    public async Task<MessageStageResult> StageOutcomeAsync(JobExecutionContext execution, ILocalTransactionContext originalContext,
        IMessageOutbox outbox, string routeAlias, string businessOutcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ValidateDeliverySource(execution, originalContext);
        if (businessOutcome is not ("succeeded" or "failed" or "cancelled"))
        {
            originalContext.MarkRollbackOnly("management.scheduler.outcome_source_invalid");
            throw new InvalidOperationException("Stage only a known original business decision from its actual authorized admitted handler and protected transaction.");
        }
        if (Interlocked.CompareExchange(ref outcomeSelected, 1, 0) != 0)
        {
            originalContext.MarkRollbackOnly("management.scheduler.outcome_already_selected");
            throw new InvalidOperationException("Retain one original outcome intent for this admitted attempt.");
        }
        var intent = new ManagementSchedulerOutcomeIntent(capsule.ApplicationId, capsule.RunId, AttemptId, registrationId,
            capsule.ExecutionIdentity, new(1, "2", EntryTimestamp(), "entered"),
            new(1, "3", Timestamp(), "settled", businessOutcome, "committed", false));
        StagedOutcome = intent;
        return await StageIntent(originalContext, outbox, routeAlias, intent, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stages one bounded durable progress observation beside this finite callback's committed guarded checkpoint.</summary>
    /// <remarks>This retains actual entry even after process loss. It asserts no terminal business outcome or physical cleanup.
    /// Sequence five and above leaves two/three/four reserved for actual entry, original business and actual cleanup.
    /// Ordinary repeated/coalesced telemetry can continue using the existing reporting port.</remarks>
    public async Task<MessageStageResult> StageProgressAsync(JobExecutionContext execution, ILocalTransactionContext originalContext,
        IMessageOutbox outbox, string routeAlias, ManagementSchedulerProgress progress, string sequence = "5",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(progress);
        ValidateDeliverySource(execution, originalContext);
        if (!ManagementWire.IsOrderedInteger(sequence) || !long.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out long selected)
            || selected < 5 || Interlocked.CompareExchange(ref progressSelected, 1, 0) != 0)
        {
            originalContext.MarkRollbackOnly("management.scheduler.progress_invalid");
            throw new InvalidOperationException("Select one bounded checkpoint progress observation with an unreserved canonical sequence.");
        }
        var intent = new ManagementSchedulerOutcomeIntent(capsule.ApplicationId, capsule.RunId, AttemptId, registrationId,
            capsule.ExecutionIdentity, new(1, "2", EntryTimestamp(), "entered"), new(1, sequence, Timestamp(), "progress", Progress: progress));
        StagedProgress = intent;
        return await StageIntent(originalContext, outbox, routeAlias, intent, cancellationToken).ConfigureAwait(false);
    }

    private void ValidateDeliverySource(JobExecutionContext execution, ILocalTransactionContext originalContext)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(originalContext);
        CallerContext? caller = execution.Services.GetRequiredService<ICallerContextAccessor>().Current;
        if (execution.AdmittedRun is not { } run || !BelongsTo(source, run)
            || Volatile.Read(ref admissionDisposition) != (int)JobAttemptAdmissionDisposition.Admitted
            || !ReferenceEquals(this.execution, execution) || execution.CallbackEnteredAtUtc is null
            || originalContext.IsRollbackOnly || execution.Lease.State is not (CoordinationLeaseState.Owned or CoordinationLeaseState.Draining)
            || caller?.ActorKind != SecurityActorKind.Application || caller.Application != capsule.ExecutionIdentity.Application
            || caller.Environment != capsule.ExecutionIdentity.Environment || caller.Subject.Issuer != capsule.ExecutionIdentity.Issuer
            || caller.Subject.Identifier != capsule.ExecutionIdentity.Subject)
        {
            originalContext.MarkRollbackOnly("management.scheduler.delivery_source_invalid");
            throw new InvalidOperationException("Stage only from the actual authorized admitted callback and its protected original transaction.");
        }
    }

    private async Task<MessageStageResult> StageIntent(ILocalTransactionContext originalContext, IMessageOutbox outbox,
        string routeAlias, ManagementSchedulerOutcomeIntent intent, CancellationToken cancellationToken)
    {
        Volatile.Write(ref deliverySelected, 1);
        try
        {
            _ = new ManagementSchedulerOutcomeIntentCodec().Encode(intent);
            MessageStageResult staged = await outbox.PublishAsync(originalContext, routeAlias, intent, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (staged.Disposition != MessageStageDisposition.Staged)
            {
                originalContext.MarkRollbackOnly("management.scheduler.outcome_not_staged");
            }
            return staged;
        }
        catch
        {
            originalContext.MarkRollbackOnly("management.scheduler.outcome_staging_failed");
            throw;
        }
    }
}
