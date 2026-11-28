using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<ManagementStoreResult<ManagementSchedulerTaskPreview>> PreviewSchedulerTaskAsync(string applicationId,
        ManagementSchedulerTaskPreviewCommand command, ManagementSchedulerOptions selected, CancellationToken cancellationToken,
        Func<SchedulerAssociationTargets, CancellationToken, Task<bool>>? authorizeAssociations = null)
    {
        ManagementSchedulerWire.EncodeRequest(command, selected.WireLimits);
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        return RunCoreAsync(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, sqlToken);
            RequireSchedulerCatalog(catalog, selected);
            if (authorizeAssociations is not null)
            {
                ManagementApplication? actual = await ReadSchedulerApplicationRowAsync(connection, transaction, app, sqlToken);
                SchedulerAssociationTargets? targets = actual is null ? null
                    : await ReadSchedulerTaskAssociationsAsync(connection, transaction, actual, command.Definition, sqlToken);
                if (targets is null || !await authorizeAssociations(targets, sqlToken))
                {
                    return Candidate<ManagementSchedulerTaskPreview>.Refused("management.scheduler.association_denied");
                }
            }
            SchedulerTaskRow? task = command.TaskId is null ? null
                : await ReadSchedulerTaskRowAsync(connection, transaction, app, Guid.Parse(command.TaskId), false, sqlToken);
            if (command.TaskId is not null && task is null)
            {
                return Candidate<ManagementSchedulerTaskPreview>.Refused("management.scheduler.not_found");
            }
            SchedulerTaskValidation validation = await ValidateSchedulerTaskAsync(connection, transaction, app,
                command.Definition, selected, task?.Value.ETag, sqlToken, command.CandidateJobPayloadJson, command.CandidateTriggerPayloadJson);
            // The enclosing response, including the complete echoed draft, has its own finite wire bound.
            ManagementSchedulerWire.EncodeResponse(validation.Preview, selected.WireLimits);
            return Candidate<ManagementSchedulerTaskPreview>.Existing(validation.Preview);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }

    private async Task<SchedulerTaskValidation> ValidateSchedulerTaskAsync(DbConnection connection, DbTransaction transaction,
        Guid applicationId, ManagementSchedulerTaskDraft draft, ManagementSchedulerOptions selected, string? taskETag,
        CancellationToken token, string? candidateJobPayload = null, string? candidateTriggerPayload = null)
    {
        var issues = new List<ManagementSchedulerValidationIssue>();
        ManagementApplication? target = await ReadSchedulerApplicationRowAsync(connection, transaction, applicationId, token);
        ManagementSchedulerTrigger? trigger = await ReadSchedulerTriggerRowAsync(connection, transaction,
            Guid.Parse(draft.Trigger.ApplicationId), Guid.Parse(draft.Trigger.TriggerId), false, token);
        ManagementCapabilityDefinition? job = await ReadSchedulerDefinitionRowAsync(connection, transaction, draft.Job, token);
        ManagementApplication? source = await ReadSchedulerApplicationRowAsync(connection, transaction, Guid.Parse(draft.Trigger.ApplicationId), token);
        ManagementSchedulerExecutionIdentity? identity = target is null ? null : selected.FindBinding(target.Application, target.Environment);
        var settings = new List<SchedulerSettingsCapture>();
        var coveredInputs = new HashSet<string>(StringComparer.Ordinal);
        var constantInputs = new List<ManagementSchedulerInputMapping>();
        bool conflictingTargets = draft.InputMappings.Any(mapping => draft.InputMappings.Any(other =>
            other.TargetPath.StartsWith(mapping.TargetPath + "/", StringComparison.Ordinal)));
        if (conflictingTargets)
        {
            // This finite profile does not invent precedence for overlapping assignments or
            // support array indexes. Runtime admission must retain the same explicit semantics.
            Issue("/inputMappings", "management.scheduler.mapper_unsupported");
        }
        if (target is null || source is null || source.Environment != target.Environment || draft.Job.OwnerApplication != target.Application)
        {
            Issue("/job", "management.scheduler.owner_scope");
        }
        if (trigger is null || trigger.State != "enabled")
        {
            Issue("/trigger", "management.scheduler.trigger_unavailable");
        }
        if (job is null || !job.IsSupported || job.Key.Kind != "job" || job.InputContract is null || job.InputShape is null
            || job.ExecutionSupport is not { OperationName: not null } support || !support.SupportedStarts.Contains(support.CurrentContract))
        {
            Issue("/job", "management.scheduler.execution_contract_unsupported");
        }
        if (identity is null || draft.ExecutionProfileId != "app-default" || identity.ProfileId != draft.ExecutionProfileId)
        {
            Issue("/executionProfileId", "management.scheduler.identity_unsupported");
        }
        if (draft.Resource.Kind is not ("constant" or "field") || draft.Resource.Kind == "field"
            && trigger is not null && !await SchedulerResourceFieldSupportedAsync(connection, transaction, trigger.Definition.Provider, draft.Resource.EventPath!, token))
        {
            Issue("/resource", "management.scheduler.mapper_unsupported");
        }
        foreach (ManagementSchedulerInputMapping mapping in draft.InputMappings)
        {
            ManagementConfigurationShape? targetShape = ShapeAt(job?.InputShape, mapping.TargetPath);
            if (targetShape is null || mapping.Kind is not ("constant" or "field" or "transform"))
            {
                Issue("/inputMappings", "management.scheduler.mapper_unsupported");
            }
            else if (mapping.Kind == "constant" && !SchedulerConstantMatchesShape(targetShape, mapping.ConstantJson!))
            {
                Issue(mapping.TargetPath, "management.scheduler.input_invalid");
            }
            else if (mapping.Kind == "field" && trigger is not null)
            {
                ManagementCapabilityDefinition? provider = await ReadSchedulerDefinitionRowAsync(connection, transaction, trigger.Definition.Provider, token);
                ManagementConfigurationShape? sourceShape = ShapeAt(provider?.EventShape, mapping.SourcePath!);
                if (sourceShape is null || !JsonSerializer.SerializeToUtf8Bytes(sourceShape, Json).AsSpan()
                    .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(targetShape, Json)))
                {
                    Issue(mapping.TargetPath, "management.scheduler.input_contract_mismatch");
                }
                else
                {
                    coveredInputs.Add(mapping.TargetPath);
                }
            }
            else if (mapping.Kind == "transform" && trigger is not null)
            {
                ManagementCapabilityDefinition? provider = await ReadSchedulerDefinitionRowAsync(connection, transaction, trigger.Definition.Provider, token);
                if (!ManagementSchedulerAdmissionMapper.IsCalendarLocalDateMapping(mapping,
                    ShapeAt(provider?.EventShape, mapping.SourcePath!), targetShape))
                {
                    Issue(mapping.TargetPath, "management.scheduler.mapper_unsupported");
                }
                else
                {
                    coveredInputs.Add(mapping.TargetPath);
                }
            }
            else if (mapping.Kind == "constant")
            {
                coveredInputs.Add(mapping.TargetPath);
                constantInputs.Add(mapping);
            }
        }
        if (!conflictingTargets && SchedulerConstantInputTooLarge(constantInputs))
        {
            Issue("/inputMappings", "management.scheduler.input_too_large");
        }
        if (job?.InputShape is { } inputShape)
        {
            CheckRequiredInputs(inputShape, "", required: true);
        }
        if (target is not null && identity is not null)
        {
            await Capture(draft.JobConfiguration, target, identity, job?.ConfigurationContract, "/jobConfiguration", candidateJobPayload);
        }
        ManagementSchedulerSettingsSelection? triggerSelection = draft.TriggerConfiguration ?? trigger?.Definition.Configuration;
        ManagementSchedulerExecutionIdentity? providerIdentity = source is null ? null : selected.FindBinding(source.Application, source.Environment);
        if (trigger is not null && (providerIdentity is null || !await SchedulerTriggerIdentityMatchesAsync(connection, transaction,
            Guid.Parse(trigger.ApplicationId), Guid.Parse(trigger.TriggerId), long.Parse(trigger.Revision, CultureInfo.InvariantCulture), providerIdentity, token)))
        {
            Issue("/trigger", "management.scheduler.trigger_capture_stale");
        }
        if (triggerSelection is not null && source is not null)
        {
            ManagementCapabilityDefinition? provider = trigger is null ? null
                : await ReadSchedulerDefinitionRowAsync(connection, transaction, trigger.Definition.Provider, token);
            if (providerIdentity is null || trigger?.Definition.Configuration != triggerSelection)
            {
                Issue("/triggerConfiguration", "management.scheduler.trigger_configuration_changed");
            }
            else
            {
                await Capture(triggerSelection, source, providerIdentity, provider?.ConfigurationContract, "/triggerConfiguration", candidateTriggerPayload, provider?.Key);
            }
        }
        else if (candidateTriggerPayload is not null)
        {
            Issue("/triggerConfiguration", "management.scheduler.configuration_unsupported");
        }
        string? triggerETag = trigger?.ETag;
        string digest = SchedulerDraftDigest(draft, triggerETag, taskETag, selected.ManifestDigest, candidateJobPayload, candidateTriggerPayload);
        var preview = new ManagementSchedulerTaskPreview(issues.Count == 0, issues.AsReadOnly(), [], false, [],
            issues.Count != 0 ? "pending" : candidateJobPayload is not null || candidateTriggerPayload is not null ? "candidatePending" : "eligible",
            digest, taskETag, triggerETag,
            settings.Select(item => item.Selection).Distinct().ToArray(), draft)
        {
            InheritedExecutionIdentity = identity is not null && identity.Application == draft.Job.OwnerApplication && identity.ProfileId == draft.ExecutionProfileId
                ? identity : null
        };
        // A usable valid task preview requires a real source ETag and its full selected settings.
        return new(preview, job, trigger, identity, settings.AsReadOnly());

        void Issue(string path, string code)
        {
            if (issues.Count < 128 && !issues.Any(item => item.Path == path && item.Code == code))
            {
                issues.Add(new(path, code, "The selected task is not ready for executable promotion."));
            }
        }

        void CheckRequiredInputs(ManagementConfigurationShape shape, string path, bool required)
        {
            // A successfully checked whole-parent value covers its descendants. An arbitrary
            // descendant does not establish its siblings or a required containing object.
            if (coveredInputs.Contains(path))
            {
                return;
            }
            bool hasDescendant = coveredInputs.Any(item => item.StartsWith(path + "/", StringComparison.Ordinal));
            if (shape.Kind == "object" && (required || hasDescendant))
            {
                if (shape.Members is { Count: > 0 } members)
                {
                    foreach (ManagementConfigurationMember member in members)
                    {
                        string child = path + "/" + member.Name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
                        CheckRequiredInputs(member.Shape, child, member.Required);
                    }
                }
                if (required && path.Length != 0 && !hasDescendant)
                {
                    Issue(path, "management.scheduler.required_input_missing");
                }
            }
            else if (required)
            {
                Issue(path, "management.scheduler.required_input_missing");
            }
        }

        async Task Capture(ManagementSchedulerSettingsSelection selection, ManagementApplication application,
            ManagementSchedulerExecutionIdentity nativeIdentity, ManagementConfigurationContractReference? contract, string path, string? candidatePayload,
            ManagementCapabilityKey? sourceProvider = null)
        {
            try
            {
                SchedulerSettingsCapture capture = await ReadSchedulerSettingsAsync(connection, transaction, selection,
                    application, nativeIdentity, contract, token, sourceProvider);
                settings.Add(capture);
                if (candidatePayload is not null)
                {
                    // Scheduler candidate JSON is a complete effective value. RM08 source-layer
                    // publication and the owner's later typed adoption remain separate operations.
                    if (contract is null || !ManagementConfigurationStructure.Validate(contract.Shape, candidatePayload, complete: true).Valid)
                    {
                        Issue(path, "management.scheduler.candidate_settings_invalid");
                    }
                }
                else if (!capture.HasAcceptedOwner)
                {
                    Issue(path, "management.scheduler.owner_adoption_pending");
                }
            }
            catch (ConfigurationReferenceException error)
            {
                Issue(path, error.Code);
            }
        }
    }

    private async Task<SchedulerSettingsCapture> ReadSchedulerSettingsAsync(DbConnection connection, DbTransaction transaction,
        ManagementSchedulerSettingsSelection selection, ManagementApplication application, ManagementSchedulerExecutionIdentity identity,
        ManagementConfigurationContractReference? contract, CancellationToken token, ManagementCapabilityKey? sourceProvider = null,
        bool calendarActivation = true)
    {
        if (selection.ApplicationId != application.ApplicationId || contract is null
            || selection.ConfigurationId != contract.ConfigurationId || selection.SchemaVersion != contract.SchemaVersion)
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_scope");
        }
        ManagementConfigurationBindingResource binding;
        await using (DbCommand command = ManagementSql.Command(connection, transaction, ConfigurationBindingSelect +
            "WHERE a.application_id=@app AND d.configuration_id=@configuration AND d.schema_version=@version",
            ("app", Guid.Parse(application.ApplicationId)), ("configuration", selection.ConfigurationId),
            ("version", long.Parse(selection.SchemaVersion, CultureInfo.InvariantCulture))))
        await using (DbDataReader reader = await command.ExecuteReaderAsync(token))
        {
            binding = await reader.ReadAsync(token) ? ReadConfigurationBinding(reader)
                : throw new ConfigurationReferenceException("management.scheduler.configuration_unavailable");
        }
        if (!binding.Enabled || !JsonSerializer.SerializeToUtf8Bytes(binding.Shape, Json).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(contract.Shape, Json)))
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_contract_mismatch");
        }
        ManagementConfigurationAssignmentMap map = await ReadConfigurationMapAsync(connection, transaction, binding, token);
        string? cohort;
        await using (DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT cohort_id FROM {Table("configuration_cohort")} WHERE application_id=@app AND issuer=@issuer AND subject=@subject
            """, ("app", Guid.Parse(application.ApplicationId)), ("issuer", identity.Issuer), ("subject", identity.Subject)))
        {
            cohort = await command.ExecuteScalarAsync(token) as string;
        }
        string? expected = map.Overrides.FirstOrDefault(item => item.CohortId == cohort)?.ReleaseId ?? map.DefaultReleaseId;
        if (map.Generation != selection.AssignmentGeneration || expected != selection.ReleaseId)
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_precondition_failed");
        }
        ManagementConfigurationRelease release = await ReadConfigurationReleaseRowAsync(connection, transaction, Guid.Parse(selection.ReleaseId), token, protect: true)
            ?? throw new ConfigurationReferenceException("management.scheduler.configuration_unavailable");
        if (release.ApplicationId != binding.ApplicationId || release.ConfigurationId != binding.ConfigurationId
            || release.SchemaVersion != binding.SchemaVersion || release.Environment != binding.Environment)
        {
            throw new ConfigurationReferenceException("management.scheduler.configuration_scope");
        }
        ConfigurationSourcePair pair = await ReadConfigurationPairAsync(connection, transaction, binding,
            release.CommonSource, release.ApplicationSource, token);
        string payload = ManagementConfigurationComposition.Compose(binding, pair).ToJsonString();
        if (Encoding.UTF8.GetByteCount(payload) > ManagementSchedulerLimits.MaximumPayloadBytes)
        {
            throw new ConfigurationReferenceException("management.scheduler.settings_too_large");
        }
        if (sourceProvider is not null && ManagementSchedulerCalendarProvider.IsCalendar(sourceProvider)
            && application.Application == EnvironmentOptions.ApplicationName && application.Environment == EnvironmentOptions.EnvironmentName)
        {
            try
            {
                _ = ManagementSchedulerCalendarProvider.ReadSettings(payload, sourceProvider, calendarActivation);
            }
            catch (Exception error) when (error is ArgumentException or JsonException or TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                throw new ConfigurationReferenceException("management.scheduler.calendar_invalid");
            }
            string digest = ManagementConfigurationWire.ComputePayloadSha256(payload);
            return new(selection, binding.BindingId, payload, digest, null,
                new(1, application.Application, application.Environment, selection, binding.BindingId, digest,
                    await SchedulerNowAsync(connection, transaction, token)));
        }
        SchedulerOwnerAdoption? adopted = null;
        await using (DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT r.registration_id,a.body,a.received_at FROM {Table("management_registration")} r
            JOIN {Table("configuration_adoption")} a ON a.registration_id=r.registration_id
            JOIN {Table("configuration_session")} s ON s.registration_id=r.registration_id
            WHERE r.application_id=@app AND r.issuer=@issuer AND r.subject=@subject AND r.closed_at IS NULL
                AND s.cohort_id IS NOT DISTINCT FROM CAST(@cohort AS text)
                AND GREATEST(r.registered_at,r.observation_received_at,r.inventory_received_at)>clock_timestamp()-(@fresh*interval '1 second')
                AND a.received_at>clock_timestamp()-(@fresh*interval '1 second')
            ORDER BY r.registration_id LIMIT @take
            """, ("app", Guid.Parse(application.ApplicationId)), ("issuer", identity.Issuer), ("subject", identity.Subject),
            ("cohort", cohort), ("fresh", Options.StaleAfter.TotalSeconds), ("take", Options.MaximumRegistrationsPerApplication + 1)))
        await using (DbDataReader reader = await command.ExecuteReaderAsync(token))
        {
            int count = 0;
            while (await reader.ReadAsync(token))
            {
                if (++count > Options.MaximumRegistrationsPerApplication)
                {
                    throw new ManagementSchemaException("The scheduler owner inventory exceeds its installed registration bound.");
                }
                ManagementConfigurationStatusReport report = ManagementConfigurationWire.DecodeRequest<ManagementConfigurationStatusReport>(reader.GetFieldValue<byte[]>(1))
                    ?? throw new ManagementSchemaException("The native owner adoption report is unreadable.");
                ManagementConfigurationStatusEntry? entry = report.Entries.FirstOrDefault(item => item.ConfigurationId == selection.ConfigurationId
                    && item.SchemaVersion == selection.SchemaVersion);
                if (entry is { LiveStateValid: true, State: "Applied" or "AppliedUnchanged", Applied: not null, Desired: not null }
                    && entry.Applied.ReleaseId == selection.ReleaseId && entry.Applied.Generation == selection.AssignmentGeneration
                    && entry.Desired.ReleaseId == selection.ReleaseId && entry.Desired.Generation == selection.AssignmentGeneration)
                {
                    adopted ??= new(reader.GetGuid(0).ToString("D"), report.Sequence, report.ObservedAtUtc,
                        ManagementSql.Timestamp(reader.GetDateTime(2)), entry.Applied.LocalRevision, identity);
                }
            }
        }
        return new(selection, binding.BindingId, payload, ManagementConfigurationWire.ComputePayloadSha256(payload), adopted);
    }

    private async Task<ManagementApplication?> ReadSchedulerApplicationRowAsync(DbConnection connection, DbTransaction transaction,
        Guid id, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT application_id,application,environment,display_name,description,metadata_revision
            FROM {Table("management_application")} WHERE application_id=@id
            """, ("id", id));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? Application(reader) : null;
    }

    private async Task<ManagementCapabilityDefinition?> ReadSchedulerDefinitionRowAsync(DbConnection connection,
        DbTransaction transaction, ManagementCapabilityKey key, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction,
            $"SELECT body FROM {Table("scheduler_definition")} WHERE key_text=@key AND available", ("key", SchedulerDefinitionPosition(key)));
        return await command.ExecuteScalarAsync(token) is byte[] body ? DecodeSchedulerDefinition(body) : null;
    }

    private async Task<bool> SchedulerResourceFieldSupportedAsync(DbConnection connection, DbTransaction transaction,
        ManagementCapabilityKey provider, string pointer, CancellationToken token)
        // A plain field performs no implicit object serialization, numeric conversion or array
        // selection. Actual nonnull value/size checks and current resource authority remain admission gates.
        => ShapeAt((await ReadSchedulerDefinitionRowAsync(connection, transaction, provider, token))?.EventShape, pointer)?.Kind == "string";

    private static bool SchedulerConstantMatchesShape(ManagementConfigurationShape shape, string constantJson)
    {
        // The Scheduler wire codec already checks exact JSON framing, duplicate names, depth
        // and UTF-8 size. Constants may be any JSON value, unlike Configuration source objects.
        using JsonDocument document = JsonDocument.Parse(constantJson,
            new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
        return ManagementConfigurationStructure.ValidateComplete(shape, document.RootElement).Valid;
    }

    private static bool SchedulerConstantInputTooLarge(IReadOnlyList<ManagementSchedulerInputMapping> mappings)
    {
        // All supplied values were individually validated above. Their bounded constant portion
        // is a lower bound on the complete event-dependent object, not a runtime mapping permit.
        // JsonNode retains parsed JSON numbers without converting them through binary floating point.
        var input = new JsonObject();
        foreach (ManagementSchedulerInputMapping mapping in mappings)
        {
            string[] path = mapping.TargetPath.Split('/').Skip(1)
                .Select(part => part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)).ToArray();
            JsonObject parent = input;
            foreach (string part in path.Take(path.Length - 1))
            {
                if (parent[part] is not JsonObject child)
                {
                    child = new JsonObject();
                    parent[part] = child;
                }
                parent = child;
            }
            parent[path[^1]] = JsonNode.Parse(mapping.ConstantJson!);
        }
        return Encoding.UTF8.GetByteCount(input.ToJsonString(Json)) > ManagementSchedulerLimits.MaximumPayloadBytes;
    }

    private static ManagementConfigurationShape? ShapeAt(ManagementConfigurationShape? shape, string pointer)
    {
        foreach (string part in pointer.Split('/').Skip(1))
        {
            string name = part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            shape = shape?.Kind == "object" ? shape.Members?.FirstOrDefault(member => member.Name == name)?.Shape : null;
        }
        return shape;
    }

    private static string SchedulerDraftDigest(ManagementSchedulerTaskDraft draft, string? triggerETag, string? taskETag, string manifest,
        string? candidateJobPayload, string? candidateTriggerPayload)
        => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Definition = draft,
            TriggerETag = triggerETag,
            TaskETag = taskETag,
            Manifest = manifest,
            CandidateJobPayloadJson = candidateJobPayload,
            CandidateTriggerPayloadJson = candidateTriggerPayload
        }, Json)));

    private sealed record SchedulerSettingsCapture(ManagementSchedulerSettingsSelection Selection, string BindingId,
        string Payload, string Sha256, SchedulerOwnerAdoption? Adoption, SchedulerLocalCalendarAdoption? LocalCalendar = null)
    {
        internal string? RegistrationId => Adoption?.RegistrationId;
        internal bool HasAcceptedOwner => Adoption is not null || LocalCalendar is not null;
    }

    // A genuine local component check of exact trusted Configuration bytes. This is neither
    // a managed registration receipt nor credential validation or a reusable execution permit.
    private sealed record SchedulerLocalCalendarAdoption(int EvaluatorVersion, string Application, string Environment,
        ManagementSchedulerSettingsSelection Selection, string BindingId, string PayloadSha256, string AcceptedAtUtc);

    // Detached native observations survive ordinary telemetry pruning. They establish historical
    // acceptance of these exact settings, never a current worker permit or binary attestation.
    private sealed record SchedulerOwnerAdoption(string RegistrationId, string ReportSequence, string ObservedAtUtc,
        string ReceivedAtUtc, string LocalRevision, ManagementSchedulerExecutionIdentity Identity);

    private sealed record SchedulerTaskValidation(ManagementSchedulerTaskPreview Preview, ManagementCapabilityDefinition? Job,
        ManagementSchedulerTrigger? Trigger, ManagementSchedulerExecutionIdentity? Identity, IReadOnlyList<SchedulerSettingsCapture> Settings);
}
