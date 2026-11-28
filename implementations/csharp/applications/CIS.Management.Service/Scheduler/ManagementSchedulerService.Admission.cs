using System.Data.Common;
using CIS.Audit;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Messaging;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Security;

namespace CIS.Management.Service.Scheduler;

public sealed record ManagementSchedulerEventResponse(int Status, string? Code = null,
    ManagementSchedulerEventReceipt? Receipt = null);

internal sealed partial class ManagementSchedulerService
{
    internal async Task<ManagementSchedulerEventResponse> SubmitEventAsync(string applicationId, string triggerId,
        ManagementSchedulerEventCommand command, CancellationToken token)
    {
        ManagementSchedulerOptions selected = options.Scheduler ?? throw new InvalidOperationException("Scheduler is not selected.");
        if (!await Allowed(SchedulerAuthority.EventSubmit, SchedulerAuthority.TriggerResource,
            SchedulerAuthority.Resource(applicationId, triggerId), token))
        {
            return new(404, "management.scheduler.not_found");
        }
        CallerContext? producer = callers.Current;
        if (producer?.ActorKind != SecurityActorKind.Application)
        {
            return new(404, "management.scheduler.not_found");
        }
        ManagementStoreResult<ManagementApplication> source = await store.ReadApplicationAsync(applicationId, token);
        if (!source.IsKnownCommitted || source.Value is null)
        {
            return source.Code is "management.not_found" or "management.application.not_found"
                ? new(404, "management.scheduler.not_found") : new(503, source.Code ?? "management.scheduler.unavailable");
        }
        if (producer.Application != source.Value.Application || producer.Environment != source.Value.Environment)
        {
            return new(404, "management.scheduler.not_found");
        }
        ILocalTransaction owner;
        try
        {
            owner = await transactions.BeginAsync("management", token);
        }
        catch (DbException)
        {
            authority.MarkUnavailable();
            return new(503, "management.scheduler.unavailable");
        }
        await using (owner)
        {
            try
            {
                SchedulerAdmissionEffect effect = await store.AdmitSchedulerEventAsync(owner.Context,
                    new(applicationId, triggerId, command, Actor()), selected,
                    (capsules, next) => EventSelectionAllowed(applicationId, triggerId, capsules, next),
                    async (capsules, next) =>
                    {
                        MessageStageReceipt record = await StageEventAudit(owner.Context, applicationId, triggerId, command.EventId, next);
                        return await StageWorkIntent(owner.Context, record, capsules.Count != 0, next);
                    }, token);
                if (effect.Receipt is null)
                {
                    await owner.RollbackAsync();
                    return new(effect.RejectionCode == "management.scheduler.not_found" ? 404 : 409, effect.RejectionCode);
                }
                TransactionCompletion completion = effect.Replayed ? await owner.RollbackAsync() : await owner.CommitAsync(token);
                if (completion.CleanupErrors.Count != 0 || !effect.Replayed && completion.Outcome != TransactionOutcome.Committed)
                {
                    authority.MarkUnavailable();
                }
                if (!effect.Replayed && completion.Outcome != TransactionOutcome.Committed)
                {
                    return new(503, completion.Outcome == TransactionOutcome.Unknown
                        ? "management.scheduler.operation_unknown" : "management.scheduler.not_committed");
                }
                if (!await Allowed(SchedulerAuthority.EventSubmit, SchedulerAuthority.TriggerResource,
                    SchedulerAuthority.Resource(applicationId, triggerId), token))
                {
                    return new(404, "management.scheduler.not_found");
                }
                return new(200, Receipt: await ProjectReceipt(effect, token));
            }
            catch (SchedulerAuditException)
            {
                await owner.RollbackAsync();
                return new(503, "management.scheduler.delivery_unavailable");
            }
            catch (DbException)
            {
                authority.MarkUnavailable();
                await owner.RollbackAsync();
                return new(503, "management.scheduler.unavailable");
            }
            catch (ManagementBackendException error)
            {
                await owner.RollbackAsync();
                return new(503, error.Code);
            }
        }
    }

    internal async Task<ManagementSchedulerEventResponse> ReadReceiptAsync(string applicationId, string triggerId,
        string eventId, CancellationToken token)
    {
        if (!await Allowed(SchedulerAuthority.ReceiptRead, SchedulerAuthority.TriggerResource,
            SchedulerAuthority.Resource(applicationId, triggerId), token))
        {
            return new(404, "management.scheduler.not_found");
        }
        try
        {
            await using ILocalTransaction owner = await transactions.BeginAsync("management", token);
            SchedulerAdmissionEffect effect = await store.ReadSchedulerEventReceiptAsync(owner.Context, applicationId, triggerId,
                eventId, options.Scheduler!, token);
            TransactionCompletion completion = await owner.RollbackAsync();
            if (completion.CleanupErrors.Count != 0)
            {
                authority.MarkUnavailable();
            }
            if (!await Allowed(SchedulerAuthority.ReceiptRead, SchedulerAuthority.TriggerResource,
                SchedulerAuthority.Resource(applicationId, triggerId), token))
            {
                return new(404, "management.scheduler.not_found");
            }
            return effect.Receipt is null ? new(404, "management.scheduler.not_found")
                : new(200, Receipt: await ProjectReceipt(effect, token));
        }
        catch (DbException)
        {
            authority.MarkUnavailable();
            return new(503, "management.scheduler.unavailable");
        }
        catch (ManagementBackendException error)
        {
            return new(503, error.Code);
        }
    }

    private async Task<bool> EventSelectionAllowed(string applicationId, string triggerId,
        IReadOnlyList<ManagementSchedulerRunCapsule> capsules, CancellationToken token)
    {
        if (capsules.Any(capsule => capsule.Trigger.ApplicationId != applicationId || capsule.Trigger.TriggerId != triggerId))
        {
            throw new ManagementSchemaException("The admitted selection must retain its exact native source.");
        }
        return await Allowed(SchedulerAuthority.EventSubmit, SchedulerAuthority.TriggerResource,
            SchedulerAuthority.Resource(applicationId, triggerId), token);
    }

    private async Task<bool> ManualSelectionAllowed(ManagementSchedulerOperationInput input,
        IReadOnlyList<ManagementSchedulerRunCapsule> capsules, CancellationToken token)
        => capsules.Count == 1 && capsules[0].ApplicationId == input.ApplicationId && capsules[0].TaskId == input.ObjectId
            && await Allowed(SchedulerAuthority.ManualRun, SchedulerAuthority.TaskResource,
                SchedulerAuthority.Resource(input.ApplicationId, input.ObjectId), token);

    private static SchedulerEffect ManualEffect(ManagementSchedulerOperationInput input,
        IReadOnlyList<ManagementSchedulerRunCapsule> capsules, string acceptedAt)
        => ManualEffect(input, capsules.Select(capsule => new SchedulerReceiptTarget(capsule.RunId, capsule.ApplicationId,
            capsule.TaskId)).ToArray(), acceptedAt);

    private static SchedulerEffect ManualEffect(ManagementSchedulerOperationInput input,
        IReadOnlyList<SchedulerReceiptTarget> targets, string acceptedAt)
    {
        if (targets.Count != 1 || targets[0].ApplicationId != input.ApplicationId || targets[0].TaskId != input.ObjectId)
        {
            throw new ManagementSchemaException("A manual admission must retain exactly its requested task.");
        }
        return new(new(1, "manualRunAdmitted", "applied", "management.scheduler.manual_admitted", acceptedAt,
            input.ApplicationId, input.ObjectId, ETag: input.IfMatch, RunId: targets[0].RunId), PreviousETag: input.IfMatch);
    }

    private async Task<ManagementSchedulerEventReceipt> ProjectReceipt(SchedulerAdmissionEffect effect, CancellationToken token)
    {
        ManagementSchedulerEventReceipt receipt = effect.Receipt!;
        if (receipt.RunIds is null || receipt.RunCount != effect.AuthorityTargets.Count
            || receipt.RunIds.Count != effect.AuthorityTargets.Count
            || receipt.RunIds.Where((runId, index) => runId != effect.AuthorityTargets[index].RunId).Any())
        {
            throw new ManagementSchemaException("The protected receipt must retain its complete exact target authority.");
        }
        bool all = await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.TriggerResource,
            SchedulerAuthority.Resource(receipt.ApplicationId, receipt.TriggerId), token);
        foreach (SchedulerReceiptTarget target in effect.AuthorityTargets)
        {
            all &= await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.TaskResource,
                SchedulerAuthority.Resource(target.ApplicationId, target.TaskId), token);
        }
        return all ? receipt : new(receipt.ApplicationId, receipt.TriggerId, receipt.EventId, receipt.Disposition, receipt.AcceptedAtUtc);
    }

    private async Task<ManagementSchedulerOperationResult> ProjectDecision(ManagementSchedulerOperationResult result, CancellationToken token)
    {
        if (result.Result is { RunId: not null } decision && !await Allowed(SchedulerAuthority.RunRead,
            decision.Kind == "cancellationRequested" ? SchedulerAuthority.RunResource : SchedulerAuthority.TaskResource,
            SchedulerAuthority.Resource(decision.ApplicationId, decision.ObjectId), token))
        {
            return result with
            {
                Result = decision with
                {
                    RunId = null,
                    AttemptId = null
                }
            };
        }
        return result;
    }

    private async Task<MessageStageReceipt> StageEventAudit(ILocalTransactionContext context, string applicationId,
        string triggerId, string eventId, CancellationToken token)
    {
        try
        {
            CapturedAuditRecord record = capture.Capture(ManagementSchedulerAudit.EventDefinition,
                new(applicationId, triggerId, "trigger", "event", "Authenticated source event admission", "management.scheduler.event_accepted",
                    null, null, null), new(AuditOutcome.Succeeded,
                    target: new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                        SchedulerAuthority.TriggerResource, SchedulerAuthority.Resource(applicationId, triggerId)), domainEventId: eventId), token);
            AuditStageResult result = await audit.StageAsync(context, record, token);
            if (result.Disposition == AuditStageDisposition.Staged && result.Receipt is { } receipt)
            {
                return receipt;
            }
        }
        catch (AuditCaptureException)
        {
            context.MarkRollbackOnly("management.scheduler.audit_unavailable");
            throw new SchedulerAuditException();
        }
        context.MarkRollbackOnly("management.scheduler.audit_unavailable");
        throw new SchedulerAuditException();
    }

    private async Task<long> StageWorkIntent(ILocalTransactionContext context, MessageStageReceipt auditReceipt,
        bool hasPendingWork, CancellationToken token)
    {
        var receipts = new List<MessageStageReceipt> { auditReceipt };
        if (hasPendingWork)
        {
            if (outbox is null)
            {
                context.MarkRollbackOnly("management.scheduler.delivery_unavailable");
                throw new SchedulerAuditException();
            }
            MessageStageResult staged = await outbox.PublishAsync(context, ManagementSchedulerWorkNotifications.RouteAlias,
                new ManagementSchedulerWorkNotification(), cancellationToken: token);
            if (staged.Disposition != MessageStageDisposition.Staged || staged.Receipt is null)
            {
                context.MarkRollbackOnly("management.scheduler.delivery_unavailable");
                throw new SchedulerAuditException();
            }
            receipts.Add(staged.Receipt);
        }
        long bytes = 0;
        foreach (MessageStageReceipt receipt in receipts)
        {
            bytes = checked(bytes + await context.UseAdoNetAsync(async (connection, transaction, next) =>
            {
                await using DbCommand command = ManagementSql.Command(connection, transaction,
                    $"SELECT octet_length(envelope) FROM {ManagementSql.Table(options.MessagingSchema, "outbox")} WHERE record_id=@id AND application=@app AND environment=@environment",
                    ("id", receipt.RecordId), ("app", EnvironmentOptions.ApplicationName), ("environment", EnvironmentOptions.EnvironmentName));
                object? length = await command.ExecuteScalarAsync(next);
                if (length is not int value || value < 1)
                {
                    context.MarkRollbackOnly("management.scheduler.delivery_unavailable");
                    throw new SchedulerAuditException();
                }
                return (long)value;
            }, token));
        }
        return bytes;
    }
}
