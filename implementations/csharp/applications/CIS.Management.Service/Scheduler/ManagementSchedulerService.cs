using System.Data.Common;
using CIS.Audit;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Persistence;
using CIS.Operations;
using CIS.Security;
using CIS.Transactions;
using CIS.Messaging;

namespace CIS.Management.Service.Scheduler;

public sealed record ManagementSchedulerResponse(int Status, string? Code = null,
    ManagementOperationReference? Operation = null, ManagementSchedulerOperationResult? Result = null);

/// <summary>One original transaction owns the scheduler effect, durable result and required outgoing Audit.</summary>
internal sealed partial class ManagementSchedulerService(IDurableOperationService operations, ILocalTransactionFactory transactions,
    PostgreSqlManagementStore store, ICallerContextAccessor callers, ICapabilityAuthorizer authorizer, ManagementSchedulerTarget target,
    IAuditCapture capture, IAuditWriter audit, PostgreSqlManagementAuthority authority, ManagementServiceOptions options, IMessageOutbox? outbox = null)
{
    internal async Task<ManagementSchedulerResponse> WriteAsync(ManagementApplication application, string key,
        ManagementSchedulerOperationInput input, bool trigger, CancellationToken token, bool run = false)
    {
        ManagementSchedulerOptions selected = options.Scheduler ?? throw new InvalidOperationException("Scheduler is not selected.");
        if (application.ApplicationId != input.ApplicationId)
        {
            throw new ArgumentException("Resolve the actual scheduler application.", nameof(application));
        }
        ManagementOperationReference reference = Bind(application, input.ObjectId, key, trigger, input.Kind == "manual", run: run);
        ILocalTransaction owner;
        try
        {
            owner = await transactions.BeginAsync("management", token);
        }
        catch (DbException)
        {
            authority.MarkUnavailable();
            return new(503, "management.scheduler.unavailable", reference);
        }
        await using (owner)
        {
            try
            {
                _ = await authority.ReadAsync(owner.Context, true, token);
                OperationExecution<ManagementSchedulerDecision> execution = await operations.ExecuteAsync<ManagementSchedulerOperationInput, ManagementSchedulerDecision>(
                    owner.Context, new(reference.Name, reference.Scope, reference.Key, input), async (context, owned, cancellation) =>
                    {
                        SchedulerEffect effect;
                        bool stagedAdmission = false;
                        bool parent = owned.Kind != "create" || await Allowed(trigger ? SchedulerAuthority.TriggerWrite : SchedulerAuthority.TaskWrite,
                            "management.application", application.ApplicationId, cancellation);
                        if (run)
                        {
                            effect = await store.CancelSchedulerPendingRunAsync(context, owned.ApplicationId, owned.ObjectId, selected, cancellation);
                            AuthorizationDecision current = await authorizer.AuthorizeAsync(
                                new[] { SchedulerAuthority.RunCancel, SchedulerAuthority.OperationsRead },
                                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                                    SchedulerAuthority.RunResource, SchedulerAuthority.Resource(owned.ApplicationId, owned.ObjectId)), cancellation);
                            if (!current.IsAllowed)
                            {
                                context.MarkRollbackOnly("management.scheduler.authorization_denied");
                                throw new SchedulerAuthorizationException();
                            }
                        }
                        else if (owned.Manual is { } manual)
                        {
                            SchedulerAdmissionEffect admitted = await store.RunSchedulerTaskNowAsync(context,
                                new(owned.ApplicationId, owned.ObjectId, owned.IfMatch, manual, Actor()), selected,
                                (capsules, next) => ManualSelectionAllowed(owned, capsules, next), async (capsules, next) =>
                                {
                                    SchedulerEffect proposed = ManualEffect(owned, capsules, capsules[0].EventReceivedAtUtc!);
                                    MessageStageReceipt auditReceipt = await StageAudit(context, reference, owned, false, proposed, next);
                                    return await StageWorkIntent(context, auditReceipt, capsules.Count != 0, next);
                                }, cancellation);
                            stagedAdmission = admitted.Receipt is not null;
                            effect = admitted.Receipt is { } receipt
                                ? ManualEffect(owned, admitted.AuthorityTargets, receipt.AcceptedAtUtc)
                                : SchedulerEffect.Reject(admitted.RejectionCode!);
                        }
                        else if (!parent || !await EffectAssociationsAllowed(context, application, owned, trigger, selected, cancellation))
                        {
                            effect = SchedulerEffect.Reject("management.scheduler.association_denied");
                        }
                        else
                        {
                            ManagementSchedulerActor actor = Actor();
                            effect = owned.State is { } state
                                ? trigger
                                    ? await store.ChangeSchedulerTriggerStateAsync(context, new(owned.ApplicationId, owned.ObjectId, owned.IfMatch, state), actor, selected, cancellation)
                                    : await store.ChangeSchedulerTaskStateAsync(context, new(owned.ApplicationId, owned.ObjectId, owned.IfMatch, state), actor, selected, cancellation)
                                : trigger
                                    ? await store.DecideSchedulerTriggerAsync(context, new(owned.ApplicationId, owned.IfMatch, owned.Kind == "create", owned.Trigger!), actor, selected, cancellation)
                                    : await store.DecideSchedulerTaskAsync(context, new(owned.ApplicationId, owned.IfMatch, owned.Kind == "create", owned.Task!), actor, selected, cancellation);
                        }
                        if (!await CurrentWriteAllowed(owned, trigger, run, cancellation))
                        {
                            context.MarkRollbackOnly("management.scheduler.authorization_denied");
                            throw new SchedulerAuthorizationException();
                        }
                        if (!stagedAdmission)
                        {
                            await StageAudit(context, reference, owned, trigger, effect, cancellation, run);
                        }
                        return effect.Decision is { } value ? OperationDecision<ManagementSchedulerDecision>.Succeed(value)
                            : OperationDecision<ManagementSchedulerDecision>.Reject(effect.RejectionCode!, "The original scheduler command was refused.");
                    }, token);
                if ((execution.Disposition is OperationExecutionDisposition.Prepared or OperationExecutionDisposition.Replayed)
                    && !await CurrentWriteAllowed(input, trigger, run, token))
                {
                    owner.Context.MarkRollbackOnly("management.scheduler.authorization_denied");
                    await owner.RollbackAsync();
                    return new(404, "management.scheduler.not_found");
                }
                if (execution.Disposition == OperationExecutionDisposition.Prepared)
                {
                    TransactionCompletion completion = await owner.CommitAsync(token);
                    if (completion.Outcome != TransactionOutcome.Committed || completion.CleanupErrors.Count != 0)
                    {
                        authority.MarkUnavailable();
                    }
                    ManagementSchedulerOperationResult result = await ProjectDecision(Map(reference, execution.Decision!, "prepared", Outcome(completion), completion), token);
                    return completion.Outcome == TransactionOutcome.Committed ? DecisionResponse(result)
                        : new(503, completion.Outcome == TransactionOutcome.Unknown ? "management.scheduler.operation_unknown"
                            : "management.scheduler.not_committed", reference, result);
                }
                TransactionCompletion attempt = await owner.RollbackAsync();
                if (attempt.CleanupErrors.Count != 0)
                {
                    authority.MarkUnavailable();
                }
                if (execution.Disposition == OperationExecutionDisposition.Replayed)
                {
                    return DecisionResponse(await ProjectDecision(Map(reference, execution.Decision!, "replayed", "committed", attempt), token));
                }
                return execution.Disposition switch
                {
                    OperationExecutionDisposition.Denied => new(404, "management.scheduler.not_found"),
                    OperationExecutionDisposition.KeyConflict => new(409, "management.scheduler.operation_conflict", reference),
                    OperationExecutionDisposition.ResultExpired => new(410, "management.scheduler.result_expired", reference),
                    OperationExecutionDisposition.Incompatible => new(409, "management.scheduler.incompatible", reference),
                    OperationExecutionDisposition.Contended => new(409, "management.scheduler.contended", reference),
                    OperationExecutionDisposition.RetryRequired => new(409, "management.scheduler.retry_required", reference),
                    _ => new(503, "management.scheduler.not_committed", reference)
                };
            }
            catch (SchedulerAuthorizationException)
            {
                await owner.RollbackAsync();
                return new(404, "management.scheduler.not_found");
            }
            catch (SchedulerAuditException)
            {
                await owner.RollbackAsync();
                return new(503, "management.scheduler.audit_unavailable", reference);
            }
            catch (DbException)
            {
                authority.MarkUnavailable();
                await owner.RollbackAsync();
                return new(503, "management.scheduler.unavailable", reference);
            }
            catch (ManagementBackendException error)
            {
                await owner.RollbackAsync();
                return new(503, error.Code, reference);
            }
        }
    }

    internal async Task<ManagementSchedulerResponse> LookupAsync(ManagementApplication application, string objectId,
        string key, bool trigger, CancellationToken token, bool run = false)
    {
        ManagementOperationReference reference = Bind(application, objectId, key, trigger, lookup: true, run: run);
        OperationLookup<ManagementSchedulerDecision> result = await operations.GetResultAsync<ManagementSchedulerDecision>(
            new(reference.Name, reference.Scope, reference.Key), token);
        if (result.ReadScopeCompletion?.CleanupErrors.Count > 0)
        {
            authority.MarkUnavailable();
        }
        if (!await Allowed(SchedulerAuthority.OperationsRead,
            run ? SchedulerAuthority.RunResource : trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
            SchedulerAuthority.Resource(application.ApplicationId, objectId), token))
        {
            return new(404, "management.scheduler.not_found");
        }
        return result.Disposition switch
        {
            OperationLookupDisposition.Found => DecisionResponse(await ProjectDecision(Map(reference, result.Decision!, "found", "committed", result.ReadScopeCompletion), token)),
            OperationLookupDisposition.NotFound => new(404, "management.scheduler.operation_not_found", reference),
            OperationLookupDisposition.Denied => new(404, "management.scheduler.not_found"),
            OperationLookupDisposition.ResultExpired => new(410, "management.scheduler.result_expired", reference),
            OperationLookupDisposition.Incompatible => new(409, "management.scheduler.incompatible", reference),
            _ => new(503, "management.scheduler.unavailable", reference)
        };
    }

    private async Task<bool> EffectAssociationsAllowed(ILocalTransactionContext context, ManagementApplication application,
        ManagementSchedulerOperationInput input, bool trigger, ManagementSchedulerOptions selected, CancellationToken token)
    {
        SchedulerAssociationTargets? associations = await store.ReadSchedulerAssociationsAsync(context, application, input, trigger, selected, token);
        return associations is not null && await AssociationsAllowed(associations, token);
    }

    internal async Task<bool> AssociationsAllowed(SchedulerAssociationTargets associations, CancellationToken token)
    {
        if ((associations.SourceApplicationId is null) != (associations.SourceTriggerId is null))
        {
            throw new ManagementSchemaException("The actual scheduler source authority is incomplete.");
        }
        if (associations.SourceApplicationId is { } source && !await Allowed(SchedulerAuthority.TriggerRead,
            SchedulerAuthority.TriggerResource, SchedulerAuthority.Resource(source, associations.SourceTriggerId!), token))
        {
            return false;
        }
        if (associations.JobApplicationId is { } job && !await Allowed(SchedulerAuthority.DefinitionsRead, "management.application", job, token))
        {
            return false;
        }
        string[] capabilities = [ManagementConfigurationCapabilities.DefinitionsRead, ManagementConfigurationCapabilities.Preview];
        foreach (SchedulerBindingAuthority binding in associations.Bindings)
        {
            bool exact = (await authorizer.AuthorizeAsync(capabilities, new(EnvironmentOptions.ApplicationName,
                EnvironmentOptions.EnvironmentName, ManagementConfigurationCapabilities.BindingResource, binding.BindingId), token)).IsAllowed;
            if (exact)
            {
                continue;
            }
            if (binding.GenericApplicationId is null)
            {
                return false;
            }
            AuthorizationDecision inherited = await authorizer.AuthorizeAsync(capabilities, new(EnvironmentOptions.ApplicationName,
                EnvironmentOptions.EnvironmentName, "management.application", binding.GenericApplicationId), token);
            if (!inherited.IsAllowed)
            {
                return false;
            }
        }
        return true;
    }

    private ManagementOperationReference Bind(ManagementApplication application, string objectId, string key, bool trigger,
        bool manual = false, bool lookup = false, bool run = false)
    {
        target.Bind(application, objectId, trigger, manual, lookup, run);
        CallerContext caller = callers.Current ?? throw new InvalidOperationException("A validated native caller is required.");
        string family = run ? ManagementSchedulerOperations.RunWrite : trigger ? ManagementSchedulerOperations.TriggerWrite : ManagementSchedulerOperations.TaskWrite;
        return new(family, ManagementSchedulerOperationDefinitions.Scope(family, caller, application.ApplicationId, objectId), key);
    }

    private ManagementSchedulerActor Actor()
    {
        CallerContext caller = callers.Current ?? throw new InvalidOperationException("A validated native caller is required.");
        return new(caller.ActorKind == SecurityActorKind.Application ? "application" : "user", caller.Subject.Issuer, caller.Subject.Identifier,
            Application: caller.Application, Environment: caller.Environment);
    }

    internal async ValueTask<bool> Allowed(string capability, string type, string id, CancellationToken token)
        => (await authorizer.AuthorizeAsync(capability,
            new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, type, id), token)).IsAllowed;

    private async Task<MessageStageReceipt> StageAudit(ILocalTransactionContext context, ManagementOperationReference reference,
        ManagementSchedulerOperationInput input, bool trigger, SchedulerEffect effect, CancellationToken token, bool run = false)
    {
        string reason = input.Manual?.Reason ?? input.State?.Reason ?? input.Trigger?.Reason ?? input.Task!.Reason;
        string code = effect.RejectionCode ?? effect.Decision!.Code;
        try
        {
            CapturedAuditRecord record = capture.Capture(ManagementSchedulerAudit.Definition,
                new(input.ApplicationId, input.ObjectId, run ? "run" : trigger ? "trigger" : "task", input.Kind, reason, code,
                    effect.PreviousETag, effect.Decision?.ETag, effect.Decision?.Revision),
                new(effect.Decision is null ? AuditOutcome.Rejected : AuditOutcome.Succeeded,
                    target: new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                        run ? SchedulerAuthority.RunResource : trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
                        SchedulerAuthority.Resource(input.ApplicationId, input.ObjectId)), reason: new(code),
                    operationReference: new(reference.Name, reference.Scope, reference.Key)), token);
            AuditStageResult staged = await audit.StageAsync(context, record, token);
            if (staged.Disposition != AuditStageDisposition.Staged || staged.Receipt is null)
            {
                context.MarkRollbackOnly("management.scheduler.audit_unavailable");
                throw new SchedulerAuditException();
            }
            return staged.Receipt;
        }
        catch (AuditCaptureException)
        {
            context.MarkRollbackOnly("management.scheduler.audit_unavailable");
            throw new SchedulerAuditException();
        }
    }

    private static ManagementSchedulerResponse DecisionResponse(ManagementSchedulerOperationResult result)
        => result.Rejection is null ? new(200, Result: result)
            : new(result.Rejection.Code == "management.scheduler.precondition_failed" ? 412 : 409,
                result.Rejection.Code, result.Operation, result);

    private static ManagementSchedulerOperationResult Map(ManagementOperationReference reference,
        OperationDecision<ManagementSchedulerDecision> decision, string source, string original, TransactionCompletion? attempt)
        => new(reference, source, decision.Value, original, attempt is null ? null : new(Outcome(attempt),
            attempt.CleanupErrors.Count == 0, attempt.CleanupErrors.Count == 0 ? null
                : Array.AsReadOnly(attempt.CleanupErrors.Select(error => error.Code).ToArray())),
            decision.Error is null ? null : new(decision.Error.Code, decision.Error.Message));

    private static string Outcome(TransactionCompletion completion) => completion.Outcome switch
    {
        TransactionOutcome.Committed => "committed",
        TransactionOutcome.NotCommitted => "notCommitted",
        _ => "unknown"
    };

    private sealed class SchedulerAuditException : Exception
    {
    }
}
