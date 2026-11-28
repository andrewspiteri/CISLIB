using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal async Task<SchedulerAdmissionEffect> RunSchedulerTaskNowAsync(ILocalTransactionContext context,
        SchedulerManualAdmissionInput input, ManagementSchedulerOptions selected,
        Func<IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<bool>> authorizeTargets,
        Func<IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<long>> stageOutgoing,
        CancellationToken cancellationToken)
    {
        ManagementSql.RequireContext(context);
        ManagementSchedulerWire.EncodeRequest(input.Command, selected.WireLimits);
        ManagementSchedulerWire.EncodeResponse(input.Requester, selected.WireLimits);
        Guid app = ManagementSql.Uuid(input.ApplicationId, nameof(input));
        Guid taskId = ManagementSql.Uuid(input.TaskId, nameof(input));
        Guid eventId = Guid.Parse(input.Command.EventId);
        byte[] digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "cis.management.scheduler.manual.v1",
            input.IfMatch,
            input.Command.EventId,
            input.Command.Reason,
            input.Requester.Kind,
            input.Requester.Issuer,
            input.Requester.Subject,
            input.Requester.Application,
            input.Requester.Environment
        }, Json));
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, cancellationToken);
        }
        SchedulerAdmissionPreparation preparation = await context.UseAdoNetAsync<SchedulerAdmissionPreparation>(async (connection, transaction, token) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, token);
            RequireSchedulerCatalog(catalog, selected);
            Guid? sourceApp = null;
            Guid? sourceId = null;
            await using (DbCommand original = ManagementSql.Command(connection, transaction, $"""
                SELECT semantic_digest,trigger_application_id,trigger_id FROM {Table("scheduler_manual_event")}
                WHERE application_id=@app AND task_id=@task AND event_id=@event FOR UPDATE
                """, ("app", app), ("task", taskId), ("event", eventId)))
            await using (DbDataReader reader = await original.ExecuteReaderAsync(token))
            {
                if (await reader.ReadAsync(token))
                {
                    if (!CryptographicOperations.FixedTimeEquals(digest, reader.GetFieldValue<byte[]>(0)))
                    {
                        return SchedulerAdmissionEffect.Reject("management.scheduler.event_conflict");
                    }
                    sourceApp = reader.GetGuid(1);
                    sourceId = reader.GetGuid(2);
                }
            }
            if (sourceApp is not null)
            {
                SchedulerRetainedEvent retained = await ReadSchedulerRetainedEventAsync(connection, transaction,
                    sourceApp.Value, sourceId!.Value, eventId, token, input.ApplicationId + "/" + input.TaskId)
                    ?? throw new ManagementSchemaException("An original manual scheduler receipt is missing.");
                return new SchedulerAdmissionEffect(retained.Receipt with
                {
                    Disposition = "replayed"
                }, [], Replayed: true)
                {
                    AuthorityTargets = retained.Targets
                };
            }
            SchedulerTaskRow? task = await ReadSchedulerTaskRowAsync(connection, transaction, app, taskId, true, token);
            if (task is null || task.Value.ETag != input.IfMatch)
            {
                return SchedulerAdmissionEffect.Reject("management.scheduler.precondition_failed");
            }
            if (task.State is "disabled" or "retired" || task.Value.ActiveSnapshot is null)
            {
                return SchedulerAdmissionEffect.Reject("management.scheduler.task_unavailable");
            }
            ManagementSchedulerTriggerReference reference = task.Value.ActiveSnapshot.Definition.Trigger;
            SchedulerSourceCapture? source = await ReadSchedulerAdmissionSourceAsync(connection, transaction,
                Guid.Parse(reference.ApplicationId), Guid.Parse(reference.TriggerId), null, token);
            ManagementCapabilityDefinition? provider = source is null ? null : await ReadSchedulerDefinitionRowAsync(
                connection, transaction, source.Trigger.Definition.Provider, token);
            if (provider?.EventContract is null)
            {
                return SchedulerAdmissionEffect.Reject("management.scheduler.provider_unavailable");
            }
            string now = await SchedulerNowAsync(connection, transaction, token);
            var occurrence = new ManagementSchedulerEventCommand(1, input.Command.EventId, now,
                ManagementSchedulerAdmissionMapper.ManualEventContract, "{}");
            var admission = new SchedulerEventAdmissionInput(reference.ApplicationId, reference.TriggerId, occurrence,
                input.Requester, input.TaskId, input.Requester, input.Command.Reason, input.ApplicationId);
            SchedulerAdmissionPreparation prepared = await PrepareSchedulerEventLockedAsync(connection, transaction, catalog,
                admission, selected, token);
            if (prepared.Publication is null)
            {
                return prepared;
            }
            return prepared with
            {
                Publication = prepared.Publication with
                {
                    ManualDigest = digest
                }
            };
        }, cancellationToken);
        return await CompleteSchedulerAdmissionAsync(context, preparation, authorizeTargets, stageOutgoing, cancellationToken);
    }

    private Task PersistSchedulerManualKeyAsync(DbConnection connection, DbTransaction transaction,
        SchedulerEventAdmissionInput input, byte[] digest, CancellationToken token)
    {
        return ExecuteSchedulerAsync(connection, transaction, $"""
            INSERT INTO {Table("scheduler_manual_event")}(application_id,task_id,event_id,semantic_digest,
                trigger_application_id,trigger_id,event_scope,logical_bytes) VALUES(@app,@task,@event,@digest,@source,@trigger,@scope,256)
            """, token, ("app", Guid.Parse(input.ManualApplicationId!)), ("task", Guid.Parse(input.ManualTaskId!)),
            ("event", Guid.Parse(input.Command.EventId)), ("digest", digest),
            ("source", Guid.Parse(input.ApplicationId)), ("trigger", Guid.Parse(input.TriggerId)),
            ("scope", SchedulerEventScope(input)));
    }
}
