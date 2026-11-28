using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<SchedulerEffect> DecideSchedulerTriggerAsync(ILocalTransactionContext context, ManagementSchedulerTriggerInput input,
        ManagementSchedulerActor actor, ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSchedulerWire.EncodeRequest(input.Command, selected.WireLimits);
        Guid app = ManagementSql.Uuid(input.ApplicationId, nameof(input));
        Guid id = Guid.Parse(input.Command.TriggerId);
        return SchedulerWriteAsync(context, selected, async (connection, transaction, catalog, token) =>
        {
            ManagementSchedulerTrigger? before = await ReadSchedulerTriggerRowAsync(connection, transaction, app, id, true, token);
            if (input.Create ? before is not null || input.IfMatch != "*" : before is null || before.ETag != input.IfMatch)
            {
                return SchedulerEffect.Reject("management.scheduler.precondition_failed", before?.ETag);
            }
            if (before?.State == "retired")
            {
                return SchedulerEffect.Reject("management.scheduler.retired", before.ETag);
            }
            ManagementApplication? application = await ReadSchedulerApplicationRowAsync(connection, transaction, app, token);
            ManagementCapabilityDefinition? provider = await ReadSchedulerDefinitionRowAsync(connection, transaction, input.Command.Definition.Provider, token);
            if (application is null || provider is null || provider.Key.Kind != "triggerProvider"
                || provider.Key.OwnerApplication != application.Application || !provider.IsSupported
                || !provider.DeclaresOperation(input.Create ? "createConfigured" : "configure"))
            {
                return SchedulerEffect.Reject("management.scheduler.provider_unavailable");
            }
            ManagementSchedulerExecutionIdentity? identity = selected.FindBinding(application.Application, application.Environment);
            if (before is not null && await SchedulerSourceChangeBlockedAsync(connection, transaction, app, id,
                before, input.Command.Definition, identity, token))
            {
                return SchedulerEffect.Reject("management.scheduler.active_binding_conflict", before.ETag);
            }
            SchedulerSettingsCapture? settings = null;
            if (input.Command.Definition.Configuration is { } selection)
            {
                if (identity is null)
                {
                    return SchedulerEffect.Reject("management.scheduler.identity_unsupported");
                }
                try
                {
                    settings = await ReadSchedulerSettingsAsync(connection, transaction, selection, application, identity, provider.ConfigurationContract, token,
                        provider.Key, input.Command.Definition.Enabled);
                }
                catch (ConfigurationReferenceException error)
                {
                    return SchedulerEffect.Reject(error.Code);
                }
            }
            else if (provider.ConfigurationContract is not null)
            {
                return SchedulerEffect.Reject("management.scheduler.configuration_required");
            }
            if (before is null && !await SchedulerCountAvailableAsync(connection, transaction, "scheduler_trigger", ManagementSchedulerLimits.MaximumTriggers, token))
            {
                return SchedulerEffect.Reject("management.scheduler.capacity_exceeded");
            }
            if (before is not null && (long.Parse(before.Revision, CultureInfo.InvariantCulture) == long.MaxValue
                || SchedulerETagRevision(before.ETag, "trigger") == long.MaxValue))
            {
                return SchedulerEffect.Reject("management.scheduler.revision_exhausted", before.ETag);
            }
            long revision = before is null ? 1 : long.Parse(before.Revision, CultureInfo.InvariantCulture) + 1;
            long change = before is null ? 1 : SchedulerETagRevision(before.ETag, "trigger") + 1;
            string state = !input.Command.Definition.Enabled ? "disabled" : identity is null || settings is not null && !settings.HasAcceptedOwner ? "pending" : "enabled";
            string now = await SchedulerNowAsync(connection, transaction, token);
            var value = new ManagementSchedulerTrigger(input.ApplicationId, id.ToString("D"), revision.ToString(CultureInfo.InvariantCulture),
                SchedulerETag("trigger", change), input.Command.Definition, state, actor, now,
                WaitingReason: state == "pending" ? identity is null ? "identity_unsupported" : "owner_adoption_pending" : null);
            byte[] body = ManagementSchedulerWire.EncodeResponse(value, selected.WireLimits);
            byte[]? identityBody = identity is null ? null : JsonSerializer.SerializeToUtf8Bytes(identity, Json);
            SchedulerSettingsCapture[] references = settings is null ? [] : [settings];
            long bytes = checked(body.LongLength + (identityBody?.LongLength ?? 0) + 256 + SchedulerReferenceBytes(references) + (before is null ? 128 : 0));
            if (bytes > catalog.QuotaBytes!.Value - catalog.UsedBytes)
            {
                return SchedulerEffect.Reject("management.scheduler.capacity_exceeded");
            }
            SchedulerCalendarControl calendar = await PrepareSchedulerCalendarControlAsync(connection, transaction,
                input.ApplicationId, input.Command.TriggerId, revision, change, input.Command.Definition.Provider,
                state, settings?.Payload, selected, catalog, now, bytes, token);
            if (calendar.Code is { } calendarCode)
            {
                return SchedulerEffect.Reject(calendarCode, before?.ETag);
            }
            await ExecuteSchedulerAsync(connection, transaction, $"""
                INSERT INTO {Table("scheduler_trigger")}(application_id,trigger_id,revision,change_revision,state) VALUES(@app,@id,@revision,@change,@state)
                ON CONFLICT(application_id,trigger_id) DO UPDATE SET revision=EXCLUDED.revision,change_revision=EXCLUDED.change_revision,state=EXCLUDED.state
                """, token, ("app", app), ("id", id), ("revision", revision), ("change", change), ("state", state));
            await ExecuteSchedulerAsync(connection, transaction, $"""
                INSERT INTO {Table("scheduler_trigger_revision")}(application_id,trigger_id,revision,definition_key,body,identity_body,
                    adoption_body,adoption_finalized,logical_bytes)
                VALUES(@app,@id,@revision,@key,@body,@identity,@adoption,@finalized,@bytes)
                """, token, ("app", app), ("id", id), ("revision", revision),
                ("key", SchedulerDefinitionPosition(value.Definition.Provider)), ("body", body), ("identity", identityBody),
                ("adoption", SchedulerAdoptionBody(references)), ("finalized", state == "enabled"), ("bytes", bytes - (before is null ? 128 : 0)));
            await InstallSchedulerReferencesAsync(connection, transaction, "trigger", app, id, revision, references, token);
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_task")} SET revalidation_required=true
                WHERE trigger_application_id=@app AND trigger_id=@id
                """, token, ("app", app), ("id", id));
            await ChargeSchedulerAsync(connection, transaction, bytes, token);
            await PersistSchedulerCalendarControlAsync(connection, transaction, calendar, token);
            return new(new(1, input.Create ? "triggerCreated" : "triggerUpdated", "applied", "management.scheduler.trigger_written", now,
                input.ApplicationId, id.ToString("D"), revision.ToString(CultureInfo.InvariantCulture), value.ETag), PreviousETag: before?.ETag);
        }, cancellationToken);
    }

    internal Task<SchedulerEffect> DecideSchedulerTaskAsync(ILocalTransactionContext context, ManagementSchedulerTaskInput input,
        ManagementSchedulerActor actor, ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSchedulerWire.EncodeRequest(input.Command, selected.WireLimits);
        Guid app = ManagementSql.Uuid(input.ApplicationId, nameof(input));
        Guid id = Guid.Parse(input.Command.TaskId);
        return SchedulerWriteAsync(context, selected, async (connection, transaction, catalog, token) =>
        {
            SchedulerTaskRow? before = await ReadSchedulerTaskRowAsync(connection, transaction, app, id, true, token);
            if (input.Create ? before is not null || input.IfMatch != "*" : before is null || before.Value.ETag != input.IfMatch)
            {
                return SchedulerEffect.Reject("management.scheduler.precondition_failed", before?.Value.ETag);
            }
            if (before?.State == "retired")
            {
                return SchedulerEffect.Reject("management.scheduler.retired", before.Value.ETag);
            }
            SchedulerTaskValidation validation = await ValidateSchedulerTaskAsync(connection, transaction, app,
                input.Command.Definition, selected, before?.Value.ETag, token);
            if (!await SchedulerCalendarTaskAssociationAllowedAsync(connection, transaction, input.ApplicationId,
                input.Command.TaskId, input.Command.Definition.Trigger, token))
            {
                return SchedulerEffect.Reject("management.scheduler.fixed_delay_task_conflict", before?.Value.ETag);
            }
            if (validation.Job is null || validation.Trigger is null || validation.Identity is null
                || !validation.Settings.Any(item => item.Selection == input.Command.Definition.JobConfiguration))
            {
                return SchedulerEffect.Reject(validation.Preview.Issues.FirstOrDefault()?.Code ?? "management.scheduler.configuration_unavailable");
            }
            if (input.Command.ExpectedTriggerETag != validation.Trigger.ETag || input.Command.PreviewDigest != validation.Preview.DraftDigest)
            {
                return SchedulerEffect.Reject("management.scheduler.preview_stale", before?.Value.ETag);
            }
            if (before is null && !await SchedulerCountAvailableAsync(connection, transaction, "scheduler_task", ManagementSchedulerLimits.MaximumTasks, token))
            {
                return SchedulerEffect.Reject("management.scheduler.capacity_exceeded");
            }
            if (before is not null && (long.Parse(before.Value.DesiredRevision, CultureInfo.InvariantCulture) == long.MaxValue
                || before.ChangeRevision == long.MaxValue))
            {
                return SchedulerEffect.Reject("management.scheduler.revision_exhausted", before.Value.ETag);
            }
            long revision = before is null ? 1 : long.Parse(before.Value.DesiredRevision, CultureInfo.InvariantCulture) + 1;
            long change = before is null ? 1 : before.ChangeRevision + 1;
            string now = await SchedulerNowAsync(connection, transaction, token);
            var snapshot = new ManagementSchedulerTaskSnapshot(revision.ToString(CultureInfo.InvariantCulture), input.Command.Definition, actor, now);
            byte[] body = ManagementSchedulerWire.EncodeResponse(snapshot, selected.WireLimits);
            long activeBytes = !snapshot.Definition.Enabled || before?.Value.ActiveSnapshot is null ? 0
                : ManagementSchedulerWire.EncodeResponse(before.Value.ActiveSnapshot, selected.WireLimits).LongLength;
            if (body.LongLength + activeBytes + 1024 > SchedulerPageBudget)
            {
                return SchedulerEffect.Reject("management.scheduler.response_too_large");
            }
            byte[] identity = JsonSerializer.SerializeToUtf8Bytes(validation.Identity, Json);
            long bytes = checked(body.LongLength + identity.LongLength + 256 + SchedulerReferenceBytes(validation.Settings) + (before is null ? 128 : 0));
            if (bytes > catalog.QuotaBytes!.Value - catalog.UsedBytes)
            {
                return SchedulerEffect.Reject("management.scheduler.capacity_exceeded");
            }
            bool disabled = !snapshot.Definition.Enabled;
            await ExecuteSchedulerAsync(connection, transaction, $"""
                INSERT INTO {Table("scheduler_task")}(application_id,task_id,desired_revision,active_revision,change_revision,state,
                    trigger_application_id,trigger_id,revalidation_required)
                VALUES(@app,@id,@revision,NULL,@change,@state,@source,@trigger,true)
                ON CONFLICT(application_id,task_id) DO UPDATE SET desired_revision=EXCLUDED.desired_revision,
                    active_revision=CASE WHEN @disabled THEN NULL ELSE {Table("scheduler_task")}.active_revision END,
                    change_revision=EXCLUDED.change_revision,state=EXCLUDED.state,trigger_application_id=EXCLUDED.trigger_application_id,
                    trigger_id=EXCLUDED.trigger_id,revalidation_required=true
                """, token, ("app", app), ("id", id), ("revision", revision), ("change", change), ("state", disabled ? "disabled" : "pending"),
                ("source", Guid.Parse(snapshot.Definition.Trigger.ApplicationId)), ("trigger", Guid.Parse(snapshot.Definition.Trigger.TriggerId)), ("disabled", disabled));
            await ExecuteSchedulerAsync(connection, transaction, $"""
                INSERT INTO {Table("scheduler_task_revision")}(application_id,task_id,revision,trigger_application_id,trigger_id,
                    definition_key,body,identity_body,
                    trigger_revision,validation_digest,adoption_body,adoption_finalized,logical_bytes)
                VALUES(@app,@id,@revision,@source,@source_id,@key,@body,@identity,@trigger,@digest,@adoption,false,@bytes)
                """, token, ("app", app), ("id", id), ("revision", revision), ("key", SchedulerDefinitionPosition(snapshot.Definition.Job)),
                ("body", body), ("identity", identity), ("trigger", long.Parse(validation.Trigger.Revision, CultureInfo.InvariantCulture)),
                ("source", Guid.Parse(snapshot.Definition.Trigger.ApplicationId)), ("source_id", Guid.Parse(snapshot.Definition.Trigger.TriggerId)),
                ("digest", validation.Preview.DraftDigest), ("adoption", SchedulerAdoptionBody(validation.Settings)),
                ("bytes", bytes - (before is null ? 128 : 0)));
            await InstallSchedulerReferencesAsync(connection, transaction, "task", app, id, revision, validation.Settings, token);
            await ChargeSchedulerAsync(connection, transaction, bytes, token);
            return new(new(1, input.Create ? "taskCreated" : "taskUpdated", "applied", "management.scheduler.task_written", now,
                input.ApplicationId, id.ToString("D"), snapshot.Revision, SchedulerETag("task", change)), PreviousETag: before?.Value.ETag);
        }, cancellationToken);
    }

    private async Task<SchedulerEffect> SchedulerWriteAsync(ILocalTransactionContext context, ManagementSchedulerOptions selected,
        Func<DbConnection, DbTransaction, ManagementSchedulerCatalogState, CancellationToken, Task<SchedulerEffect>> action,
        CancellationToken cancellationToken)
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
            return await action(connection, transaction, catalog, token);
        }, cancellationToken);
    }

    private async Task<bool> SchedulerCountAvailableAsync(DbConnection connection, DbTransaction transaction, string table, int maximum,
        CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"SELECT count(*) FROM {Table(table)}");
        return (long)(await command.ExecuteScalarAsync(token))! < maximum;
    }

    private static async Task<string> SchedulerNowAsync(DbConnection connection, DbTransaction transaction, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, "SELECT clock_timestamp()");
        return ManagementSql.Timestamp((DateTime)(await command.ExecuteScalarAsync(token))!);
    }

    private Task ChargeSchedulerAsync(DbConnection connection, DbTransaction transaction, long bytes, CancellationToken token)
        => ExecuteSchedulerAsync(connection, transaction, $"UPDATE {Table("scheduler_catalog")} SET used_bytes=used_bytes+@bytes WHERE singleton=true",
            token, ("bytes", bytes));

    private static long SchedulerReferenceBytes(IReadOnlyList<SchedulerSettingsCapture> references)
        => checked(128L * references.Select(item => item.Selection.ReleaseId).Distinct(StringComparer.Ordinal).Count()
            + SchedulerAdoptionBody(references).LongLength);

    private async Task InstallSchedulerReferencesAsync(DbConnection connection, DbTransaction transaction, string kind,
        Guid app, Guid id, long revision, IReadOnlyList<SchedulerSettingsCapture> references, CancellationToken token)
    {
        foreach (SchedulerSettingsCapture reference in references.DistinctBy(item => item.Selection.ReleaseId))
        {
            await ExecuteSchedulerAsync(connection, transaction, $"""
                INSERT INTO {Table("scheduler_settings_reference")}(owner_kind,application_id,object_id,revision,binding_id,
                    assignment_generation,release_id) VALUES(@kind,@app,@id,@revision,@binding,@generation,@release)
                """, token, ("kind", kind), ("app", app), ("id", id), ("revision", revision),
                ("binding", Guid.Parse(reference.BindingId)), ("generation", long.Parse(reference.Selection.AssignmentGeneration, CultureInfo.InvariantCulture)),
                ("release", Guid.Parse(reference.Selection.ReleaseId)));
        }
        // Ordinary Task/Trigger history retains detached native facts, not an indefinite FK pin
        // on old telemetry. Run/attempt responsibility may acquire explicit references in160.
    }
}
