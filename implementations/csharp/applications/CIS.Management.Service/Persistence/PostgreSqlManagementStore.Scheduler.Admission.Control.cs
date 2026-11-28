using System.Data.Common;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

internal sealed record SchedulerPendingRunControl(ManagementSchedulerRun Run, string TaskState, long ControlRevision,
    int OrdinaryRecordsUsed, int TerminalRecordsUsed, long OrdinaryReservedBytes, long TerminalReservedBytes, int RecordByteLimit,
    long ControlReservedBytes)
{
    internal int ProvenanceBytes
    {
        get; init;
    }

    internal bool PendingAdmissionPermitted => Run.State == "pending" && !Run.CancellationRequested
        && TaskState is not ("disabled" or "retired") && OrdinaryRecordsUsed == 0;
}

public sealed partial class PostgreSqlManagementStore
{
    // This is the actual durable serialization boundary, not a worker permit. The caller must
    // retain the original transaction and its catalog/task/run locks through any later attempt
    // insertion. WORK-160 additionally owns worker, lease, compatibility and attempt-history gates.
    internal async Task<SchedulerPendingRunControl?> ReadSchedulerPendingAdmissionAsync(ILocalTransactionContext context,
        string applicationId, string runId, ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSql.RequireContext(context);
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid run = ManagementSql.Uuid(runId, nameof(runId));
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, cancellationToken);
        }
        return await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, token);
            RequireSchedulerCatalog(catalog, selected);
            return await ReadSchedulerRunControlLockedAsync(connection, transaction, app, run, selected, token);
        }, cancellationToken);
    }

    internal async Task<SchedulerEffect> CancelSchedulerPendingRunAsync(ILocalTransactionContext context,
        string applicationId, string runId, ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSql.RequireContext(context);
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid run = ManagementSql.Uuid(runId, nameof(runId));
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, cancellationToken);
        }
        return await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, token);
            RequireSchedulerCatalog(catalog, selected);
            SchedulerPendingRunControl? control = await ReadSchedulerRunControlLockedAsync(connection, transaction, app, run, selected, token);
            if (control is null)
            {
                return SchedulerEffect.Reject("management.scheduler.not_found");
            }
            if (control.Run.State != "pending" || control.OrdinaryRecordsUsed != 0 || control.ControlRevision == long.MaxValue)
            {
                return SchedulerEffect.Reject("management.scheduler.pending_cancel_unavailable");
            }
            string now = await SchedulerNowAsync(connection, transaction, token);
            ManagementSchedulerRun cancelled = control.Run with
            {
                State = "cancelled",
                BusinessOutcome = "cancelled",
                CompletedAtUtc = now,
                WaitingReason = null,
                CancellationRequested = true
            };
            byte[] body = ManagementSchedulerWire.EncodeResponse(cancelled, selected.WireLimits);
            long delta;
            await using (DbCommand current = ManagementSql.Command(connection, transaction,
                $"SELECT octet_length(body) FROM {Table("scheduler_run")} WHERE run_id=@run", ("run", run)))
            {
                delta = body.LongLength - (int)(await current.ExecuteScalarAsync(token))!;
            }
            if (delta > control.ControlReservedBytes - control.ProvenanceBytes)
            {
                return SchedulerEffect.Reject("management.scheduler.capacity_exceeded");
            }
            await ClearSchedulerWorkerDiagnosticAsync(connection, transaction, run, token);
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_run")} SET state='cancelled',cancellation_requested=true,body=@body,
                    control_revision=control_revision+1,control_reserved_bytes=control_reserved_bytes-@delta,
                    terminal_established=true,all_settled=true,completed_at=CAST(@now AS timestamptz) WHERE run_id=@run
                """, token, ("body", body), ("delta", delta), ("run", run), ("now", now));
            return new SchedulerEffect(new(1, "cancellationRequested", "applied", "management.scheduler.pending_cancelled", now,
                applicationId, runId, ETag: SchedulerETag("run", control.ControlRevision + 1), RunId: runId));
        }, cancellationToken);
    }

    private async Task<SchedulerPendingRunControl?> ReadSchedulerRunControlLockedAsync(DbConnection connection,
        DbTransaction transaction, Guid applicationId, Guid runId, ManagementSchedulerOptions selected, CancellationToken token)
    {
        Guid taskId;
        await using (DbCommand task = ManagementSql.Command(connection, transaction,
            $"SELECT task_id FROM {Table("scheduler_run")} WHERE application_id=@app AND run_id=@run",
            ("app", applicationId), ("run", runId)))
        {
            if (await task.ExecuteScalarAsync(token) is not Guid id)
            {
                return null;
            }
            taskId = id;
        }
        string taskState;
        await using (DbCommand task = ManagementSql.Command(connection, transaction,
            $"SELECT state FROM {Table("scheduler_task")} WHERE application_id=@app AND task_id=@task FOR UPDATE",
            ("app", applicationId), ("task", taskId)))
        {
            taskState = await task.ExecuteScalarAsync(token) as string
                ?? throw new ManagementSchemaException("A retained scheduler run lost its task.");
        }
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT body,state,cancellation_requested,control_revision,ordinary_records_used,terminal_records_used,
                ordinary_reserved_bytes,terminal_reserved_bytes,record_byte_limit,control_reserved_bytes,octet_length(provenance_body)
            FROM {Table("scheduler_run")} WHERE application_id=@app AND run_id=@run FOR UPDATE
            """, ("app", applicationId), ("run", runId));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            throw new ManagementSchemaException("A locked scheduler run disappeared.");
        }
        ManagementSchedulerRun value = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
            ?? throw new ManagementSchemaException("A retained scheduler run is unreadable.");
        if (value.ApplicationId != applicationId.ToString("D") || value.RunId != runId.ToString("D")
            || value.TaskId != taskId.ToString("D") || value.State != reader.GetString(1)
            || value.CancellationRequested != reader.GetBoolean(2))
        {
            throw new ManagementSchemaException("The scheduler run control row conflicts with its retained facts.");
        }
        return new(value, taskState, reader.GetInt64(3), reader.GetInt32(4), reader.GetInt32(5),
            reader.GetInt64(6), reader.GetInt64(7), reader.GetInt32(8), reader.GetInt64(9))
        {
            ProvenanceBytes = reader.GetInt32(10)
        };
    }
}
