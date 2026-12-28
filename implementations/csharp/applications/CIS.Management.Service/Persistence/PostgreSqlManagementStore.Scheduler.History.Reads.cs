using System.Data.Common;
using System.Globalization;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    private async Task<T> SchedulerHistoryReadAsync<T>(ILocalTransactionContext context,
        Func<DbConnection, DbTransaction, CancellationToken, Task<T>> read, CancellationToken token)
    {
        ManagementSql.RequireContext(context);
        if (authority is not null)
        {
            await authority.ReadAsync(context, false, token);
        }
        return await context.UseAdoNetAsync(read, token);
    }

    internal Task<ManagementSchedulerRunDetail?> ReadSchedulerRunDetailAsync(ILocalTransactionContext context,
        string applicationId, string runId, ManagementSchedulerOptions selected, CancellationToken token)
        => SchedulerHistoryReadAsync<ManagementSchedulerRunDetail?>(context, async (connection, transaction, next) =>
        {
            // One native statement gives the run, capsule and at most65 attempts one coherent
            // snapshot. No preflight row lock is carried into a later authorized write.
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT r.body,r.provenance_body,r.history_pruned,c.body,a.body,r.worker_waiting_body FROM {Table("scheduler_run")} r
                LEFT JOIN {Table("scheduler_run_capsule")} c ON c.run_id=r.run_id
                LEFT JOIN {Table("scheduler_attempt")} a ON a.run_id=r.run_id
                WHERE r.application_id=@app AND r.run_id=@run ORDER BY a.number
                """, ("app", Guid.Parse(applicationId)), ("run", Guid.Parse(runId)));
            await using DbDataReader reader = await command.ExecuteReaderAsync(next);
            ManagementSchedulerRun? run = null;
            ManagementSchedulerRunCapsule? capsule = null;
            ManagementSchedulerEffectProvenance? provenance = null;
            var attempts = new List<ManagementSchedulerAttempt>();
            while (await reader.ReadAsync(next))
            {
                if (run is null)
                {
                    run = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
                        ?? throw new ManagementSchemaException("The retained Scheduler run is unreadable.");
                    run = ProjectSchedulerWorkerDiagnostic(run, reader.IsDBNull(5) ? null : reader.GetFieldValue<byte[]>(5), selected.WireLimits);
                    if (run.RunId != runId || run.ApplicationId != applicationId)
                    {
                        throw new ManagementSchemaException("The Scheduler run conflicts with its native identity.");
                    }
                    provenance = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerEffectProvenance>(reader.GetFieldValue<byte[]>(1))
                        ?? throw new ManagementSchemaException("The original-effect provenance is unreadable.");
                    capsule = reader.IsDBNull(3) ? null : ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(reader.GetFieldValue<byte[]>(3), selected.WireLimits)
                        ?? throw new ManagementSchemaException("The retained Scheduler capsule is unreadable.");
                    if (capsule is null && !reader.GetBoolean(2))
                    {
                        throw new ManagementSchemaException("Protected Scheduler history lost its capsule.");
                    }
                }
                if (!reader.IsDBNull(4))
                {
                    attempts.Add(ManagementSchedulerWire.DecodeResponse<ManagementSchedulerAttempt>(reader.GetFieldValue<byte[]>(4), selected.WireLimits)
                        ?? throw new ManagementSchemaException("A retained Scheduler attempt is unreadable."));
                }
            }
            return run is null ? null : new(run, attempts.AsReadOnly(), capsule is null ? "unavailable" : "allowed", capsule)
            {
                OriginalEffectProvenance = provenance
            };
        }, token);

    internal Task<ManagementSchedulerAttempt?> ReadSchedulerAttemptAsync(ILocalTransactionContext context,
        string applicationId, string runId, string attemptId, ManagementSchedulerOptions selected, CancellationToken token)
        => SchedulerHistoryReadAsync<ManagementSchedulerAttempt?>(context, async (connection, transaction, next) =>
        {
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT a.body FROM {Table("scheduler_attempt")} a JOIN {Table("scheduler_run")} r ON r.run_id=a.run_id
                WHERE r.application_id=@app AND r.run_id=@run AND a.attempt_id=@attempt
                """, ("app", Guid.Parse(applicationId)), ("run", Guid.Parse(runId)), ("attempt", Guid.Parse(attemptId)));
            return await command.ExecuteScalarAsync(next) is byte[] body
                ? ManagementSchedulerWire.DecodeResponse<ManagementSchedulerAttempt>(body, selected.WireLimits)
                    ?? throw new ManagementSchemaException("The retained Scheduler attempt is unreadable.") : null;
        }, token);

    internal Task<IReadOnlyList<ManagementSchedulerAttempt>> ReadSchedulerAttemptsAsync(ILocalTransactionContext context,
        string applicationId, string runId, string? afterNumber, int take, ManagementSchedulerOptions selected, CancellationToken token)
    {
        Page(take);
        long after = afterNumber is null ? 0 : long.Parse(afterNumber, CultureInfo.InvariantCulture);
        return SchedulerHistoryReadAsync<IReadOnlyList<ManagementSchedulerAttempt>>(context, async (connection, transaction, next) =>
        {
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT a.body FROM {Table("scheduler_attempt")} a JOIN {Table("scheduler_run")} r ON r.run_id=a.run_id
                WHERE r.application_id=@app AND r.run_id=@run AND a.number>@after ORDER BY a.number LIMIT @take
                """, ("app", Guid.Parse(applicationId)), ("run", Guid.Parse(runId)), ("after", after), ("take", take));
            await using DbDataReader reader = await command.ExecuteReaderAsync(next);
            var attempts = new List<ManagementSchedulerAttempt>();
            while (await reader.ReadAsync(next))
            {
                attempts.Add(ManagementSchedulerWire.DecodeResponse<ManagementSchedulerAttempt>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
                    ?? throw new ManagementSchemaException("The retained Scheduler attempt is unreadable."));
            }
            return attempts.AsReadOnly();
        }, token);
    }

    internal Task<IReadOnlyList<ManagementSchedulerRun>> ReadSchedulerRunsAsync(ILocalTransactionContext context,
        string applicationId, ManagementSchedulerHistoryQuery query, string? afterRunId, int take,
        ManagementSchedulerOptions selected, CancellationToken token)
    {
        Page(take);
        ManagementSchedulerWire.EncodeRequest(query, selected.WireLimits);
        bool sourceView = query.EventId is not null && query.TriggerApplicationId == applicationId;
        return SchedulerHistoryReadAsync<IReadOnlyList<ManagementSchedulerRun>>(context, async (connection, transaction, next) =>
        {
            string facts = "convert_from(r.body,'UTF8')::jsonb";
            string attempt = "convert_from(a.body,'UTF8')::jsonb";
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT r.body,r.worker_waiting_body FROM {Table("scheduler_run")} r WHERE
                    (CAST(@app AS uuid) IS NULL OR r.application_id=CAST(@app AS uuid))
                    AND (CAST(@after AS uuid) IS NULL OR r.run_id>CAST(@after AS uuid))
                    AND (CAST(@task AS uuid) IS NULL OR r.task_id=CAST(@task AS uuid))
                    AND (CAST(@event AS uuid) IS NULL OR r.event_id=CAST(@event AS uuid))
                    AND (CAST(@source AS uuid) IS NULL OR r.trigger_application_id=CAST(@source AS uuid))
                    AND (CAST(@trigger AS uuid) IS NULL OR r.trigger_id=CAST(@trigger AS uuid))
                    AND (CAST(@scope AS text) IS NULL OR {facts}->'job'->>'executionScope'=CAST(@scope AS text))
                    AND (CAST(@job AS text) IS NULL OR {facts}->'job'->>'definitionId'=CAST(@job AS text))
                    AND (CAST(@resource AS text) IS NULL OR {facts}->>'resourceId'=CAST(@resource AS text))
                    AND (CAST(@state AS text) IS NULL OR r.state=CAST(@state AS text))
                    AND (CAST(@from AS timestamptz) IS NULL OR ({facts}->>'createdAtUtc')::timestamptz>=CAST(@from AS timestamptz))
                    AND (CAST(@until AS timestamptz) IS NULL OR ({facts}->>'createdAtUtc')::timestamptz<=CAST(@until AS timestamptz))
                    AND (CAST(@execution AS text) IS NULL OR EXISTS(SELECT 1 FROM {Table("scheduler_run_capsule")} c WHERE c.run_id=r.run_id
                        AND convert_from(c.body,'UTF8')::jsonb->'executionContract'->>'name'=CAST(@execution AS text)
                        AND convert_from(c.body,'UTF8')::jsonb->'executionContract'->>'version'=CAST(@execution_version AS text)))
                    AND ((CAST(@version AS text) IS NULL AND CAST(@build AS text) IS NULL) OR EXISTS(
                        SELECT 1 FROM {Table("scheduler_attempt")} a WHERE a.run_id=r.run_id
                            AND (CAST(@version AS text) IS NULL OR {attempt}->'build'->>'applicationVersion'=CAST(@version AS text))
                            AND (CAST(@build AS text) IS NULL OR {attempt}->'build'->>'buildId'=CAST(@build AS text))))
                ORDER BY r.run_id LIMIT @take
                """, ("app", sourceView ? null : Guid.Parse(applicationId)),
                ("after", afterRunId is null ? null : Guid.Parse(afterRunId)), ("task", query.TaskId is null ? null : Guid.Parse(query.TaskId)),
                ("event", query.EventId is null ? null : Guid.Parse(query.EventId)),
                ("source", query.TriggerApplicationId is null ? null : Guid.Parse(query.TriggerApplicationId)),
                ("trigger", query.TriggerId is null ? null : Guid.Parse(query.TriggerId)), ("scope", query.ExecutionScope),
                ("job", query.JobId), ("resource", query.ResourceId), ("state", query.State), ("from", query.FromUtc), ("until", query.UntilUtc),
                ("execution", query.ExecutionContract?.Name), ("execution_version", query.ExecutionContract?.Version.ToString(CultureInfo.InvariantCulture)),
                ("version", query.ApplicationVersion), ("build", query.BuildId), ("take", take));
            return await ReadSchedulerHistoryRunsAsync(command, selected, next);
        }, token);
    }

    internal Task<ManagementSchedulerEvent?> ReadSchedulerEventAsync(ILocalTransactionContext context, string applicationId,
        string triggerId, string eventId, ManagementSchedulerOptions selected, CancellationToken token)
        => SchedulerHistoryReadAsync<ManagementSchedulerEvent?>(context, async (connection, transaction, next) =>
        {
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT body FROM {Table("scheduler_event")} WHERE application_id=@app AND trigger_id=@trigger AND event_id=@event AND event_scope=''
                """, ("app", Guid.Parse(applicationId)), ("trigger", Guid.Parse(triggerId)), ("event", Guid.Parse(eventId)));
            return await command.ExecuteScalarAsync(next) is byte[] body
                ? ManagementSchedulerWire.DecodeResponse<ManagementSchedulerEvent>(body, selected.WireLimits)
                    ?? throw new ManagementSchemaException("The retained Scheduler event is unreadable.") : null;
        }, token);

    internal Task<SchedulerRunPredecessor?> ReadSchedulerPredecessorAsync(ILocalTransactionContext context, string applicationId,
        string runId, ManagementSchedulerOptions selected, CancellationToken token)
        => SchedulerHistoryReadAsync<SchedulerRunPredecessor?>(context, async (connection, transaction, next) =>
        {
            await using DbCommand command = ManagementSql.Command(connection, transaction,
                $"SELECT body,event_scope,terminal_established FROM {Table("scheduler_run")} WHERE application_id=@app AND run_id=@run",
                ("app", Guid.Parse(applicationId)), ("run", Guid.Parse(runId)));
            await using DbDataReader reader = await command.ExecuteReaderAsync(next);
            if (!await reader.ReadAsync(next))
            {
                return null;
            }
            ManagementSchedulerRun value = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
                ?? throw new ManagementSchemaException("The authoritative Scheduler predecessor is unreadable.");
            bool established = reader.GetBoolean(2) && value.CompletedAtUtc is not null && value.State is "succeeded" or "failed" or "cancelled";
            return new(value, reader.GetString(1).Length != 0, established);
        }, token);

    private static async Task<IReadOnlyList<ManagementSchedulerRun>> ReadSchedulerHistoryRunsAsync(DbCommand command,
        ManagementSchedulerOptions selected, CancellationToken token)
    {
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        var runs = new List<ManagementSchedulerRun>();
        while (await reader.ReadAsync(token))
        {
            ManagementSchedulerRun run = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
                ?? throw new ManagementSchemaException("The retained Scheduler run is unreadable.");
            runs.Add(ProjectSchedulerWorkerDiagnostic(run, reader.IsDBNull(1) ? null : reader.GetFieldValue<byte[]>(1), selected.WireLimits));
        }
        return runs.AsReadOnly();
    }
}
