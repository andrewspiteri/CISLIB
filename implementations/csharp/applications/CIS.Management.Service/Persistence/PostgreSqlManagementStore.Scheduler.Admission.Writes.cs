using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using CIS.Management.Service.Scheduler;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    private async Task PersistSchedulerAdmissionAsync(DbConnection connection, DbTransaction transaction,
        SchedulerEventAdmissionInput input, SchedulerSourceCapture source, byte[] digest, byte[] eventBody, byte[] receiptBody, byte[] targetsBody,
        IReadOnlyList<ManagementSchedulerRun> runs, IReadOnlyList<byte[]> capsuleBodies, IReadOnlyList<byte[]> runBodies,
        long ordinaryReserve, long terminalReserve, int recordByteLimit, long bytes, string now, CancellationToken token)
    {
        await ExecuteSchedulerAsync(connection, transaction, $"""
            INSERT INTO {Table("scheduler_event")}(application_id,trigger_id,event_id,event_scope,trigger_revision,semantic_digest,
                body,receipt_body,receipt_targets,manual_task_id,accepted_at,logical_bytes)
            VALUES(@app,@trigger,@event,@scope,@revision,@digest,@body,@receipt,@targets,CAST(@manual AS uuid),CAST(@now AS timestamptz),@bytes)
            """, token, ("app", Guid.Parse(input.ApplicationId)), ("trigger", Guid.Parse(input.TriggerId)),
            ("event", Guid.Parse(input.Command.EventId)), ("revision", long.Parse(source.Trigger.Revision, CultureInfo.InvariantCulture)),
            ("scope", SchedulerEventScope(input)),
            ("digest", digest), ("body", eventBody), ("receipt", receiptBody),
            ("targets", targetsBody),
            ("manual", input.ManualTaskId is null ? null : Guid.Parse(input.ManualTaskId)),
            ("now", now), ("bytes", eventBody.LongLength + receiptBody.LongLength + targetsBody.LongLength + 512));
        for (int index = 0; index < runs.Count; index++)
        {
            ManagementSchedulerRun run = runs[index];
            byte[] capsule = capsuleBodies[index];
            await ExecuteSchedulerAsync(connection, transaction, $"""
                INSERT INTO {Table("scheduler_run_capsule")}(run_id,application_id,task_id,task_revision,body,digest,logical_bytes)
                VALUES(@run,@app,@task,@revision,@body,@digest,@bytes)
                """, token, ("run", Guid.Parse(run.RunId)), ("app", Guid.Parse(run.ApplicationId)), ("task", Guid.Parse(run.TaskId)),
                ("revision", long.Parse(run.TaskRevision, CultureInfo.InvariantCulture)), ("body", capsule),
                ("digest", SHA256.HashData(capsule)), ("bytes", capsule.LongLength + 256));
            await ExecuteSchedulerAsync(connection, transaction, $"""
                INSERT INTO {Table("scheduler_run")}(run_id,application_id,task_id,task_revision,
                    trigger_application_id,trigger_id,event_id,event_scope,state,body,control_reserved_bytes,ordinary_reserved_bytes,terminal_reserved_bytes,
                    record_byte_limit,logical_bytes)
                VALUES(@run,@app,@task,@revision,@source,@trigger,@event,@scope,'pending',@body,@control,@ordinary,@terminal,@limit,@bytes)
                """, token, ("run", Guid.Parse(run.RunId)), ("app", Guid.Parse(run.ApplicationId)), ("task", Guid.Parse(run.TaskId)),
                ("revision", long.Parse(run.TaskRevision, CultureInfo.InvariantCulture)), ("source", Guid.Parse(run.Trigger.ApplicationId)),
                ("trigger", Guid.Parse(run.Trigger.TriggerId)), ("event", Guid.Parse(run.EventId)), ("body", runBodies[index]),
                ("scope", SchedulerEventScope(input)),
                ("ordinary", ordinaryReserve), ("terminal", terminalReserve), ("limit", recordByteLimit),
                ("control", recordByteLimit - runBodies[index].LongLength),
                ("bytes", recordByteLimit + 256L + ordinaryReserve + terminalReserve));
        }
        await ChargeSchedulerAsync(connection, transaction, bytes, token);
    }

    internal async Task<SchedulerAdmissionEffect> ReadSchedulerEventReceiptAsync(ILocalTransactionContext context,
        string applicationId, string triggerId, string eventId, ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSql.RequireContext(context);
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid trigger = ManagementSql.Uuid(triggerId, nameof(triggerId));
        Guid sourceEvent = ManagementSql.Uuid(eventId, nameof(eventId));
        if (authority is not null)
        {
            await authority.ReadAsync(context, false, cancellationToken);
        }
        return await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            // Lookup remains valid after source pause/edit/retirement and never performs selection.
            SchedulerRetainedEvent? original = await ReadSchedulerRetainedEventAsync(connection, transaction,
                app, trigger, sourceEvent, token);
            return original is null ? SchedulerAdmissionEffect.Reject("management.scheduler.not_found")
                : new(original.Receipt, [], Replayed: true)
                {
                    AuthorityTargets = original.Targets
                };
        }, cancellationToken);
    }
}
