using System.Security.Cryptography;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Management;
using CIS.Messaging;
using CIS.Operations;
using CIS.Transactions;

namespace CIS.Examples.CountryData.Coordination;

/// <summary>Application-owned finite prefix/final work; both use the original guarded transaction and captured business settings.</summary>
public interface ICustomerDormancySchedulerWork : ICustomerDormancyWork
{
    Task<(string Cursor, int ChangedCustomers)> ApplyPrefixAsync(ILocalTransactionContext context, CustomerDormancyInput input,
        CustomerDormancySettings settings, CancellationToken token);
    Task<CustomerDormancyResult> CompleteAsync(ILocalTransactionContext context, CustomerDormancyInput input,
        CustomerDormancySettings settings, CustomerDormancyCheckpoint? checkpoint, CancellationToken token);
}

public sealed partial class CustomerDormancyJob
{
    private async Task<ScheduledJobResult> ExecuteSelectedAsync(JobExecutionContext context, CustomerDormancyInput input,
        ManagementSchedulerJobAttemptEntry entry, CancellationToken token)
    {
        if (work is not ICustomerDormancySchedulerWork selectedWork)
        {
            return new(ScheduledJobOutcome.Unsupported, "customer.captured_work_missing");
        }
        CustomerDormancySettings settings = context.CapturedSettings<CustomerDormancySettings>();
        CustomerDormancySettings.Validate(settings);
        AdmittedJobRun run = context.AdmittedRun!;
        MessageOperationReference original = run.Operation;
        IMessageOutbox outbox = context.Services.GetRequiredService<IMessageOutbox>();
        CustomerDormancyCheckpoint? checkpoint = null;
        if (entry.Role == JobAttemptRole.Continuation)
        {
            OperationLookup<CustomerDormancyCheckpoint> found = await operations.GetResultAsync<CustomerDormancyCheckpoint>(
                new(CountryScheduler.CheckpointOperation, original.RequestedScope, original.Key), token);
            checkpoint = found.Disposition == OperationLookupDisposition.Found ? found.Decision?.Value : null;
            ManagementSchedulerCheckpointReference? admitted = entry.AdmissionCommand?.Checkpoint;
            if (checkpoint is null || checkpoint.RunId != run.OccurrenceId || checkpoint.OriginalKey != original.Key
                || checkpoint.PartitionId != input.PartitionId || checkpoint.InactiveBefore != input.InactiveBefore
                || admitted is null || admitted.RunId != checkpoint.RunId || admitted.OriginalOperation != original
                || admitted.Contract != CountryScheduler.CheckpointContract || admitted.OriginalAttemptId != checkpoint.OriginalAttemptId
                || admitted.Boundary != checkpoint.Cursor || admitted.Sha256 != Convert.ToHexStringLower(SHA256.HashData(
                    new CountryDormancyOperations.CheckpointCodec().Encode(checkpoint))))
            {
                return new(ScheduledJobOutcome.Indeterminate, "customer.checkpoint_unconfirmed");
            }
        }
        if (settings.CheckpointBeforeCompletion && entry.Role == JobAttemptRole.Execution)
        {
            await using ILocalTransaction prefix = await transactions.BeginAsync(CountryMaintenanceJobs.Database, token);
            OperationExecution<CustomerDormancyCheckpoint> captured = await operations.ExecuteAsync<CustomerDormancyInput, CustomerDormancyCheckpoint>(
                prefix.Context, new(CountryScheduler.CheckpointOperation, original.RequestedScope, original.Key, input), async (same, owned, cancellation) =>
                {
                    (await guard.ValidateAsync(same, context.Lease.Grant, cancellation)).ThrowIfRejected();
                    (string cursor, int changed) = await selectedWork.ApplyPrefixAsync(same, owned, settings, cancellation);
                    var receipt = new CustomerDormancyCheckpoint(run.OccurrenceId, entry.AttemptId, original.Key,
                        owned.PartitionId, owned.InactiveBefore, cursor, changed);
                    _ = new CountryDormancyOperations.CheckpointCodec().Encode(receipt);
                    MessageStageResult progress = await entry.StageProgressAsync(context, same, outbox, CountryScheduler.OutcomeRoute,
                        new(changed.ToString(System.Globalization.CultureInfo.InvariantCulture), null), cancellationToken: cancellation);
                    if (progress.Disposition != MessageStageDisposition.Staged)
                    {
                        throw new InvalidOperationException("The guarded prefix requires its actual durable progress intent.");
                    }
                    return OperationDecision<CustomerDormancyCheckpoint>.Succeed(receipt);
                }, token);
            if (captured.Disposition == OperationExecutionDisposition.Prepared)
            {
                _ = await prefix.CommitAsync(token);
            }
            else
            {
                await prefix.RollbackAsync();
            }
            // This transaction committed only a prefix. Never attach its completion as
            // the original business completion or let an ordinary rescan resume it.
            return new(ScheduledJobOutcome.Indeterminate, "customer.checkpoint_requires_explicit_continuation");
        }
        await using ILocalTransaction transaction = await transactions.BeginAsync(CountryMaintenanceJobs.Database, token);
        OperationExecution<CustomerDormancyResult> execution = await operations.ExecuteAsync<CustomerDormancyInput, CustomerDormancyResult>(
            transaction.Context, new(original.OperationName, original.RequestedScope, original.Key, input), async (same, owned, cancellation) =>
            {
                (await guard.ValidateAsync(same, context.Lease.Grant, cancellation)).ThrowIfRejected();
                CustomerDormancyResult result = await selectedWork.CompleteAsync(same, owned, settings, checkpoint, cancellation);
                MessageStageResult staged = await entry.StageOutcomeAsync(context, same, outbox, CountryScheduler.OutcomeRoute, "succeeded", cancellation);
                if (staged.Disposition != MessageStageDisposition.Staged)
                {
                    throw new InvalidOperationException("The original business effect requires its actual durable outcome intent.");
                }
                return OperationDecision<CustomerDormancyResult>.Succeed(result);
            }, token);
        if (execution.Disposition == OperationExecutionDisposition.Replayed)
        {
            await transaction.RollbackAsync();
            return new(ScheduledJobOutcome.PreviouslyCompleted);
        }
        if (execution.Disposition != OperationExecutionDisposition.Prepared)
        {
            return new(ScheduledJobOutcome.Indeterminate, "customer.original_not_prepared", await transaction.RollbackAsync());
        }
        TransactionCompletion completion = await transaction.CommitAsync(token);
        return completion.Outcome == TransactionOutcome.Committed ? new(ScheduledJobOutcome.Completed, completion: completion)
            : new(ScheduledJobOutcome.Indeterminate, "customer.original_commit_unconfirmed", completion);
    }

    /// <summary>Explicit recovery from a fresh typed prefix lookup plus the real native original-attempt cleanup observation.</summary>
    /// <remarks>NotFound alone never authorizes continuation. Unknown/denied/expired reads, unsettled callbacks or an existing
    /// original business result refuse. The dispatcher still obtains a fresh independently authenticated scope and RM05 lease.</remarks>
    public async Task<AdmittedJobRun> CreateContinuationAsync(IManagementSchedulerClient client, ManagementSchedulerJobRunSource source,
        ManagementSchedulerRunCapsule capsule, CancellationToken token = default)
    {
        MessageOperationReference original = capsule.OriginalOperation;
        OperationLookup<CustomerDormancyResult> outcome = await operations.GetResultAsync<CustomerDormancyResult>(
            new(original.OperationName, original.RequestedScope, original.Key), token);
        if (outcome.Disposition != OperationLookupDisposition.NotFound)
        {
            throw new InvalidOperationException("Resolve the existing or uncertain original business result before continuation.");
        }
        OperationLookup<CustomerDormancyCheckpoint> found = await operations.GetResultAsync<CustomerDormancyCheckpoint>(
            new(CountryScheduler.CheckpointOperation, original.RequestedScope, original.Key), token);
        CustomerDormancyCheckpoint checkpoint = found.Disposition == OperationLookupDisposition.Found && found.Decision?.Value is { } value
            ? value : throw new InvalidOperationException("A fresh authorized committed prefix result is required.");
        ManagementSchedulerCallResult<ManagementSchedulerRunDetail> read = await client.GetRunAsync(capsule.ApplicationId, capsule.RunId, cancellationToken: token);
        // The existing native client returns its terminal result only after owned
        // transport cleanup; cleanup faults cannot supply a successful value.
        ManagementSchedulerRunDetail detail = read.Exchange.Success && read.Exchange.Value is { } retained
            ? retained : throw new InvalidOperationException("A fresh successful native original-attempt read is required.");
        ManagementSchedulerAttempt attempt = detail.Attempts.SingleOrDefault(item => item.AttemptId == checkpoint.OriginalAttemptId)
            ?? throw new InvalidOperationException("The original checkpoint attempt must remain readable on this bounded detail page.");
        if (checkpoint.RunId != capsule.RunId || checkpoint.OriginalKey != original.Key || attempt.CallbackSettled != true
            || attempt.CleanupSucceeded != true || attempt.CallbackEntered != true || attempt.Role != "execution")
        {
            throw new InvalidOperationException("The exact original callback and scope must have actually settled before continuation.");
        }
        byte[] bytes = new CountryDormancyOperations.CheckpointCodec().Encode(checkpoint);
        return source.CreateContinuation(capsule, CountryScheduler.JobKey(capsule.Job.OwnerApplication),
            new(capsule.RunId, original, CountryScheduler.CheckpointContract, checkpoint.OriginalAttemptId,
                checkpoint.Cursor, Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }
}
