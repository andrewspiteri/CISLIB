using System.Data.Common;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Scheduler;

internal sealed partial class ManagementSchedulerService
{
    internal async Task<ManagementSchedulerDataResponse<ManagementSchedulerRun>> ReportWaitingAsync(string registrationId,
        string runId, ManagementSchedulerWaitingObservation command, CancellationToken token)
    {
        if (options.Scheduler is not { } selected)
        {
            return new(503, Code: "management.scheduler.unselected");
        }
        ManagementRegistrationOwner? worker = NativeSchedulerWorker();
        if (worker is null)
        {
            return new(404, Code: "management.scheduler.not_found");
        }
        try
        {
            await using ILocalTransaction owner = await transactions.BeginAsync("management", token);
            _ = await authority.ReadAsync(owner.Context, true, token);
            ManagementSchedulerRunCapsule? capsule = await store.ReadSchedulerWorkerCapsuleAsync(owner.Context, worker,
                registrationId, runId, selected, token);
            if (capsule is null || !await Allowed(SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource,
                SchedulerAuthority.Resource(capsule.ApplicationId, runId), token))
            {
                await owner.RollbackAsync();
                return new(404, Code: "management.scheduler.not_found");
            }
            SchedulerWaitingEffect effect = await store.ReportSchedulerWaitingAsync(owner.Context, worker, registrationId,
                runId, command, selected, token);
            if (!await Allowed(SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource,
                SchedulerAuthority.Resource(capsule.ApplicationId, runId), token))
            {
                owner.Context.MarkRollbackOnly("management.scheduler.authorization_denied");
                await owner.RollbackAsync();
                return new(404, Code: "management.scheduler.not_found");
            }
            if (effect.Run is null)
            {
                await owner.RollbackAsync();
                return new(effect.RejectionCode == "management.scheduler.not_found" ? 404 : 409, Code: effect.RejectionCode);
            }
            TransactionCompletion completion = await owner.CommitAsync(token);
            if (completion.Outcome != TransactionOutcome.Committed || completion.CleanupErrors.Count != 0)
            {
                authority.MarkUnavailable();
                return new(503, Code: "management.scheduler.operation_unknown");
            }
            return new(200, effect.Run);
        }
        catch (DbException)
        {
            return new(503, Code: "management.scheduler.unavailable");
        }
        catch (ManagementBackendException error)
        {
            return new(503, Code: error.Code);
        }
    }
}
