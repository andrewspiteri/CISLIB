using System.Globalization;
using System.Text.Json;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<SchedulerEffect> ChangeSchedulerTaskStateAsync(ILocalTransactionContext context, ManagementSchedulerStateInput input,
        ManagementSchedulerActor actor, ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSchedulerWire.EncodeRequest(input.Command, selected.WireLimits);
        Guid app = ManagementSql.Uuid(input.ApplicationId, nameof(input));
        Guid id = ManagementSql.Uuid(input.ObjectId, nameof(input));
        return SchedulerWriteAsync(context, selected, async (connection, transaction, catalog, token) =>
        {
            SchedulerTaskRow? before = await ReadSchedulerTaskRowAsync(connection, transaction, app, id, true, token);
            if (before is null || before.Value.ETag != input.IfMatch)
            {
                return SchedulerEffect.Reject("management.scheduler.precondition_failed", before?.Value.ETag);
            }
            if (before.State == "retired" || before.ChangeRevision == long.MaxValue)
            {
                return SchedulerEffect.Reject("management.scheduler.retired_or_exhausted", before.Value.ETag);
            }
            string intent = input.Command.Intent;
            if (intent == "resume" || !ManagementSchedulerWire.IsStateIntent(intent, ManagementSchedulerStateTarget.Task))
            {
                return SchedulerEffect.Reject("management.scheduler.intent_unsupported", before.Value.ETag);
            }
            bool activate = intent == "activate";
            if (activate)
            {
                if (before.State == "disabled")
                {
                    return SchedulerEffect.Reject("management.scheduler.disabled", before.Value.ETag);
                }
                SchedulerTaskValidation validation = await ValidateSchedulerTaskAsync(connection, transaction, app,
                    before.Value.Definition, selected, before.Value.ETag, token);
                if (!validation.Preview.Valid)
                {
                    return SchedulerEffect.Reject(validation.Preview.Issues[0].Code, before.Value.ETag);
                }
                if (before.TriggerRevision != long.Parse(validation.Trigger!.Revision, CultureInfo.InvariantCulture)
                    || before.IdentityBody is null || !before.IdentityBody.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(validation.Identity, Json)))
                {
                    return SchedulerEffect.Reject("management.scheduler.capture_stale", before.Value.ETag);
                }
                var active = new ManagementSchedulerTaskSnapshot(before.Value.DesiredRevision, before.Value.Definition,
                    before.Value.ConfiguredBy, before.Value.ChangedAtUtc);
                if (2L * ManagementSchedulerWire.EncodeResponse(active, selected.WireLimits).Length + 1024 > SchedulerPageBudget)
                {
                    return SchedulerEffect.Reject("management.scheduler.response_too_large", before.Value.ETag);
                }
                try
                {
                    _ = ManagementSchedulerWire.EncodeResponse(before.Value with
                    {
                        ActiveRevision = before.Value.DesiredRevision,
                        ActiveSnapshot = active,
                        State = "active",
                        WaitingReason = null
                    }, selected.WireLimits);
                }
                catch (ArgumentException)
                {
                    return SchedulerEffect.Reject("management.scheduler.response_too_large", before.Value.ETag);
                }
                if (!await FinalizeSchedulerAdoptionAsync(connection, transaction, "task", app, id,
                    long.Parse(before.Value.DesiredRevision, CultureInfo.InvariantCulture), validation.Settings, catalog, token))
                {
                    return SchedulerEffect.Reject("management.scheduler.capacity_exceeded", before.Value.ETag);
                }
            }
            string state = intent switch
            {
                "disable" => "disabled",
                "retire" => "retired",
                "enable" => "pending",
                _ => "active"
            };
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_task")} SET change_revision=change_revision+1,state=@state,
                    active_revision=CASE WHEN @activate THEN desired_revision WHEN @clear THEN NULL ELSE active_revision END,
                    revalidation_required=NOT @activate WHERE application_id=@app AND task_id=@id
                """, token, ("state", state), ("activate", activate), ("clear", intent is "disable" or "retire"), ("app", app), ("id", id));
            string now = await SchedulerNowAsync(connection, transaction, token);
            return new(new(1, activate ? "taskActivated" : "taskStateChanged", "applied", "management.scheduler.task_state_changed", now,
                input.ApplicationId, input.ObjectId, before.Value.DesiredRevision, SchedulerETag("task", before.ChangeRevision + 1)),
                PreviousETag: before.Value.ETag);
        }, cancellationToken);
    }

    internal Task<SchedulerEffect> ChangeSchedulerTriggerStateAsync(ILocalTransactionContext context, ManagementSchedulerStateInput input,
        ManagementSchedulerActor actor, ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSchedulerWire.EncodeRequest(input.Command, selected.WireLimits);
        Guid app = ManagementSql.Uuid(input.ApplicationId, nameof(input));
        Guid id = ManagementSql.Uuid(input.ObjectId, nameof(input));
        return SchedulerWriteAsync(context, selected, async (connection, transaction, catalog, token) =>
        {
            ManagementSchedulerTrigger? before = await ReadSchedulerTriggerRowAsync(connection, transaction, app, id, true, token);
            if (before is null || before.ETag != input.IfMatch)
            {
                return SchedulerEffect.Reject("management.scheduler.precondition_failed", before?.ETag);
            }
            long change = SchedulerETagRevision(before.ETag, "trigger");
            if (before.State == "retired" || change == long.MaxValue)
            {
                return SchedulerEffect.Reject("management.scheduler.retired_or_exhausted", before.ETag);
            }
            if (input.Command.Intent is not ("enable" or "disable" or "retire"))
            {
                return SchedulerEffect.Reject("management.scheduler.intent_unsupported", before.ETag);
            }
            bool enable = input.Command.Intent == "enable";
            SchedulerSettingsCapture? settings = null;
            if (enable)
            {
                ManagementApplication? application = await ReadSchedulerApplicationRowAsync(connection, transaction, app, token);
                ManagementCapabilityDefinition? provider = await ReadSchedulerDefinitionRowAsync(connection, transaction, before.Definition.Provider, token);
                ManagementSchedulerExecutionIdentity? identity = application is null ? null : selected.FindBinding(application.Application, application.Environment);
                if (provider is null || identity is null || application is null || !provider.IsSupported)
                {
                    return SchedulerEffect.Reject("management.scheduler.provider_unavailable", before.ETag);
                }
                if (!await SchedulerTriggerIdentityMatchesAsync(connection, transaction, app, id,
                    long.Parse(before.Revision, CultureInfo.InvariantCulture), identity, token))
                {
                    return SchedulerEffect.Reject("management.scheduler.capture_stale", before.ETag);
                }
                if (before.Definition.Configuration is { } selection)
                {
                    try
                    {
                        settings = await ReadSchedulerSettingsAsync(connection, transaction, selection, application, identity, provider.ConfigurationContract, token, provider.Key);
                    }
                    catch (ConfigurationReferenceException error)
                    {
                        return SchedulerEffect.Reject(error.Code, before.ETag);
                    }
                }
            }
            string state = input.Command.Intent == "retire" ? "retired" : !enable ? "disabled" : settings is not null && !settings.HasAcceptedOwner ? "pending" : "enabled";
            string now = await SchedulerNowAsync(connection, transaction, token);
            SchedulerSourceCapture? captured = await ReadSchedulerAdmissionSourceAsync(connection, transaction, app, id,
                long.Parse(before.Revision, CultureInfo.InvariantCulture), token);
            long adoptionGrowth = captured is { Finalized: false }
                ? Math.Max(0, SchedulerAdoptionBody(settings is null ? [] : [settings]).LongLength - captured.AdoptionBody.LongLength) : 0;
            SchedulerCalendarControl calendar = await PrepareSchedulerCalendarControlAsync(connection, transaction,
                input.ApplicationId, input.ObjectId, long.Parse(before.Revision, CultureInfo.InvariantCulture), change + 1,
                before.Definition.Provider, state, settings?.Payload, selected, catalog, now, adoptionGrowth, token);
            if (calendar.Code is { } calendarCode)
            {
                return SchedulerEffect.Reject(calendarCode, before.ETag);
            }
            if (state == "enabled" && !await FinalizeSchedulerAdoptionAsync(connection, transaction, "trigger", app, id,
                long.Parse(before.Revision, CultureInfo.InvariantCulture), settings is null ? [] : [settings], catalog, token))
            {
                return SchedulerEffect.Reject("management.scheduler.capacity_exceeded", before.ETag);
            }
            await ExecuteSchedulerAsync(connection, transaction,
                $"UPDATE {Table("scheduler_trigger")} SET change_revision=change_revision+1,state=@state WHERE application_id=@app AND trigger_id=@id",
                token, ("state", state), ("app", app), ("id", id));
            await PersistSchedulerCalendarControlAsync(connection, transaction, calendar, token);
            await ExecuteSchedulerAsync(connection, transaction,
                $"UPDATE {Table("scheduler_task")} SET revalidation_required=true WHERE trigger_application_id=@app AND trigger_id=@id",
                token, ("app", app), ("id", id));
            return new(new(1, "triggerStateChanged", "applied", "management.scheduler.trigger_state_changed", now,
                input.ApplicationId, input.ObjectId, before.Revision, SchedulerETag("trigger", change + 1)), PreviousETag: before.ETag);
        }, cancellationToken);
    }
}
