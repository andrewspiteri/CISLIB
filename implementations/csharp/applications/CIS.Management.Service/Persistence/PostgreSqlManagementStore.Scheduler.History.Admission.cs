using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<ManagementSchedulerAttemptAdmission> AdmitSchedulerAttemptAsync(ILocalTransactionContext context,
        string applicationId, string runId, SchedulerWorkerAuthority worker, ManagementSchedulerAttemptCommand command,
        ManagementSchedulerOptions selected, CancellationToken token)
    {
        byte[] digest = SchedulerHistoryDigest(command);
        return SchedulerHistoryWriteAsync(context, selected, async (connection, transaction, next) =>
        {
            Guid app = Guid.Parse(applicationId);
            Guid run = Guid.Parse(runId);
            SchedulerPendingRunControl? control = await ReadSchedulerRunControlLockedAsync(connection, transaction, app, run, selected, next);
            ManagementSchedulerRunCapsule? capsule = control is null ? null
                : await ReadSchedulerHistoryCapsuleAsync(connection, transaction, app, run, selected, next);
            if (control is null || capsule is null || !SchedulerOwnerMatches(worker, capsule.ExecutionIdentity)
                || command.RegistrationId != worker.RegistrationId || command.Build != worker.Build
                || command.ExecutionContract != capsule.ExecutionContract
                || command.EffectivePolicy is not null && command.EffectivePolicy != worker.EffectivePolicy
                || !await SchedulerHistoryWorkerValidAsync(connection, transaction, worker, true, next))
            {
                return new ManagementSchedulerAttemptAdmission("refused", "management.scheduler.worker_denied");
            }
            SchedulerHistoryAttempt? original = await ReadSchedulerHistoryAttemptAsync(connection, transaction, run,
                Guid.Parse(command.AttemptId), selected, next);
            if (original is not null)
            {
                return CryptographicOperations.FixedTimeEquals(original.AdmissionDigest, digest)
                    ? new("replayed", Attempt: original.Value)
                    : new("refused", "management.scheduler.attempt_conflict");
            }
            if (control.TaskState is "disabled" or "retired" || control.Run.CancellationRequested
                || control.Run.State is not ("pending" or "retryPending" or "outcomeUnknown")
                || control.ControlRevision == long.MaxValue)
            {
                return new("deferred", "management.scheduler.run_not_ready");
            }
            if (control.OrdinaryRecordsUsed >= ManagementSchedulerLimits.MaximumOrdinaryAttemptAdmissions)
            {
                return new("refused", "management.scheduler.attempts_exhausted");
            }
            if (control.Run.State == "outcomeUnknown" && command.Role is not ("recovery" or "continuation"))
            {
                return new("refused", "management.scheduler.original_recovery_required");
            }
            long business;
            await using (DbCommand read = ManagementSql.Command(connection, transaction,
                $"SELECT business_attempts_used FROM {Table("scheduler_run")} WHERE run_id=@run", ("run", run)))
            {
                business = (int)(await read.ExecuteScalarAsync(next))!;
            }
            ManagementSchedulerRetryPolicy retry = await SchedulerHistoryRetryAsync(connection, transaction, capsule, next);
            ManagementCapabilityDefinition? definition = await ReadSchedulerHistoryDefinitionAsync(connection, transaction, capsule.Job, next);
            if (command.Role == "recovery" && definition?.ExecutionSupport?.SupportedRecoveries.Contains(capsule.ExecutionContract) != true)
            {
                return new("refused", "management.scheduler.recovery_unsupported");
            }
            if (command.Role == "continuation")
            {
                ManagementSchedulerCheckpointReference? checkpoint = command.Checkpoint;
                ManagementJobExecutionSupport? support = definition?.ExecutionSupport;
                SchedulerHistoryAttempt? predecessor = checkpoint is null ? null
                    : await ReadSchedulerHistoryAttemptAsync(connection, transaction, run, Guid.Parse(checkpoint.OriginalAttemptId), selected, next);
                // This is an authorized consumer's declared checkpoint reference, not proof
                // that Management inspected another application's state or old process closure.
                // Actual continuation still needs the caller's fresh native scope/lease and
                // its own guarded checkpoint validation before any new protected effect.
                if (checkpoint is null || capsule.CheckpointContract is null || checkpoint.Contract != capsule.CheckpointContract
                    || checkpoint.RunId != runId || checkpoint.OriginalOperation != capsule.OriginalOperation
                    || support is null || support.CheckpointContract != capsule.CheckpointContract
                    || !support.SupportedStarts.Contains(capsule.ExecutionContract)
                    || predecessor is null || predecessor.Value.AdmissionKind == "terminalReconciliation" || predecessor.Value.CallbackEntered == false
                    || predecessor.Value.Role is not ("execution" or "continuation") || checkpoint.OriginalAttemptId == command.AttemptId)
                {
                    return new("refused", "management.scheduler.checkpoint_unsupported");
                }
            }
            if (command.Role == "continuation" && business >= ManagementSchedulerLimits.MaximumAttempts
                || command.Role == "execution" && (business >= retry.MaximumAttempts || business != 0 && !retry.Enabled))
            {
                return new("refused", "management.scheduler.business_attempts_exhausted");
            }
            int unresolvedStarts = await SchedulerUnresolvedBusinessStartsAsync(connection, transaction, run, selected, next);
            long possibleStarts = business + unresolvedStarts;
            if (command.Role == "execution"
                    && (possibleStarts >= retry.MaximumAttempts || possibleStarts != 0 && !retry.Enabled)
                || command.Role is ("execution" or "continuation") && possibleStarts >= ManagementSchedulerLimits.MaximumAttempts)
            {
                // Missing entry telemetry is not proof that an admitted callback never ran.
                // Keep its existing record against the captured retry allowance and hard
                // ceiling until entry or a genuine no-entry settlement resolves it.
                // Explicit checkpoint continuation retains its separate sixteen-start cap.
                return new("deferred", "management.scheduler.capacity_exceeded");
            }
            string now = await SchedulerNowAsync(connection, transaction, next);
            if (control.Run.NextAttemptAtUtc is { } due && string.CompareOrdinal(now, due) < 0)
            {
                return new("deferred", "management.scheduler.retry_not_due");
            }
            long number = control.OrdinaryRecordsUsed + control.TerminalRecordsUsed + 1L;
            var attempt = new ManagementSchedulerAttempt(runId, command.AttemptId, number.ToString(CultureInfo.InvariantCulture),
                command.Role, "admitted", now, worker.Build, capsule.ExecutionIdentity, worker.RegistrationId,
                worker.EffectivePolicy, "1", AcquisitionId: command.AcquisitionId)
            {
                AdmissionKind = "execution",
                ReportedInstanceId = worker.ReportedInstanceId
            };
            byte[] body = ManagementSchedulerWire.EncodeResponse(attempt, selected.WireLimits);
            long charge = body.LongLength + SchedulerAttemptRowBytes;
            if (body.Length > control.RecordByteLimit || charge > control.OrdinaryReservedBytes)
            {
                return new("refused", "management.scheduler.capacity_exceeded");
            }
            await InsertSchedulerHistoryAttemptAsync(connection, transaction, run, attempt, digest, body, null,
                control.RecordByteLimit, charge, next);
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_run")} SET ordinary_records_used=ordinary_records_used+1,
                    ordinary_reserved_bytes=ordinary_reserved_bytes-@bytes,logical_bytes=logical_bytes-@bytes WHERE run_id=@run
                """, next, ("bytes", charge), ("run", run));
            await UpdateSchedulerHistoryRunAsync(connection, transaction, run, control.Run with
            {
                State = "admitted",
                AttemptCount = attempt.Number,
                WaitingReason = null,
                NextAttemptAtUtc = null
            }, control, selected, next, established: false, settled: false);
            return new("admitted", Attempt: attempt);
        }, token);
    }

    private async Task<int> SchedulerUnresolvedBusinessStartsAsync(DbConnection connection, DbTransaction transaction,
        Guid run, ManagementSchedulerOptions selected, CancellationToken token)
    {
        // The caller holds the existing run control lock, shared by admission and reports.
        // Reuse its finite ordinary history instead of introducing another reservation store.
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT body FROM {Table("scheduler_attempt")} WHERE run_id=@run AND admission_kind='execution' ORDER BY number
            """, ("run", run));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        int unresolved = 0;
        while (await reader.ReadAsync(token))
        {
            ManagementSchedulerAttempt attempt = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerAttempt>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
                ?? throw new ManagementSchemaException("The retained Scheduler attempt is unreadable.");
            if (attempt.RunId != run.ToString("D"))
            {
                throw new ManagementSchemaException("Scheduler attempt identity conflicts with its native row.");
            }
            if (attempt.Role is "execution" or "continuation" && attempt.CallbackEntered is null && attempt.EnteredAtUtc is null)
            {
                unresolved++;
            }
        }
        return unresolved;
    }

    private async Task<bool> SchedulerHistoryWorkerValidAsync(DbConnection connection, DbTransaction transaction,
        SchedulerWorkerAuthority worker, bool current, CancellationToken token)
    {
        RegistrationRow? registration = await ReadRegistrationAsync(connection, transaction, Guid.Parse(worker.RegistrationId), "FOR SHARE OF r", token);
        return registration is not null && Owned(registration, worker.Owner)
            && registration.Request.ApplicationVersion == worker.Build.ApplicationVersion
            && (!current || SchedulerLiveRegistration(registration));
    }

    private async Task<ManagementSchedulerRetryPolicy> SchedulerHistoryRetryAsync(DbConnection connection, DbTransaction transaction,
        ManagementSchedulerRunCapsule capsule, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT body FROM {Table("scheduler_task_revision")} WHERE application_id=@app AND task_id=@task AND revision=@revision
            """, ("app", Guid.Parse(capsule.ApplicationId)), ("task", Guid.Parse(capsule.TaskId)),
            ("revision", long.Parse(capsule.TaskRevision, CultureInfo.InvariantCulture)));
        ManagementSchedulerTaskSnapshot? task = await command.ExecuteScalarAsync(token) is byte[] body
            ? ManagementSchedulerWire.DecodeResponse<ManagementSchedulerTaskSnapshot>(body) : null;
        return task?.Definition.Retry ?? ManagementSchedulerRetryPolicy.None;
    }

    private Task InsertSchedulerHistoryAttemptAsync(DbConnection connection, DbTransaction transaction, Guid run,
        ManagementSchedulerAttempt attempt, byte[] digest, byte[] body, byte[]? report, int limit, long charge, CancellationToken token)
        // The already reserved256-byte record metadata allowance includes its128-byte
        // registration pin. The pin and actual record are installed/removed atomically.
        => ExecuteSchedulerAsync(connection, transaction, $"""
            INSERT INTO {Table("scheduler_attempt")}(run_id,attempt_id,number,admission_kind,admission_digest,
                body,report_body,record_byte_limit,logical_bytes)
            VALUES(@run,@attempt,@number,@kind,@digest,@body,CAST(@report AS bytea),@limit,@bytes);
            INSERT INTO {Table("scheduler_registration_reference")}(owner_kind,application_id,object_id,revision,registration_id)
                SELECT 'attempt',application_id,@attempt,1,@registration FROM {Table("scheduler_run")} WHERE run_id=@run
                ON CONFLICT DO NOTHING
            """, token, ("run", run), ("attempt", Guid.Parse(attempt.AttemptId)),
            ("number", long.Parse(attempt.Number, CultureInfo.InvariantCulture)), ("kind", attempt.AdmissionKind!),
            ("digest", digest), ("body", body), ("report", report), ("limit", limit), ("bytes", charge),
            ("registration", Guid.Parse(attempt.RegistrationId)));
}
