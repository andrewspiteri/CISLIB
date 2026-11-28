using System.Globalization;
using System.Security.Cryptography;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<ManagementSchedulerReconciliationResult> ReconcileSchedulerRunAsync(ILocalTransactionContext context,
        string applicationId, string runId, SchedulerWorkerAuthority worker, ManagementSchedulerReconciliationCommand command,
        ManagementSchedulerOptions selected, CancellationToken token)
    {
        byte[] proof = ManagementSchedulerWire.EncodeRequest(command, selected.WireLimits);
        byte[] digest = SHA256.HashData(proof);
        return SchedulerHistoryWriteAsync(context, selected, async (connection, transaction, next) =>
        {
            Guid app = Guid.Parse(applicationId);
            Guid run = Guid.Parse(runId);
            SchedulerPendingRunControl? control = await ReadSchedulerRunControlLockedAsync(connection, transaction, app, run, selected, next);
            ManagementSchedulerRunCapsule? capsule = control is null ? null
                : await ReadSchedulerHistoryCapsuleAsync(connection, transaction, app, run, selected, next);
            if (control is null || capsule is null || !SchedulerOwnerMatches(worker, capsule.ExecutionIdentity)
                || command.RegistrationId != worker.RegistrationId || command.Build != worker.Build
                || command.ExecutionContract != capsule.ExecutionContract || command.OriginalOperation != capsule.OriginalOperation
                || capsule.OriginalResultContract is null || command.ResultContract != capsule.OriginalResultContract
                || !await SchedulerHistoryWorkerValidAsync(connection, transaction, worker, true, next))
            {
                return new ManagementSchedulerReconciliationResult(runId, "refused");
            }
            ManagementCapabilityDefinition? job = await ReadSchedulerHistoryDefinitionAsync(connection, transaction, capsule.Job, next);
            if (job?.ExecutionSupport?.SupportedRecoveries.Contains(capsule.ExecutionContract) != true)
            {
                return new(runId, "refused");
            }
            SchedulerHistoryAttempt? duplicate = await ReadSchedulerHistoryAttemptAsync(connection, transaction, run,
                Guid.Parse(command.AttemptId), selected, next);
            if (duplicate is not null)
            {
                return duplicate.Value.AdmissionKind == "terminalReconciliation"
                    && CryptographicOperations.FixedTimeEquals(duplicate.AdmissionDigest, digest)
                    ? new(runId, "settled", duplicate.Value) : new(runId, "refused");
            }
            SchedulerHistoryAttempt? effect = await ReadSchedulerHistoryAttemptAsync(connection, transaction, run,
                Guid.Parse(command.OriginalAttemptId), selected, next);
            if (effect is null || effect.Value.AdmissionKind == "terminalReconciliation"
                || effect.Value.Role is not ("execution" or "continuation")
                || effect.Value.CallbackEntered == false
                || command.OriginalAttemptId == command.AttemptId || control.ControlRevision == long.MaxValue)
            {
                return new(runId, "refused");
            }
            if (control.Run.State is "succeeded" or "failed" or "cancelled")
            {
                return new(runId, control.Run.BusinessOutcome == command.BusinessOutcome ? "unchanged" : "refused");
            }
            if (control.TerminalRecordsUsed >= ManagementSchedulerLimits.MaximumTerminalReconciliationRecords)
            {
                return new(runId, "refused");
            }
            if (command.SummaryJson is not null)
            {
                using System.Text.Json.JsonDocument summary = System.Text.Json.JsonDocument.Parse(command.SummaryJson);
                if (job.ResultSummaryShape is null || !Configuration.ManagementConfigurationStructure.ValidateComplete(job.ResultSummaryShape, summary.RootElement).Valid)
                {
                    return new(runId, "refused");
                }
            }
            string now = await SchedulerNowAsync(connection, transaction, next);
            var attempt = new ManagementSchedulerAttempt(runId, command.AttemptId,
                (control.OrdinaryRecordsUsed + control.TerminalRecordsUsed + 1L).ToString(CultureInfo.InvariantCulture),
                "recovery", "settled", now, worker.Build, capsule.ExecutionIdentity, worker.RegistrationId,
                worker.EffectivePolicy, "1", SettledAtUtc: now, BusinessCompletion: "committed", CallbackSettled: true,
                CleanupSucceeded: true, SummaryJson: command.SummaryJson)
            {
                AdmissionKind = "terminalReconciliation",
                BusinessOutcome = command.BusinessOutcome,
                ObservedAtUtc = command.ObservedAtUtc,
                ReceivedAtUtc = now,
                ReportedInstanceId = worker.ReportedInstanceId
            };
            byte[] body = ManagementSchedulerWire.EncodeResponse(attempt, selected.WireLimits);
            long charge = checked(body.LongLength + proof.LongLength + SchedulerAttemptRowBytes);
            if (body.Length + proof.Length > control.RecordByteLimit || charge > control.TerminalReservedBytes)
            {
                return new(runId, "refused");
            }
            await InsertSchedulerHistoryAttemptAsync(connection, transaction, run, attempt, digest, body, proof,
                control.RecordByteLimit, charge, next);
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_run")} SET terminal_records_used=terminal_records_used+1,
                    terminal_reserved_bytes=terminal_reserved_bytes-@bytes,logical_bytes=logical_bytes-@bytes WHERE run_id=@run
                """, next, ("bytes", charge), ("run", run));
            // A resolver establishes the business outcome, never the old callback's physical
            // cleanup. Every earlier attempt must separately retain its actual settlement proof.
            bool settled = await SchedulerHistoryAllSettledAsync(connection, transaction, run, selected, next);
            await UpdateSchedulerHistoryRunAsync(connection, transaction, run, control.Run with
            {
                State = command.BusinessOutcome,
                BusinessOutcome = command.BusinessOutcome,
                CompletedAtUtc = now,
                WaitingReason = null,
                NextAttemptAtUtc = null,
                AttemptCount = attempt.Number
            }, control, selected, next, established: true, settled: settled,
                provenance: new("established", effect.Value.AttemptId, effect.Value.Build, effect.Value.Executor));
            return new(runId, "settled", attempt);
        }, token);
    }
}
