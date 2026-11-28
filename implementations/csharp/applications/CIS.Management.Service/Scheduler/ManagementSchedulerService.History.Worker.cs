using System.Data.Common;
using System.Globalization;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Wire;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Management.Service.Scheduler;

internal sealed partial class ManagementSchedulerService
{
    internal Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadReadyRunsAsync(
        string registrationId, string? after, int take, CancellationToken token)
        => ReadWorkerRunsAsync(registrationId, after, take, token, responsibilities: false);

    internal Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadResponsibilitiesAsync(
        string registrationId, string? after, int take, CancellationToken token)
        => ReadWorkerRunsAsync(registrationId, after, take, token, responsibilities: true);

    private Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadWorkerRunsAsync(
        string registrationId, string? after, int take, CancellationToken token, bool responsibilities)
        => ReadSchedulerHistoryAsync<IReadOnlyList<ManagementSchedulerRun>>(async context =>
        {
            ManagementRegistrationOwner? worker = NativeSchedulerWorker();
            if (worker is null || !await Allowed(SchedulerAuthority.WorkerRead, "management.registration", registrationId, token))
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            IReadOnlyList<ManagementSchedulerRun> rows = responsibilities
                ? await store.ReadSchedulerResponsibilitiesAsync(context, worker, registrationId, after, take + 1, options.Scheduler!, token)
                : await store.ReadSchedulerReadyRunsAsync(context, worker, registrationId, after, take + 1, options.Scheduler!, token);
            if (!await Allowed(SchedulerAuthority.WorkerRead, "management.registration", registrationId, token))
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            var visible = new List<ManagementSchedulerRun>();
            int remaining = options.Scheduler!.WireLimits.MaximumBodyBytes - 8192;
            foreach (ManagementSchedulerRun row in rows)
            {
                int bytes = ManagementSchedulerWire.EncodeResponse(row, options.Scheduler.WireLimits).Length + 32;
                if (visible.Count >= take || bytes > remaining)
                {
                    return visible.Count == 0 ? new(503, Code: "management.scheduler.response_too_large")
                        : new(200, visible.AsReadOnly(), HasMore: true);
                }
                remaining -= bytes;
                visible.Add(row);
            }
            return new(200, visible.AsReadOnly());
        }, token);

    internal Task<ManagementSchedulerDataResponse<ManagementSchedulerRunCapsule>> ReadWorkerCapsuleAsync(
        string registrationId, string runId, CancellationToken token)
        => ReadSchedulerHistoryAsync<ManagementSchedulerRunCapsule>(async context =>
        {
            ManagementRegistrationOwner? worker = NativeSchedulerWorker();
            if (worker is null || !await Allowed(SchedulerAuthority.WorkerRead, "management.registration", registrationId, token))
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            ManagementSchedulerRunCapsule? capsule = await store.ReadSchedulerWorkerCapsuleAsync(context, worker,
                registrationId, runId, options.Scheduler!, token);
            return capsule is null || !await Allowed(SchedulerAuthority.WorkerRead, "management.registration", registrationId, token)
                ? new(404, Code: "management.scheduler.not_found") : new(200, capsule);
        }, token);

    internal Task<ManagementSchedulerDataResponse<ManagementSchedulerAttemptAdmission>> AdmitAttemptAsync(string applicationId,
        string runId, ManagementSchedulerAttemptCommand command, CancellationToken token)
        => WriteSchedulerHistoryAsync<ManagementSchedulerAttemptAdmission>(applicationId, runId, SchedulerAuthority.WorkerAdmit, async (context, owner) =>
        {
            SchedulerWorkerAuthority? worker = await store.ReadSchedulerWorkerAuthorityAsync(context, owner,
                command.RegistrationId, command.Build, command.EffectivePolicy ?? "scheduler.central-control.v1", options.Scheduler!, token);
            if (worker is null)
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            // This records central admission only. Generation/acquisition and build metadata are
            // exact reported facts, not a credential, current lease, binary attestation or entry.
            ManagementSchedulerAttemptAdmission admitted = await store.AdmitSchedulerAttemptAsync(context, applicationId,
                runId, worker, command, options.Scheduler!, token);
            return new(200, admitted);
        }, token);

    internal Task<ManagementSchedulerDataResponse<ManagementReportReceipt>> ReportAttemptAsync(string applicationId,
        string runId, string attemptId, ManagementSchedulerAttemptReport report, CancellationToken token)
    {
        bool originalTerminal = report.Phase == "settled" && report.BusinessCompletion == "committed"
            && report.BusinessOutcome is "succeeded" or "failed" or "cancelled";
        bool actualCleanup = report.Phase == "settled" && report.CallbackSettled == true && report.BusinessCompletion == "unknown";
        bool actualEntrySettlement = report.Phase == "settled" && report.CallbackSettled == true && report.CallbackEntered is not null;
        bool delayedEntry = report.Phase == "entered" && report.Sequence == "2";
        bool delayedProgress = report.Phase == "progress";
        string chosenCapability = SchedulerAuthority.WorkerReport;
        return WriteSchedulerHistoryAsync<ManagementReportReceipt>(applicationId, runId, SchedulerAuthority.WorkerReport, async (context, owner) =>
        {
            ManagementSchedulerAttempt? original = await store.ReadSchedulerAttemptAsync(context, applicationId,
                runId, attemptId, options.Scheduler!, token);
            if (original is null)
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            bool settledProgress = delayedProgress && original.State is ("settled" or "interrupted");
            bool ordinary = !settledProgress && await Allowed(SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource,
                SchedulerAuthority.Resource(applicationId, runId), token);
            SchedulerWorkerAuthority? worker = ordinary ? await store.ReadSchedulerWorkerAuthorityAsync(context, owner,
                original.RegistrationId, original.Build, original.EffectivePolicy, options.Scheduler!, token) : null;
            bool historical = false;
            bool originalEntry = delayedEntry && original.AdmissionKind != "terminalReconciliation"
                && original.Role is ("execution" or "continuation" or "recovery");
            bool retainedEntry = originalEntry && original.Sequence == "1";
            bool originalSettlement = originalTerminal || actualEntrySettlement || actualCleanup && (original.BusinessCompletion == "committed"
                && original.BusinessOutcome is "succeeded" or "failed" or "cancelled" || original.EnteredAtUtc is not null)
                || originalEntry && (long.Parse(original.Sequence, CultureInfo.InvariantCulture) > 2
                    || original.Sequence == "2" && (original.CallbackEntered == true || original.EnteredAtUtc is not null))
                || delayedProgress && original.EnteredAtUtc is not null;
            if (worker is null && (originalSettlement || retainedEntry) && await Allowed(SchedulerAuthority.WorkerLateReport,
                SchedulerAuthority.RunResource, SchedulerAuthority.Resource(applicationId, runId), token))
            {
                SchedulerWorkerAuthority? originalWorker = await store.ReadSchedulerWorkerAuthorityAsync(context, owner, original.RegistrationId,
                    original.Build, original.EffectivePolicy, options.Scheduler!, token, requireLive: false);
                if (originalWorker is not null && (originalSettlement || originalWorker.RegistrationClosed))
                {
                    // An explicitly closed original can retain an entry observation
                    // that never reached Management. This grants no callback entry.
                    chosenCapability = SchedulerAuthority.WorkerLateReport;
                    historical = true;
                    worker = originalWorker;
                }
            }
            if (worker is null)
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            SchedulerReportEffect effect = await store.ReportSchedulerAttemptAsync(context, applicationId, runId, attemptId,
                worker, report, options.Scheduler!, token, historical);
            return effect.Receipt is null ? new(409, Code: effect.RejectionCode) : new(200, effect.Receipt);
        }, token, originalTerminal || actualCleanup || actualEntrySettlement || delayedEntry || delayedProgress ? SchedulerAuthority.WorkerLateReport : null, () => chosenCapability);
    }

    internal Task<ManagementSchedulerDataResponse<ManagementSchedulerReconciliationResult>> ReconcileRunAsync(string applicationId,
        string runId, ManagementSchedulerReconciliationCommand command, CancellationToken token)
        => WriteSchedulerHistoryAsync<ManagementSchedulerReconciliationResult>(applicationId, runId, SchedulerAuthority.WorkerReconcile, async (context, owner) =>
        {
            SchedulerWorkerAuthority? worker = await store.ReadSchedulerWorkerAuthorityAsync(context, owner,
                command.RegistrationId, command.Build, "scheduler.original-result-reconciliation.v1", options.Scheduler!, token);
            if (worker is null)
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            // The genuine authorized resolver reports its exact fresh typed original-result
            // observation. Management preserves that attribution; it does not attest another
            // application's database lookup, acquire a lease or execute the business handler.
            return new(200, await store.ReconcileSchedulerRunAsync(context, applicationId, runId, worker,
                command, options.Scheduler!, token));
        }, token);

    private ManagementRegistrationOwner? NativeSchedulerWorker()
    {
        CallerContext? caller = callers.Current;
        if (caller?.ActorKind != SecurityActorKind.Application || caller.Application is null || caller.Environment is null)
        {
            return null;
        }
        string evidence = caller.Instance.Kind switch
        {
            InstanceEvidenceKind.Verified => "verified",
            InstanceEvidenceKind.Reported => "reported",
            _ => "notProvided"
        };
        return new(caller.Application, caller.Environment, caller.Subject.Issuer, caller.Subject.Identifier,
            new(evidence, caller.Instance.ReportedIdentifier, caller.Instance.VerifiedIdentifier));
    }

    private async Task<ManagementSchedulerDataResponse<T>> WriteSchedulerHistoryAsync<T>(string applicationId, string runId,
        string capability, Func<ILocalTransactionContext, ManagementRegistrationOwner, Task<ManagementSchedulerDataResponse<T>>> write,
        CancellationToken token, string? alternativeCapability = null, Func<string>? chosenCapability = null) where T : class
    {
        if (options.Scheduler is null)
        {
            return new(503, Code: "management.scheduler.unselected");
        }
        ManagementRegistrationOwner? worker = NativeSchedulerWorker();
        if (worker is null || !await Allowed(capability, SchedulerAuthority.RunResource,
            SchedulerAuthority.Resource(applicationId, runId), token)
            && (alternativeCapability is null || !await Allowed(alternativeCapability, SchedulerAuthority.RunResource,
                SchedulerAuthority.Resource(applicationId, runId), token)))
        {
            return new(404, Code: "management.scheduler.not_found");
        }
        try
        {
            await using ILocalTransaction owner = await transactions.BeginAsync("management", token);
            _ = await authority.ReadAsync(owner.Context, true, token);
            ManagementSchedulerDataResponse<T> value = await write(owner.Context, worker);
            if (!await Allowed(chosenCapability?.Invoke() ?? capability, SchedulerAuthority.RunResource,
                SchedulerAuthority.Resource(applicationId, runId), token))
            {
                owner.Context.MarkRollbackOnly("management.scheduler.authorization_denied");
                await owner.RollbackAsync();
                return new(404, Code: "management.scheduler.not_found");
            }
            if (value.Status != 200)
            {
                await owner.RollbackAsync();
                return value;
            }
            TransactionCompletion completion = await owner.CommitAsync(token);
            if (completion.Outcome != TransactionOutcome.Committed || completion.CleanupErrors.Count != 0)
            {
                authority.MarkUnavailable();
                return new(503, Code: completion.Outcome == TransactionOutcome.Unknown
                    ? "management.scheduler.operation_unknown" : "management.scheduler.not_committed");
            }
            return value;
        }
        catch (DbException)
        {
            authority.MarkUnavailable();
            return new(503, Code: "management.scheduler.unavailable");
        }
        catch (ManagementBackendException error)
        {
            return new(503, Code: error.Code);
        }
    }
}
