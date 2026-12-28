using System.Data.Common;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    // Called inside RM08's existing original context, while its Configuration catalog lock is still held.
    // Future event admission takes Scheduler after Configuration, then resolves the exact event before task selection.
    // Calendar production can take its cursor after Scheduler and before that event; no later path takes Configuration.
    private async Task MarkSchedulerConfigurationChangedAsync(DbConnection connection, DbTransaction transaction,
        string? bindingId, CancellationToken token)
    {
        await using (DbCommand scheduler = ManagementSql.Command(connection, transaction,
            $"SELECT catalog_id FROM {Table("scheduler_catalog")} WHERE singleton=true FOR UPDATE"))
        {
            await scheduler.ExecuteScalarAsync(token);
        }
        await ExecuteSchedulerAsync(connection, transaction, $"""
            UPDATE {Table("scheduler_task")} t SET revalidation_required=true
            WHERE @binding IS NULL OR EXISTS(SELECT 1 FROM {Table("scheduler_settings_reference")} r
                WHERE r.owner_kind='task' AND r.application_id=t.application_id AND r.object_id=t.task_id
                    AND r.revision=t.desired_revision AND r.binding_id=CAST(@binding AS uuid))
                OR EXISTS(SELECT 1 FROM {Table("scheduler_settings_reference")} r JOIN {Table("scheduler_trigger")} source
                    ON source.application_id=r.application_id AND source.trigger_id=r.object_id AND source.revision=r.revision
                    WHERE r.owner_kind='trigger' AND source.application_id=t.trigger_application_id AND source.trigger_id=t.trigger_id
                        AND r.binding_id=CAST(@binding AS uuid))
            """, token, ("binding", bindingId));
    }
}
