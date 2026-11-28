using System.Data.Common;
using System.Text;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<SchedulerHistoryCleanup> PruneSchedulerHistoryAsync(ILocalTransactionContext context,
        ManagementSchedulerOptions selected, int maximumRows, CancellationToken token)
    {
        if (maximumRows is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumRows));
        }
        return SchedulerHistoryWriteAsync(context, selected,
            (connection, transaction, next) => CleanupSchedulerHistoryAsync(connection, transaction, selected, maximumRows, next), token);
    }

    // Existing cleanup already owns capacity, Configuration and Scheduler in this order.
    private async Task<SchedulerHistoryCleanup> CleanupSchedulerHistoryAsync(DbConnection connection, DbTransaction transaction,
        ManagementSchedulerOptions selected, int maximumRows, CancellationToken next)
    {
        if (maximumRows <= 0)
        {
            return new(0, 0, 0, 0);
        }
        ManagementSchedulerCatalogState catalog = await ReadSchedulerCatalogRowAsync(connection, transaction, true, next);
        if (!catalog.Ready || catalog.ManifestDigest != selected.ManifestDigest || catalog.QuotaBytes != selected.QuotaBytes)
        {
            return new(0, 0, 0, 0);
        }
        int attempts = 0;
        int capsules = 0;
        int aggregates = 0;
        int events = 0;
        long released = 0;
        var candidates = new List<(Guid Id, ManagementSchedulerRun Run, long Bytes)>();
        await using (DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT r.run_id,r.body,r.logical_bytes FROM {Table("scheduler_run")} r
                WHERE r.terminal_established AND r.all_settled AND NOT r.history_pruned
                    AND r.completed_at<clock_timestamp()-interval '30 days'
                    AND NOT EXISTS(SELECT 1 FROM {Table("scheduler_calendar")} c WHERE c.predecessor_run_id=r.run_id)
                ORDER BY r.completed_at,r.run_id LIMIT @take FOR UPDATE OF r SKIP LOCKED
                """, ("take", maximumRows)))
        await using (DbDataReader reader = await command.ExecuteReaderAsync(next))
        {
            while (await reader.ReadAsync(next))
            {
                ManagementSchedulerRun value = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(reader.GetFieldValue<byte[]>(1), selected.WireLimits)
                    ?? throw new ManagementSchemaException("A terminal Scheduler run is unreadable.");
                candidates.Add((reader.GetGuid(0), value, reader.GetInt64(2)));
            }
        }
        foreach (var candidate in candidates)
        {
            int remaining = maximumRows - attempts - capsules;
            if (remaining == 0)
            {
                break;
            }
            await using (DbCommand remove = ManagementSql.Command(connection, transaction, $"""
                    WITH candidates AS (SELECT attempt_id FROM {Table("scheduler_attempt")} WHERE run_id=@run
                        ORDER BY number LIMIT @take FOR UPDATE), pins AS (
                        DELETE FROM {Table("scheduler_registration_reference")} p WHERE p.owner_kind='attempt' AND p.revision=1
                            AND p.application_id=(SELECT application_id FROM {Table("scheduler_run")} WHERE run_id=@run)
                            AND p.object_id IN(SELECT attempt_id FROM candidates)
                            AND NOT EXISTS(SELECT 1 FROM {Table("scheduler_attempt")} a JOIN {Table("scheduler_run")} r ON r.run_id=a.run_id
                                WHERE a.attempt_id=p.object_id AND r.application_id=p.application_id
                                    AND convert_from(a.body,'UTF8')::jsonb->>'registrationId'=p.registration_id::text
                                    AND (a.run_id<>@run OR a.attempt_id NOT IN(SELECT attempt_id FROM candidates)))
                        RETURNING p.object_id), removed AS (
                        DELETE FROM {Table("scheduler_attempt")} WHERE run_id=@run AND attempt_id IN(SELECT attempt_id FROM candidates)
                        RETURNING logical_bytes)
                    SELECT count(*)::integer,coalesce(sum(logical_bytes),0)::bigint FROM removed
                    """, ("run", candidate.Id), ("take", remaining)))
            await using (DbDataReader reader = await remove.ExecuteReaderAsync(next))
            {
                _ = await reader.ReadAsync(next);
                attempts += reader.GetInt32(0);
                released += reader.GetInt64(1);
            }
            await using (DbCommand count = ManagementSql.Command(connection, transaction,
                $"SELECT EXISTS(SELECT 1 FROM {Table("scheduler_attempt")} WHERE run_id=@run)", ("run", candidate.Id)))
            {
                if (await count.ExecuteScalarAsync(next) is true || attempts + capsules >= maximumRows)
                {
                    continue;
                }
            }
            long capsuleCharge = 0;
            await using (DbCommand remove = ManagementSql.Command(connection, transaction,
                $"DELETE FROM {Table("scheduler_run_capsule")} WHERE run_id=@run RETURNING logical_bytes", ("run", candidate.Id)))
            {
                if (await remove.ExecuteScalarAsync(next) is long bytes)
                {
                    capsuleCharge = bytes;
                    capsules++;
                }
            }
            byte[] compact = ManagementSchedulerWire.EncodeResponse(candidate.Run, selected.WireLimits);
            long provenanceBytes;
            await using (DbCommand read = ManagementSql.Command(connection, transaction,
                $"SELECT octet_length(provenance_body) FROM {Table("scheduler_run")} WHERE run_id=@run", ("run", candidate.Id)))
            {
                provenanceBytes = (int)(await read.ExecuteScalarAsync(next))!;
            }
            long compactCharge = compact.LongLength + provenanceBytes + SchedulerAttemptRowBytes;
            long aggregateCharge = await AggregateSchedulerHistoryRunAsync(connection, transaction, candidate.Run, next);
            long freed = candidate.Bytes + capsuleCharge - compactCharge - aggregateCharge;
            if (freed < 0)
            {
                throw new ManagementSchemaException("Compact Scheduler retention cannot require unreserved new capacity.");
            }
            await ExecuteSchedulerAsync(connection, transaction, $"""
                    UPDATE {Table("scheduler_run")} SET history_pruned=true,ordinary_reserved_bytes=0,terminal_reserved_bytes=0,
                        worker_waiting_body=NULL,worker_waiting_bytes=0,
                        control_reserved_bytes=octet_length(provenance_body),
                        record_byte_limit=octet_length(body)+octet_length(provenance_body),logical_bytes=@bytes WHERE run_id=@run
                    """, next, ("run", candidate.Id), ("bytes", compactCharge));
            released += freed;
        }
        int spare = maximumRows - attempts - capsules;
        if (spare > 0)
        {
            await using DbCommand remove = ManagementSql.Command(connection, transaction, $"""
                    WITH candidates AS (SELECT application_id,task_id,execution_scope,job_id,day,outcome
                        FROM {Table("scheduler_daily_aggregate")} WHERE day<(clock_timestamp() AT TIME ZONE 'UTC')::date-180
                        ORDER BY day,application_id,task_id LIMIT @take FOR UPDATE SKIP LOCKED), removed AS (
                        DELETE FROM {Table("scheduler_daily_aggregate")} a USING candidates c
                        WHERE a.application_id=c.application_id AND a.task_id=c.task_id AND a.execution_scope=c.execution_scope
                            AND a.job_id=c.job_id AND a.day=c.day AND a.outcome=c.outcome RETURNING a.logical_bytes)
                    SELECT count(*)::integer,coalesce(sum(logical_bytes),0)::bigint FROM removed
                    """, ("take", spare));
            await using DbDataReader reader = await remove.ExecuteReaderAsync(next);
            _ = await reader.ReadAsync(next);
            aggregates = reader.GetInt32(0);
            released += reader.GetInt64(1);
        }
        spare -= aggregates;
        if (spare > 0)
        {
            var oldEvents = new List<(Guid App, Guid Trigger, Guid Event, string Scope, ManagementSchedulerEvent Body, long Bytes)>();
            await using (DbCommand find = ManagementSql.Command(connection, transaction, $"""
                    SELECT e.application_id,e.trigger_id,e.event_id,e.event_scope,e.body,e.logical_bytes FROM {Table("scheduler_event")} e
                    WHERE e.accepted_at<clock_timestamp()-interval '30 days'
                        AND convert_from(e.body,'UTF8')::jsonb->>'payloadAccess'='allowed'
                        AND NOT EXISTS(SELECT 1 FROM {Table("scheduler_run")} r WHERE r.trigger_application_id=e.application_id
                            AND r.trigger_id=e.trigger_id AND r.event_id=e.event_id AND r.event_scope=e.event_scope AND NOT r.history_pruned)
                    ORDER BY e.accepted_at,e.application_id,e.trigger_id,e.event_id LIMIT @take FOR UPDATE OF e SKIP LOCKED
                    """, ("take", spare)))
            await using (DbDataReader reader = await find.ExecuteReaderAsync(next))
            {
                while (await reader.ReadAsync(next))
                {
                    oldEvents.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
                        ManagementSchedulerWire.DecodeResponse<ManagementSchedulerEvent>(reader.GetFieldValue<byte[]>(4), selected.WireLimits)
                            ?? throw new ManagementSchemaException("The retained Scheduler event is unreadable."), reader.GetInt64(5)));
                }
            }
            foreach (var original in oldEvents)
            {
                byte[] body = ManagementSchedulerWire.EncodeResponse(original.Body with
                {
                    PayloadAccess = "unavailable",
                    PayloadJson = null,
                    SourceSettings = null
                }, selected.WireLimits);
                long previous;
                await using (DbCommand read = ManagementSql.Command(connection, transaction,
                    $"SELECT octet_length(body) FROM {Table("scheduler_event")} WHERE application_id=@app AND trigger_id=@trigger AND event_id=@event AND event_scope=@scope",
                    ("app", original.App), ("trigger", original.Trigger), ("event", original.Event), ("scope", original.Scope)))
                {
                    previous = (int)(await read.ExecuteScalarAsync(next))!;
                }
                long delta = previous - body.LongLength;
                await ExecuteSchedulerAsync(connection, transaction, $"""
                        UPDATE {Table("scheduler_event")} SET body=@body,logical_bytes=logical_bytes-@delta
                        WHERE application_id=@app AND trigger_id=@trigger AND event_id=@event AND event_scope=@scope
                        """, next, ("body", body), ("delta", delta), ("app", original.App), ("trigger", original.Trigger),
                    ("event", original.Event), ("scope", original.Scope));
                released += delta;
                events++;
            }
        }
        if (released != 0)
        {
            await ChargeSchedulerAsync(connection, transaction, -released, next);
        }
        return new SchedulerHistoryCleanup(attempts, capsules, aggregates, released) { CompactedEvents = events };
    }

    private async Task<long> AggregateSchedulerHistoryRunAsync(DbConnection connection, DbTransaction transaction,
        ManagementSchedulerRun run, CancellationToken token)
    {
        string day = run.CompletedAtUtc![..10];
        long bytes = 256L + Encoding.UTF8.GetByteCount(run.Job.ExecutionScope) + Encoding.UTF8.GetByteCount(run.Job.DefinitionId);
        var parameters = new (string Name, object? Value)[]
        {
            ("app", Guid.Parse(run.ApplicationId)), ("task", Guid.Parse(run.TaskId)), ("scope", run.Job.ExecutionScope),
            ("job", run.Job.DefinitionId), ("day", day), ("outcome", run.BusinessOutcome ?? run.State), ("bytes", bytes)
        };
        await using DbCommand insert = ManagementSql.Command(connection, transaction, $"""
            INSERT INTO {Table("scheduler_daily_aggregate")}(application_id,task_id,execution_scope,job_id,day,outcome,run_count,logical_bytes)
            VALUES(@app,@task,@scope,@job,CAST(@day AS date),@outcome,1,@bytes) ON CONFLICT DO NOTHING RETURNING logical_bytes
            """, parameters);
        if (await insert.ExecuteScalarAsync(token) is long charge)
        {
            return charge;
        }
        await using DbCommand update = ManagementSql.Command(connection, transaction, $"""
            UPDATE {Table("scheduler_daily_aggregate")} SET run_count=run_count+1 WHERE application_id=@app AND task_id=@task
                AND execution_scope=@scope AND job_id=@job AND day=CAST(@day AS date) AND outcome=@outcome
                AND run_count<9223372036854775807
            """, parameters);
        if (await update.ExecuteNonQueryAsync(token) != 1)
        {
            throw new ManagementSchemaException("The bounded Scheduler aggregate counter is exhausted.");
        }
        return 0;
    }
}
