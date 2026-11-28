using System.Data.Common;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<IReadOnlyList<ManagementSchedulerRun>> ReadSchedulerReadyRunsAsync(ILocalTransactionContext context,
        ManagementRegistrationOwner owner, string registrationId, string? afterRunId, int take,
        ManagementSchedulerOptions selected, CancellationToken token)
        => ReadSchedulerWorkerRunsAsync(context, owner, registrationId, afterRunId, take, selected, token, responsibilities: false);

    internal Task<IReadOnlyList<ManagementSchedulerRun>> ReadSchedulerResponsibilitiesAsync(ILocalTransactionContext context,
        ManagementRegistrationOwner owner, string registrationId, string? afterRunId, int take,
        ManagementSchedulerOptions selected, CancellationToken token)
        => ReadSchedulerWorkerRunsAsync(context, owner, registrationId, afterRunId, take, selected, token, responsibilities: true);

    private Task<IReadOnlyList<ManagementSchedulerRun>> ReadSchedulerWorkerRunsAsync(ILocalTransactionContext context,
        ManagementRegistrationOwner owner, string registrationId, string? afterRunId, int take,
        ManagementSchedulerOptions selected, CancellationToken token, bool responsibilities)
    {
        Page(take);
        return SchedulerHistoryReadAsync<IReadOnlyList<ManagementSchedulerRun>>(context, async (connection, transaction, next) =>
        {
            RegistrationRow? registration = await ReadRegistrationAsync(connection, transaction, Guid.Parse(registrationId), "", next);
            if (registration is null || !Owned(registration, owner) || !SchedulerLiveRegistration(registration))
            {
                return Array.Empty<ManagementSchedulerRun>();
            }
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT r.body,c.body,r.worker_waiting_body FROM {Table("scheduler_run")} r
                JOIN {Table("scheduler_task")} t ON t.application_id=r.application_id AND t.task_id=r.task_id
                JOIN {Table("scheduler_run_capsule")} c ON c.run_id=r.run_id
                WHERE r.application_id=@app AND {(responsibilities ? "(NOT r.terminal_established OR NOT r.all_settled)"
                    : "r.state IN ('pending','retryPending','outcomeUnknown') AND NOT r.cancellation_requested AND t.state NOT IN ('disabled','retired')")}
                    AND convert_from(c.body,'UTF8')::jsonb->'executionIdentity'->>'application'=@application
                    AND convert_from(c.body,'UTF8')::jsonb->'executionIdentity'->>'environment'=@environment
                    AND convert_from(c.body,'UTF8')::jsonb->'executionIdentity'->>'issuer'=@issuer
                    AND convert_from(c.body,'UTF8')::jsonb->'executionIdentity'->>'subject'=@subject
                    AND (CAST(@after AS uuid) IS NULL OR r.run_id>CAST(@after AS uuid))
                    {(responsibilities ? "" : "AND (convert_from(r.body,'UTF8')::jsonb->>'nextAttemptAtUtc' IS NULL OR (convert_from(r.body,'UTF8')::jsonb->>'nextAttemptAtUtc')::timestamptz<=clock_timestamp())")}
                ORDER BY r.run_id LIMIT @take
                """, ("app", registration.ApplicationId), ("after", afterRunId is null ? null : Guid.Parse(afterRunId)), ("take", take),
                ("application", owner.Application), ("environment", owner.Environment), ("issuer", owner.Issuer), ("subject", owner.Subject));
            await using DbDataReader reader = await command.ExecuteReaderAsync(next);
            var runs = new List<ManagementSchedulerRun>();
            while (await reader.ReadAsync(next))
            {
                ManagementSchedulerRun value = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
                    ?? throw new ManagementSchemaException("A ready Scheduler run is unreadable.");
                ManagementSchedulerRunCapsule capsule = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(reader.GetFieldValue<byte[]>(1), selected.WireLimits)
                    ?? throw new ManagementSchemaException("A ready Scheduler capsule is unreadable.");
                if (SchedulerHistoryOwnerMatches(owner, capsule.ExecutionIdentity))
                {
                    runs.Add(ProjectSchedulerWorkerDiagnostic(value, reader.IsDBNull(2) ? null : reader.GetFieldValue<byte[]>(2), selected.WireLimits));
                }
            }
            return runs.AsReadOnly();
        }, token);
    }

    internal Task<ManagementSchedulerRunCapsule?> ReadSchedulerWorkerCapsuleAsync(ILocalTransactionContext context,
        ManagementRegistrationOwner owner, string registrationId, string runId, ManagementSchedulerOptions selected, CancellationToken token)
        => SchedulerHistoryReadAsync<ManagementSchedulerRunCapsule?>(context, async (connection, transaction, next) =>
        {
            RegistrationRow? registration = await ReadRegistrationAsync(connection, transaction, Guid.Parse(registrationId), "", next);
            if (registration is null || !Owned(registration, owner) || !SchedulerLiveRegistration(registration))
            {
                return null;
            }
            ManagementSchedulerRunCapsule? capsule = await ReadSchedulerHistoryCapsuleAsync(connection, transaction,
                registration.ApplicationId, Guid.Parse(runId), selected, next);
            return capsule is not null && SchedulerHistoryOwnerMatches(owner, capsule.ExecutionIdentity) ? capsule : null;
        }, token);

    private static bool SchedulerHistoryOwnerMatches(ManagementRegistrationOwner owner, ManagementSchedulerExecutionIdentity identity)
        => owner.Application == identity.Application && owner.Environment == identity.Environment
            && owner.Issuer == identity.Issuer && owner.Subject == identity.Subject;
}
