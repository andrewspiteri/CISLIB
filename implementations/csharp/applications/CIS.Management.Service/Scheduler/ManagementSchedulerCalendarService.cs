using System.Data.Common;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Management.Service.Scheduler;

internal sealed partial class ManagementSchedulerService
{
    internal async Task<ManagementSchedulerResponse> ProduceCalendarAsync(SchedulerCalendarSource source, CancellationToken token)
    {
        CallerContext? caller = callers.Current;
        if (caller?.ActorKind != SecurityActorKind.Application || caller.Application != EnvironmentOptions.ApplicationName
            || caller.Environment != EnvironmentOptions.EnvironmentName || !await CalendarSourceAllowed(source, token))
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
                SchedulerCalendarProduction effect = await store.ProduceSchedulerCalendarAsync(owner.Context, source, Actor(), options.Scheduler!,
                    (_, next) => CalendarSourceAllowed(source, next), async (receipt, capsules, next) =>
                    {
                        CIS.Messaging.MessageStageReceipt staged = await StageEventAudit(owner.Context, receipt.ApplicationId,
                            receipt.TriggerId, receipt.EventId, next);
                        return await StageWorkIntent(owner.Context, staged, capsules.Count != 0, next);
                    }, token);
                if (!await CalendarSourceAllowed(source, token))
                {
                    owner.Context.MarkRollbackOnly("management.scheduler.authorization_denied");
                    await owner.RollbackAsync();
                    return new(404, "management.scheduler.not_found");
                }
                if (effect.Code is not null && effect.Admission is null)
                {
                    await owner.RollbackAsync();
                    return new(409, effect.Code);
                }
                TransactionCompletion completion = await owner.CommitAsync(token);
                if (completion.CleanupErrors.Count != 0 || completion.Outcome != TransactionOutcome.Committed)
                {
                    authority.MarkUnavailable();
                }
                return completion.Outcome == TransactionOutcome.Committed ? new(200)
                    : new(503, completion.Outcome == TransactionOutcome.Unknown ? "management.scheduler.operation_unknown" : "management.scheduler.not_committed");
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

    private async Task<bool> CalendarSourceAllowed(SchedulerCalendarSource source, CancellationToken token)
        => await Allowed(SchedulerAuthority.EventSubmit, SchedulerAuthority.TriggerResource,
            SchedulerAuthority.Resource(source.ApplicationId, source.TriggerId), token);
}
