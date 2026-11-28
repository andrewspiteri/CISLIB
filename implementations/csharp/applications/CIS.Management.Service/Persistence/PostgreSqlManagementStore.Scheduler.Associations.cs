using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Scheduler;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal async Task<SchedulerAssociationTargets?> ReadSchedulerAssociationsAsync(ILocalTransactionContext context,
        ManagementApplication application, ManagementSchedulerOperationInput input, bool trigger,
        ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSql.RequireContext(context);
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, cancellationToken);
        }
        return await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, token);
            RequireSchedulerCatalog(catalog, selected);
            ManagementApplication? actual = await ReadSchedulerApplicationRowAsync(connection, transaction, Guid.Parse(input.ApplicationId), token);
            if (actual is null || actual.ApplicationId != application.ApplicationId || actual.Application != application.Application
                || actual.Environment != application.Environment)
            {
                return null;
            }
            if (input.State is { Intent: "disable" or "retire" })
            {
                return new SchedulerAssociationTargets(null, null, null, []);
            }
            if (!trigger)
            {
                ManagementSchedulerTaskDraft? draft = input.Task?.Definition;
                if (draft is null)
                {
                    draft = (await ReadSchedulerTaskRowAsync(connection, transaction, Guid.Parse(actual.ApplicationId),
                        Guid.Parse(input.ObjectId), true, token))?.Value.Definition;
                }
                return draft is null ? null : await ReadSchedulerTaskAssociationsAsync(connection, transaction, actual, draft, token);
            }
            ManagementSchedulerTriggerDraft? source = input.Trigger?.Definition;
            if (source is null)
            {
                source = (await ReadSchedulerTriggerRowAsync(connection, transaction, Guid.Parse(actual.ApplicationId),
                    Guid.Parse(input.ObjectId), true, token))?.Definition;
            }
            if (source is null || source.Provider.OwnerApplication != actual.Application)
            {
                return null;
            }
            if (source.Configuration is null)
            {
                return new SchedulerAssociationTargets(null, null, null, []);
            }
            SchedulerBindingAuthority? binding = await ReadSchedulerBindingAuthorityAsync(connection, transaction,
                actual, source.Configuration, token);
            return binding is null ? null : new SchedulerAssociationTargets(null, null, null, [binding]);
        }, cancellationToken);
    }

    private async Task<SchedulerAssociationTargets?> ReadSchedulerTaskAssociationsAsync(DbConnection connection,
        DbTransaction transaction, ManagementApplication application, ManagementSchedulerTaskDraft draft, CancellationToken token)
    {
        if (draft.Job.OwnerApplication != application.Application)
        {
            return null;
        }
        ManagementApplication? sourceApplication = await ReadSchedulerApplicationRowAsync(connection, transaction,
            Guid.Parse(draft.Trigger.ApplicationId), token);
        ManagementSchedulerTrigger? source = await ReadSchedulerTriggerRowAsync(connection, transaction,
            Guid.Parse(draft.Trigger.ApplicationId), Guid.Parse(draft.Trigger.TriggerId), false, token);
        if (sourceApplication is null || sourceApplication.Environment != application.Environment || source is null)
        {
            return null;
        }
        SchedulerBindingAuthority? jobBinding = await ReadSchedulerBindingAuthorityAsync(connection, transaction,
            application, draft.JobConfiguration, token);
        if (jobBinding is null)
        {
            return null;
        }
        var bindings = new List<SchedulerBindingAuthority> { jobBinding };
        // Authorization and capture use exactly the same effective source selection while
        // the original owner's Configuration and Scheduler catalog locks remain held.
        ManagementSchedulerSettingsSelection? sourceSelection = draft.TriggerConfiguration ?? source.Definition.Configuration;
        if (sourceSelection is not null)
        {
            SchedulerBindingAuthority? sourceBinding = await ReadSchedulerBindingAuthorityAsync(connection, transaction,
                sourceApplication, sourceSelection, token);
            if (sourceBinding is null)
            {
                return null;
            }
            if (!bindings.Any(binding => binding.BindingId == sourceBinding.BindingId))
            {
                bindings.Add(sourceBinding);
            }
        }
        return new(source.ApplicationId, source.TriggerId, application.ApplicationId, bindings.AsReadOnly());
    }

    private async Task<SchedulerBindingAuthority?> ReadSchedulerBindingAuthorityAsync(DbConnection connection,
        DbTransaction transaction, ManagementApplication application, ManagementSchedulerSettingsSelection selection, CancellationToken token)
    {
        if (selection.ApplicationId != application.ApplicationId)
        {
            return null;
        }
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT b.binding_id,b.application_id,b.predeployment_created,
                CASE WHEN b.predeployment_created THEN d.definition_body ELSE NULL END,
                CASE WHEN b.predeployment_created THEN d.definition_digest ELSE NULL END
            FROM {Table("configuration_binding")} b JOIN {Table("configuration_definition")} d ON d.definition_id=b.definition_id
            WHERE b.application_id=@app AND d.configuration_id=@configuration AND d.schema_version=@version AND b.enabled AND d.enabled
            """, ("app", Guid.Parse(application.ApplicationId)), ("configuration", selection.ConfigurationId),
            ("version", long.Parse(selection.SchemaVersion, CultureInfo.InvariantCulture)));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }
        string? genericApplication = null;
        if (reader.GetBoolean(2))
        {
            ManagementConfigurationSchema definition = JsonSerializer.Deserialize<ManagementConfigurationSchema>(
                reader.GetFieldValue<byte[]>(3), ManagementConfigurationOptions.Json)
                ?? throw new ManagementSchemaException("The retained generic definition is invalid.");
            if (ManagementPredeploymentConfiguration.Matches(definition, reader.GetFieldValue<byte[]>(4)))
            {
                genericApplication = reader.GetGuid(1).ToString("D");
            }
        }
        return new(reader.GetGuid(0).ToString("D"), genericApplication);
    }
}
