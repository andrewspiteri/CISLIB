using System.Data.Common;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    private async Task<bool> SchedulerSourceChangeBlockedAsync(DbConnection connection, DbTransaction transaction,
        Guid applicationId, Guid triggerId, ManagementSchedulerTrigger before, ManagementSchedulerTriggerDraft proposed,
        ManagementSchedulerExecutionIdentity? identity, CancellationToken token)
    {
        if (before.Definition.Provider == proposed.Provider && before.Definition.Configuration == proposed.Configuration
            && identity is not null && await SchedulerTriggerIdentityMatchesAsync(connection, transaction, applicationId,
                triggerId, long.Parse(before.Revision, System.Globalization.CultureInfo.InvariantCulture), identity, token))
        {
            return false;
        }
        if (before.Definition.Provider == proposed.Provider && ManagementSchedulerCalendarProvider.IsCalendar(proposed.Provider)
            && identity is not null && await SchedulerTriggerIdentityMatchesAsync(connection, transaction, applicationId,
                triggerId, long.Parse(before.Revision, System.Globalization.CultureInfo.InvariantCulture), identity, token))
        {
            // A calendar delay/schedule edit changes only future source production. Existing
            // task revisions and admitted runs retain their own source/settings references.
            return false;
        }
        // An edit may move desired work to another source while its earlier active revision
        // remains authoritative. Resolve that immutable active source, never the desired index.
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT EXISTS(SELECT 1 FROM {Table("scheduler_task")} t JOIN {Table("scheduler_task_revision")} a
                ON a.application_id=t.application_id AND a.task_id=t.task_id AND a.revision=t.active_revision
                WHERE a.trigger_application_id=@app AND a.trigger_id=@id AND t.state NOT IN ('disabled','retired'))
            """, ("app", applicationId), ("id", triggerId));
        return await command.ExecuteScalarAsync(token) is true;
    }

    private async Task<bool> SchedulerTriggerIdentityMatchesAsync(DbConnection connection, DbTransaction transaction,
        Guid applicationId, Guid triggerId, long revision, ManagementSchedulerExecutionIdentity identity, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT identity_body FROM {Table("scheduler_trigger_revision")}
            WHERE application_id=@app AND trigger_id=@id AND revision=@revision
            """, ("app", applicationId), ("id", triggerId), ("revision", revision));
        return await command.ExecuteScalarAsync(token) is byte[] body
            && body.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(identity, Json));
    }

    private static byte[] SchedulerAdoptionBody(IReadOnlyList<SchedulerSettingsCapture> references)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(references.Select(item => new
        {
            item.Selection,
            item.BindingId,
            item.Sha256,
            item.Adoption,
            item.LocalCalendar
        }).ToArray(), Json);
        if (body.Length > 16384)
        {
            throw new ManagementBackendException("management.scheduler.settings_too_large");
        }
        return body;
    }

    private async Task<bool> FinalizeSchedulerAdoptionAsync(DbConnection connection, DbTransaction transaction,
        string kind, Guid applicationId, Guid objectId, long revision, IReadOnlyList<SchedulerSettingsCapture> references,
        ManagementSchedulerCatalogState catalog, CancellationToken token)
    {
        string table = kind == "task" ? "scheduler_task_revision" : "scheduler_trigger_revision";
        string idColumn = kind == "task" ? "task_id" : "trigger_id";
        bool finalized;
        int previousBytes;
        await using (DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT adoption_finalized,octet_length(adoption_body) FROM {Table(table)}
            WHERE application_id=@app AND {idColumn}=@id AND revision=@revision FOR UPDATE
            """, ("app", applicationId), ("id", objectId), ("revision", revision)))
        await using (DbDataReader reader = await command.ExecuteReaderAsync(token))
        {
            if (!await reader.ReadAsync(token))
            {
                throw new ManagementSchemaException("The captured scheduler revision is missing.");
            }
            finalized = reader.GetBoolean(0);
            previousBytes = reader.GetInt32(1);
        }
        if (finalized)
        {
            return true;
        }
        // The first promotion seals the complete actual proof once. Later revalidation checks
        // current native adoption afresh without rewriting the retained original acceptance.
        byte[] body = SchedulerAdoptionBody(references);
        long delta = body.LongLength - previousBytes;
        if (delta > catalog.QuotaBytes!.Value - catalog.UsedBytes)
        {
            return false;
        }
        await ExecuteSchedulerAsync(connection, transaction, $"""
            UPDATE {Table(table)} SET adoption_body=@body,adoption_finalized=true,logical_bytes=logical_bytes+@delta
            WHERE application_id=@app AND {idColumn}=@id AND revision=@revision
            """, token, ("body", body), ("delta", delta), ("app", applicationId), ("id", objectId), ("revision", revision));
        if (delta != 0)
        {
            await ChargeSchedulerAsync(connection, transaction, delta, token);
        }
        return true;
    }
}
