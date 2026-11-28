using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    private sealed record SchedulerSourceCapture(ManagementSchedulerTrigger Trigger, string CurrentState,
        byte[]? IdentityBody, byte[] AdoptionBody, bool Finalized);

    private sealed record SchedulerActiveTaskCapture(Guid ApplicationId, Guid TaskId, long Revision,
        ManagementSchedulerTaskSnapshot Snapshot, byte[] IdentityBody, byte[] AdoptionBody,
        Guid TriggerApplicationId, Guid TriggerId, long TriggerRevision);

    private sealed record SchedulerSealedAdoption(ManagementSchedulerSettingsSelection Selection,
        string BindingId, string Sha256, SchedulerOwnerAdoption? Adoption, SchedulerLocalCalendarAdoption? LocalCalendar = null);

    private async Task<SchedulerRetainedEvent?> ReadSchedulerRetainedEventAsync(DbConnection connection,
        DbTransaction transaction, Guid applicationId, Guid triggerId, Guid eventId, CancellationToken token, string eventScope = "")
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT semantic_digest,receipt_body,trigger_revision,receipt_targets FROM {Table("scheduler_event")}
            WHERE application_id=@app AND trigger_id=@trigger AND event_id=@event AND event_scope=@scope FOR UPDATE
            """, ("app", applicationId), ("trigger", triggerId), ("event", eventId), ("scope", eventScope));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }
        ManagementSchedulerEventReceipt receipt = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerEventReceipt>(
            reader.GetFieldValue<byte[]>(1)) ?? throw new ManagementSchemaException("The original scheduler receipt is unreadable.");
        if (receipt.ApplicationId != applicationId.ToString("D") || receipt.TriggerId != triggerId.ToString("D")
            || receipt.EventId != eventId.ToString("D") || receipt.RunIds is null || receipt.RunCount != receipt.RunIds.Count)
        {
            throw new ManagementSchemaException("The original scheduler receipt does not agree with its retained identity.");
        }
        return new(reader.GetFieldValue<byte[]>(0), receipt, reader.GetInt64(2),
            DecodeSchedulerReceiptTargets(reader.GetFieldValue<byte[]>(3), receipt));
    }

    private static IReadOnlyList<SchedulerReceiptTarget> DecodeSchedulerReceiptTargets(byte[] body,
        ManagementSchedulerEventReceipt receipt)
    {
        using JsonDocument document = ReadSchedulerReceiptTargetsDocument(body);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > ManagementSchedulerLimits.MaximumFanout
            || receipt.RunIds is null || root.GetArrayLength() != receipt.RunIds.Count || receipt.RunCount != root.GetArrayLength())
        {
            throw new ManagementSchemaException("The protected scheduler receipt lost its complete target set.");
        }
        var targets = new List<SchedulerReceiptTarget>();
        var taskIds = new HashSet<(string ApplicationId, string TaskId)>();
        foreach (JsonElement target in root.EnumerateArray())
        {
            if (target.ValueKind != JsonValueKind.Object || target.EnumerateObject().Count() != 3
                || !target.TryGetProperty("runId", out JsonElement run) || run.ValueKind != JsonValueKind.String
                || !target.TryGetProperty("applicationId", out JsonElement application) || application.ValueKind != JsonValueKind.String
                || !target.TryGetProperty("taskId", out JsonElement task) || task.ValueKind != JsonValueKind.String)
            {
                throw new ManagementSchemaException("A protected scheduler receipt target has invalid shape.");
            }
            string runId = run.GetString()!;
            string applicationId = application.GetString()!;
            string taskId = task.GetString()!;
            if (!ManagementWire.IsUuid(runId) || !ManagementWire.IsUuid(applicationId) || !ManagementWire.IsUuid(taskId)
                || runId != receipt.RunIds[targets.Count] || !taskIds.Add((applicationId, taskId)))
            {
                throw new ManagementSchemaException("A protected scheduler receipt target conflicts with its original run set.");
            }
            targets.Add(new(runId, applicationId, taskId));
        }
        return targets.AsReadOnly();
    }

    private static JsonDocument ReadSchedulerReceiptTargetsDocument(byte[] body)
    {
        if (body.Length > 16384)
        {
            throw new ManagementSchemaException("The protected scheduler receipt targets exceed their byte bound.");
        }
        try
        {
            _ = new UTF8Encoding(false, true).GetCharCount(body);
            // Tuple validation requires exactly the three distinct decoded names below. A
            // duplicate (including an escaped alias) necessarily omits a required member and
            // fails that closed shape; no permissive JSON deserializer chooses a winning value.
            return JsonDocument.Parse(body, new JsonDocumentOptions
            {
                MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth
            });
        }
        catch (Exception error) when (error is DecoderFallbackException or JsonException)
        {
            throw new ManagementSchemaException("The protected scheduler receipt targets are unreadable.");
        }
    }

    private async Task<SchedulerSourceCapture?> ReadSchedulerAdmissionSourceAsync(DbConnection connection,
        DbTransaction transaction, Guid applicationId, Guid triggerId, long? revision, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT v.body,t.state,v.identity_body,v.adoption_body,v.adoption_finalized
            FROM {Table("scheduler_trigger")} t JOIN {Table("scheduler_trigger_revision")} v
                ON v.application_id=t.application_id AND v.trigger_id=t.trigger_id
                    AND v.revision=COALESCE(CAST(@revision AS bigint),t.revision)
            WHERE t.application_id=@app AND t.trigger_id=@trigger FOR UPDATE OF t
            """, ("app", applicationId), ("trigger", triggerId), ("revision", revision));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? new(DecodeSchedulerTrigger(reader.GetFieldValue<byte[]>(0)), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<byte[]>(2), reader.GetFieldValue<byte[]>(3), reader.GetBoolean(4)) : null;
    }

    private async Task<IReadOnlyList<SchedulerActiveTaskCapture>> ReadSchedulerAdmissionTasksAsync(DbConnection connection,
        DbTransaction transaction, Guid applicationId, Guid triggerId, string? manualTaskId, CancellationToken token,
        Guid? manualApplicationId = null)
    {
        var tasks = new List<SchedulerActiveTaskCapture>();
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT t.application_id,t.task_id,a.revision,a.body,a.identity_body,a.adoption_body,
                a.trigger_application_id,a.trigger_id,a.trigger_revision
            FROM {Table("scheduler_task")} t JOIN {Table("scheduler_task_revision")} a
                ON a.application_id=t.application_id AND a.task_id=t.task_id AND a.revision=t.active_revision
            WHERE a.trigger_application_id=@app AND a.trigger_id=@trigger AND a.adoption_finalized
                AND t.state NOT IN ('disabled','retired')
                AND (CAST(@manual AS uuid) IS NULL OR t.task_id=CAST(@manual AS uuid)
                    AND t.application_id=CAST(@manual_app AS uuid))
            ORDER BY t.application_id,t.task_id LIMIT @take FOR UPDATE OF t
            """, ("app", applicationId), ("trigger", triggerId),
            ("manual", manualTaskId is null ? null : Guid.Parse(manualTaskId)),
            ("manual_app", manualApplicationId), ("take", ManagementSchedulerLimits.MaximumFanout + 1));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            ManagementSchedulerTaskSnapshot snapshot = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerTaskSnapshot>(reader.GetFieldValue<byte[]>(3))
                ?? throw new ManagementSchemaException("An active scheduler task is unreadable.");
            if (reader.IsDBNull(4) || snapshot.Revision != reader.GetInt64(2).ToString(CultureInfo.InvariantCulture))
            {
                throw new ManagementSchemaException("An active scheduler task has no complete immutable identity.");
            }
            tasks.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2), snapshot, reader.GetFieldValue<byte[]>(4),
                reader.GetFieldValue<byte[]>(5), reader.GetGuid(6), reader.GetGuid(7), reader.GetInt64(8)));
        }
        return tasks.AsReadOnly();
    }

    private async Task<ManagementSchedulerRunCapsule?> BuildSchedulerAdmissionCapsuleAsync(DbConnection connection,
        DbTransaction transaction, SchedulerActiveTaskCapture task, SchedulerEventAdmissionInput input,
        ManagementApplication sourceApplication, ManagementSchedulerOptions selected, string now, CancellationToken token)
    {
        ManagementSchedulerTaskDraft draft = task.Snapshot.Definition;
        ManagementApplication? target = await ReadSchedulerApplicationRowAsync(connection, transaction, task.ApplicationId, token);
        SchedulerSourceCapture? source = await ReadSchedulerAdmissionSourceAsync(connection, transaction,
            task.TriggerApplicationId, task.TriggerId, task.TriggerRevision, token);
        ManagementCapabilityDefinition? job = await ReadSchedulerDefinitionRowAsync(connection, transaction, draft.Job, token);
        ManagementCapabilityDefinition? provider = source is null ? null : await ReadSchedulerDefinitionRowAsync(connection,
            transaction, source.Trigger.Definition.Provider, token);
        ManagementSchedulerExecutionIdentity? identity = JsonSerializer.Deserialize<ManagementSchedulerExecutionIdentity>(task.IdentityBody, Json);
        ManagementSchedulerExecutionIdentity? sourceIdentity = source?.IdentityBody is null ? null
            : JsonSerializer.Deserialize<ManagementSchedulerExecutionIdentity>(source.IdentityBody, Json);
        if (target is null || source is null || !source.Finalized || source.CurrentState != "enabled"
            || target.Environment != sourceApplication.Environment || draft.Job.OwnerApplication != target.Application
            || draft.Trigger.ApplicationId != task.TriggerApplicationId.ToString("D") || draft.Trigger.TriggerId != task.TriggerId.ToString("D")
            || identity is null || identity != selected.FindBinding(target.Application, target.Environment)
            || sourceIdentity is null || sourceIdentity != selected.FindBinding(sourceApplication.Application, sourceApplication.Environment)
            || job is null || !job.IsSupported || provider is null || !provider.IsSupported
            || job.InputContract is null || job.ExecutionSupport is not { OperationName: not null } support
            || !support.SupportedStarts.Contains(support.CurrentContract)
            || input.ManualTaskId is null && provider.EventContract != input.Command.Contract
            || input.ManualTaskId is not null && !job.DeclaresOperation("manual")
            || draft.TriggerConfiguration is not null && draft.TriggerConfiguration != source.Trigger.Definition.Configuration)
        {
            return null;
        }
        SchedulerMappedInvocation? mapped;
        bool mappingValid = input.ManualTaskId is null
            ? ManagementSchedulerAdmissionMapper.TryMap(draft, job, provider, input.Command, out mapped, out _)
            : ManagementSchedulerAdmissionMapper.TryMapManual(draft, job, provider, out mapped, out _);
        if (!mappingValid || mapped is null)
        {
            return null;
        }
        ManagementSchedulerCapturedSettings jobSettings = await ReadSchedulerCapturedSettingsAsync(connection, transaction,
            draft.JobConfiguration, task.AdoptionBody, identity, job.ConfigurationContract, token);
        ManagementSchedulerSettingsSelection? triggerSelection = draft.TriggerConfiguration ?? source.Trigger.Definition.Configuration;
        ManagementSchedulerCapturedSettings? triggerSettings = triggerSelection is null ? null
            : await ReadSchedulerCapturedSettingsAsync(connection, transaction, triggerSelection, task.AdoptionBody,
                sourceIdentity, provider.ConfigurationContract, token, provider.Key);
        Guid runId = Guid.NewGuid();
        // Operations scope is the captured logical Job execution scope, not the independently
        // bounded business resource. The selected worker resolver binds that full resource from
        // this execution context; scope text alone grants no resource authority.
        var operation = new MessageOperationReference(support.OperationName, draft.Job.ExecutionScope, runId.ToString("D"));
        var envelope = new MessageEnvelope(Guid.NewGuid(), MessageKind.Command, job.InputContract,
            sourceApplication.Application, sourceApplication.Environment, DateTimeOffset.Parse(now, CultureInfo.InvariantCulture),
            Encoding.UTF8.GetBytes(mapped.InputJson), operation: operation, correlationId: input.Command.CorrelationId,
            causationId: input.Command.CausationId is null ? null : Guid.Parse(input.Command.CausationId));
        string encoded = Encoding.UTF8.GetString(MessageWire.Encode(envelope,
            new MessagingLimits(ManagementSchedulerLimits.MaximumPayloadBytes, ManagementSchedulerLimits.MaximumJsonDepth)).CopyBytes());
        // A result summary never supplies an Operations result contract. Capture only the
        // independently declared typed original result; legacy omission remains unproved.
        return new(runId.ToString("D"), target.ApplicationId, task.TaskId.ToString("D"), task.Snapshot.Revision,
            draft.Trigger, input.Command.EventId, draft.Job, mapped.ResourceId, encoded,
            draft.ExecutionSettings ?? ManagementSchedulerExecutionSettings.Default, support.CurrentContract, operation,
            jobSettings, identity, task.Snapshot.ConfiguredBy, input.Producer, triggerSettings, input.RequestedBy,
            input.Command.ScheduledAtUtc, input.Command.OccurredAtUtc, now, input.Command.CorrelationId, input.Command.CausationId)
        {
            OriginalResultContract = support.OriginalResultContract,
            CheckpointContract = support.CheckpointContract
        };
    }

    private async Task<ManagementSchedulerCapturedSettings> ReadSchedulerCapturedSettingsAsync(DbConnection connection,
        DbTransaction transaction, ManagementSchedulerSettingsSelection selection, byte[] adoptionBody,
        ManagementSchedulerExecutionIdentity identity, ManagementConfigurationContractReference? contract, CancellationToken token,
        ManagementCapabilityKey? sourceProvider = null)
    {
        SchedulerSealedAdoption[] references = JsonSerializer.Deserialize<SchedulerSealedAdoption[]>(adoptionBody, Json)
            ?? throw new ManagementSchemaException("The sealed scheduler settings references are unreadable.");
        SchedulerSealedAdoption[] matches = references.Where(item => item.Selection == selection).ToArray();
        if (matches.Length == 0)
        {
            throw new ManagementSchemaException("The active scheduler revision lost its settings reference.");
        }
        SchedulerSealedAdoption reference = matches[0];
        // Job and Trigger may intentionally share one exact settings selection.
        // Retain both captured observations, but never choose between conflicting
        // content or authority. Report sequence/time does not change those facts.
        if (matches.Any(item => item.BindingId != reference.BindingId || item.Sha256 != reference.Sha256
            || item.Adoption?.Identity != reference.Adoption?.Identity || item.LocalCalendar != reference.LocalCalendar))
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_scope");
        }
        bool localCalendar = sourceProvider is not null && ManagementSchedulerCalendarProvider.IsCalendar(sourceProvider)
            && reference.LocalCalendar is { EvaluatorVersion: 1 } local
            && local.Application == EnvironmentOptions.ApplicationName && local.Environment == EnvironmentOptions.EnvironmentName
            && identity.Application == local.Application && identity.Environment == local.Environment
            && local.Selection == selection && local.BindingId == reference.BindingId && local.PayloadSha256 == reference.Sha256
            && ManagementWire.IsTimestamp(local.AcceptedAtUtc);
        if (!localCalendar && (reference.Adoption is null || reference.Adoption.Identity != identity))
        {
            throw new ConfigurationReferenceException("management.scheduler.owner_adoption_pending");
        }
        if (contract is null || selection.ConfigurationId != contract.ConfigurationId || selection.SchemaVersion != contract.SchemaVersion)
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_contract_mismatch");
        }
        ManagementConfigurationBindingResource binding;
        await using (DbCommand command = ManagementSql.Command(connection, transaction, ConfigurationBindingSelect +
            "WHERE b.binding_id=@binding", ("binding", Guid.Parse(reference.BindingId))))
        await using (DbDataReader reader = await command.ExecuteReaderAsync(token))
        {
            binding = await reader.ReadAsync(token) ? ReadConfigurationBinding(reader)
                : throw new ConfigurationReferenceException("management.scheduler.configuration_unavailable");
        }
        if (!binding.Enabled || binding.ApplicationId != selection.ApplicationId || binding.ConfigurationId != selection.ConfigurationId
            || binding.SchemaVersion != selection.SchemaVersion || !JsonSerializer.SerializeToUtf8Bytes(binding.Shape, Json).AsSpan()
                .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(contract.Shape, Json)))
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_scope");
        }
        ManagementConfigurationRelease release = await ReadConfigurationReleaseRowAsync(connection, transaction,
            Guid.Parse(selection.ReleaseId), token, protect: true)
            ?? throw new ConfigurationReferenceException("management.scheduler.configuration_unavailable");
        if (release.ApplicationId != binding.ApplicationId || release.ConfigurationId != binding.ConfigurationId
            || release.SchemaVersion != binding.SchemaVersion || release.Environment != binding.Environment)
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_scope");
        }
        ConfigurationSourcePair pair = await ReadConfigurationPairAsync(connection, transaction, binding,
            release.CommonSource, release.ApplicationSource, token);
        string payload = ManagementConfigurationComposition.Compose(binding, pair).ToJsonString();
        string sha = ManagementConfigurationWire.ComputePayloadSha256(payload);
        if (Encoding.UTF8.GetByteCount(payload) > ManagementSchedulerLimits.MaximumPayloadBytes || sha != reference.Sha256)
        {
            throw new ManagementSchemaException("The immutable scheduler settings do not match their accepted digest.");
        }
        if (localCalendar)
        {
            _ = ManagementSchedulerCalendarProvider.ReadSettings(payload, sourceProvider!);
        }
        return new(selection, payload, sha);
    }
}
