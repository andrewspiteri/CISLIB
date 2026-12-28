using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

internal sealed record SchedulerEventAdmissionInput(string ApplicationId, string TriggerId,
    ManagementSchedulerEventCommand Command, ManagementSchedulerActor Producer, string? ManualTaskId = null,
    ManagementSchedulerActor? RequestedBy = null, string? ManualReason = null, string? ManualApplicationId = null);

internal sealed record SchedulerManualAdmissionInput(string ApplicationId, string TaskId, string IfMatch,
    ManagementSchedulerManualRunCommand Command, ManagementSchedulerActor Requester);

internal sealed record SchedulerReceiptTarget(string RunId, string ApplicationId, string TaskId);

internal sealed record SchedulerAdmissionEffect(ManagementSchedulerEventReceipt? Receipt,
    IReadOnlyList<ManagementSchedulerRunCapsule> Capsules, string? RejectionCode = null, bool Replayed = false)
{
    internal IReadOnlyList<SchedulerReceiptTarget> AuthorityTargets { get; init; } = [];

    internal static SchedulerAdmissionEffect Reject(string code) => new(null, [], code);
}

public sealed partial class PostgreSqlManagementStore
{
    // Logical storage includes every permitted complete encoded record and its fixed row metadata.
    // WORK-160 consumes these protected budgets when it writes real records; it must not charge
    // global quota a second time or spend terminal capacity on an ordinary admission. Materialized
    // record bytes transfer from the run's reserved/logical bytes to the actual history row;
    // growth transfers the same delta. The independently reserved mutable run body stays charged.
    internal const int SchedulerAttemptRowBytes = 256;
    private static string SchedulerEventScope(SchedulerEventAdmissionInput input)
        => input.ManualTaskId is null ? "" : input.ManualApplicationId + "/" + input.ManualTaskId;

    internal async Task<SchedulerAdmissionEffect> AdmitSchedulerEventAsync(ILocalTransactionContext context,
        SchedulerEventAdmissionInput input, ManagementSchedulerOptions selected,
        Func<IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<bool>> authorizeTargets,
        Func<IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<long>> stageOutgoing,
        CancellationToken cancellationToken)
    {
        ManagementSql.RequireContext(context);
        ManagementSchedulerWire.EncodeRequest(input.Command, selected.WireLimits);
        ManagementSchedulerWire.EncodeResponse(input.Producer, selected.WireLimits);
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, cancellationToken);
        }
        SchedulerAdmissionPreparation preparation = await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, token);
            RequireSchedulerCatalog(catalog, selected);
            return await PrepareSchedulerEventLockedAsync(connection, transaction, catalog, input, selected, token);
        }, cancellationToken);
        return await CompleteSchedulerAdmissionAsync(context, preparation, authorizeTargets, stageOutgoing, cancellationToken);
    }

    private async Task<SchedulerAdmissionPreparation> PrepareSchedulerEventLockedAsync(
        DbConnection connection, DbTransaction transaction, ManagementSchedulerCatalogState catalog,
        SchedulerEventAdmissionInput input, ManagementSchedulerOptions selected, CancellationToken token)
    {
        Guid app = ManagementSql.Uuid(input.ApplicationId, nameof(input));
        Guid triggerId = ManagementSql.Uuid(input.TriggerId, nameof(input));
        Guid eventId = Guid.Parse(input.Command.EventId);
        SchedulerRetainedEvent? original = await ReadSchedulerRetainedEventAsync(connection, transaction,
            app, triggerId, eventId, token, SchedulerEventScope(input));
        if (original is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(SchedulerEventDigest(input, original.TriggerRevision), original.Digest))
            {
                return SchedulerAdmissionEffect.Reject("management.scheduler.event_conflict");
            }
            return new SchedulerAdmissionEffect(original.Receipt with
            {
                Disposition = "replayed"
            }, [], Replayed: true)
            {
                AuthorityTargets = original.Targets
            };
        }
        SchedulerSourceCapture? source = await ReadSchedulerAdmissionSourceAsync(connection, transaction,
            app, triggerId, null, token);
        if (source is null || source.CurrentState != "enabled" || !source.Finalized)
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.trigger_unavailable");
        }
        byte[] digest = SchedulerEventDigest(input, long.Parse(source.Trigger.Revision, CultureInfo.InvariantCulture));
        ManagementApplication? sourceApplication = await ReadSchedulerApplicationRowAsync(connection, transaction, app, token);
        // The service supplies the genuine native actor. This locked consistency check does
        // not authenticate copied attribution or require equality to the source's executor:
        // separately permitted native subjects may produce for the same actual application.
        if (input.ManualTaskId is null && (input.Producer.Kind != "application" || sourceApplication is null
            || input.Producer.Application != sourceApplication.Application || input.Producer.Environment != sourceApplication.Environment))
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.not_found");
        }
        ManagementCapabilityDefinition? provider = await ReadSchedulerDefinitionRowAsync(connection, transaction,
            source.Trigger.Definition.Provider, token);
        ManagementSchedulerExecutionIdentity? sourceIdentity = source.IdentityBody is null ? null
            : JsonSerializer.Deserialize<ManagementSchedulerExecutionIdentity>(source.IdentityBody, Json);
        if (sourceApplication is null || provider is null || !provider.IsSupported
            || input.ManualTaskId is null && provider.EventContract != input.Command.Contract
            || provider.EventShape is null || source.Trigger.Definition.Provider.OwnerApplication != sourceApplication.Application
            || sourceIdentity is null || sourceIdentity != selected.FindBinding(sourceApplication.Application, sourceApplication.Environment))
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.provider_unavailable");
        }
        if (input.ManualTaskId is null)
        {
            using JsonDocument payload = JsonDocument.Parse(input.Command.PayloadJson);
            if (!ManagementConfigurationStructure.ValidateComplete(provider.EventShape, payload.RootElement).Valid)
            {
                return SchedulerAdmissionEffect.Reject("management.scheduler.event_invalid");
            }
        }
        string now = await SchedulerNowAsync(connection, transaction, token);
        IReadOnlyList<SchedulerActiveTaskCapture> tasks = await ReadSchedulerAdmissionTasksAsync(connection,
            transaction, app, triggerId, input.ManualTaskId, token,
            input.ManualApplicationId is null ? null : Guid.Parse(input.ManualApplicationId));
        if (tasks.Count > ManagementSchedulerLimits.MaximumFanout)
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.fanout_exceeded");
        }
        if (input.ManualTaskId is not null && tasks.Count != 1)
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.task_unavailable");
        }
        var capsules = new List<ManagementSchedulerRunCapsule>();
        var runs = new List<ManagementSchedulerRun>();
        var capsuleBodies = new List<byte[]>();
        var runBodies = new List<byte[]>();
        try
        {
            foreach (SchedulerActiveTaskCapture task in tasks)
            {
                ManagementSchedulerRunCapsule? capsule = await BuildSchedulerAdmissionCapsuleAsync(connection,
                    transaction, task, input, sourceApplication, selected, now, token);
                if (capsule is null)
                {
                    return SchedulerAdmissionEffect.Reject("management.scheduler.capture_unavailable");
                }
                var run = new ManagementSchedulerRun(capsule.ApplicationId, capsule.RunId, capsule.TaskId,
                    capsule.TaskRevision, capsule.Trigger, capsule.EventId, capsule.Job, capsule.ResourceId,
                    "pending", now, "0", ScheduledAtUtc: capsule.ScheduledAtUtc,
                    CorrelationId: capsule.CorrelationId, CausationId: capsule.CausationId);
                capsules.Add(capsule);
                runs.Add(run);
                capsuleBodies.Add(ManagementSchedulerWire.EncodeResponse(capsule, selected.WireLimits));
                runBodies.Add(ManagementSchedulerWire.EncodeResponse(run, selected.WireLimits));
            }
        }
        catch (ConfigurationReferenceException error)
        {
            return SchedulerAdmissionEffect.Reject(error.Code);
        }
        catch (ArgumentException)
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.capture_invalid");
        }
        var receipt = new ManagementSchedulerEventReceipt(input.ApplicationId, input.TriggerId,
            input.Command.EventId, "accepted", now, capsules.Select(item => item.RunId).ToArray(), capsules.Count);
        byte[] receiptBody = ManagementSchedulerWire.EncodeResponse(receipt, selected.WireLimits);
        IReadOnlyList<SchedulerReceiptTarget> targets = Array.AsReadOnly(capsules.Select(item =>
            new SchedulerReceiptTarget(item.RunId, item.ApplicationId, item.TaskId)).ToArray());
        byte[] targetsBody = JsonSerializer.SerializeToUtf8Bytes(targets, Json);
        if (targetsBody.Length > 16384)
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.admission_too_large");
        }
        targets = DecodeSchedulerReceiptTargets(targetsBody, receipt);
        ManagementSchedulerCapturedSettings? sourceSettings;
        try
        {
            sourceSettings = source.Trigger.Definition.Configuration is null ? null
                : await ReadSchedulerCapturedSettingsAsync(connection, transaction, source.Trigger.Definition.Configuration,
                    source.AdoptionBody, sourceIdentity, provider.ConfigurationContract, token, provider.Key);
        }
        catch (ConfigurationReferenceException error)
        {
            return SchedulerAdmissionEffect.Reject(error.Code);
        }
        var retained = new ManagementSchedulerEvent(input.ApplicationId, input.TriggerId, input.Command.EventId,
            input.Command.OccurredAtUtc, now, input.Command.Contract, input.Producer, "allowed", input.Command.PayloadJson,
            sourceSettings, input.Command.ScheduledAtUtc, input.Command.CorrelationId, input.Command.CausationId);
        byte[] eventBody = ManagementSchedulerWire.EncodeResponse(retained, selected.WireLimits);
        long admissionBytes = checked(eventBody.LongLength + receiptBody.LongLength + targetsBody.LongLength
            + capsuleBodies.Sum(item => (long)item.Length) + runBodies.Sum(item => (long)item.Length));
        if (admissionBytes > ManagementSchedulerLimits.MaximumAdmissionBytes)
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.admission_too_large");
        }
        await using (DbCommand count = ManagementSql.Command(connection, transaction,
            $"SELECT count(*) FROM {Table("scheduler_run")} WHERE state NOT IN ('succeeded','failed','cancelled')"))
        {
            if ((long)(await count.ExecuteScalarAsync(token))! > ManagementSchedulerLimits.MaximumUnsettledRuns - runs.Count)
            {
                return SchedulerAdmissionEffect.Reject("management.scheduler.capacity_exceeded");
            }
        }
        long ordinaryReserve = checked((long)ManagementSchedulerLimits.MaximumOrdinaryAttemptAdmissions
            * (selected.WireLimits.MaximumBodyBytes + SchedulerAttemptRowBytes));
        long terminalReserve = checked((long)ManagementSchedulerLimits.MaximumTerminalReconciliationRecords
            * (selected.WireLimits.MaximumBodyBytes + SchedulerAttemptRowBytes));
        long bytes = checked(admissionBytes + 512 + (input.ManualTaskId is null ? 0 : 256)
            + runs.Count * (512L + ordinaryReserve + terminalReserve + selected.WireLimits.MaximumBodyBytes)
            - runBodies.Sum(item => (long)item.Length));
        if (bytes > catalog.QuotaBytes!.Value - catalog.UsedBytes)
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.capacity_exceeded");
        }
        return new(new(receipt, capsules.AsReadOnly())
        {
            AuthorityTargets = targets
        }, new(input, source, digest, eventBody, receiptBody, targetsBody,
            runs.AsReadOnly(), capsuleBodies.AsReadOnly(), runBodies.AsReadOnly(), ordinaryReserve, terminalReserve,
            selected.WireLimits.MaximumBodyBytes, bytes, admissionBytes, now));
    }

    private async Task<SchedulerAdmissionEffect> CompleteSchedulerAdmissionAsync(ILocalTransactionContext context,
        SchedulerAdmissionPreparation preparation,
        Func<IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<bool>> authorizeTargets,
        Func<IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<long>> stageOutgoing, CancellationToken token)
    {
        SchedulerPendingPublication? publication = preparation.Publication;
        if (publication is null)
        {
            return preparation.Effect;
        }
        // Catalog/task/event locks belong to the original transaction across these sequential
        // callbacks. Audit/Messaging may enter that context, so neither callback is nested in SQL.
        if (!await authorizeTargets(preparation.Effect.Capsules, token))
        {
            return SchedulerAdmissionEffect.Reject("management.scheduler.association_denied");
        }
        long outgoingBytes;
        try
        {
            outgoingBytes = await stageOutgoing(preparation.Effect.Capsules, token);
        }
        catch
        {
            context.MarkRollbackOnly("management.scheduler.outgoing_failed");
            throw;
        }
        if (outgoingBytes < 0 || outgoingBytes > ManagementSchedulerLimits.MaximumAdmissionBytes - publication.AdmissionBytes)
        {
            context.MarkRollbackOnly("management.scheduler.admission_too_large");
            return SchedulerAdmissionEffect.Reject("management.scheduler.admission_too_large");
        }
        await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await PersistSchedulerAdmissionAsync(connection, transaction, publication.Input, publication.Source,
                publication.Digest, publication.EventBody, publication.ReceiptBody, publication.TargetsBody, publication.Runs,
                publication.CapsuleBodies, publication.RunBodies, publication.OrdinaryReserve, publication.TerminalReserve,
                publication.RecordByteLimit, publication.Bytes, publication.Now, sqlToken);
            if (publication.ManualDigest is not null)
            {
                await PersistSchedulerManualKeyAsync(connection, transaction, publication.Input, publication.ManualDigest, sqlToken);
            }
        }, token);
        return preparation.Effect;
    }

    private sealed record SchedulerPendingPublication(SchedulerEventAdmissionInput Input, SchedulerSourceCapture Source,
        byte[] Digest, byte[] EventBody, byte[] ReceiptBody, byte[] TargetsBody, IReadOnlyList<ManagementSchedulerRun> Runs,
        IReadOnlyList<byte[]> CapsuleBodies, IReadOnlyList<byte[]> RunBodies, long OrdinaryReserve, long TerminalReserve,
        int RecordByteLimit, long Bytes, long AdmissionBytes, string Now, byte[]? ManualDigest = null);

    private sealed record SchedulerAdmissionPreparation(SchedulerAdmissionEffect Effect, SchedulerPendingPublication? Publication = null)
    {
        public static implicit operator SchedulerAdmissionPreparation(SchedulerAdmissionEffect effect) => new(effect);
    }

    private sealed record SchedulerRetainedEvent(byte[] Digest, ManagementSchedulerEventReceipt Receipt, long TriggerRevision,
        IReadOnlyList<SchedulerReceiptTarget> Targets);

    private static byte[] SchedulerEventDigest(SchedulerEventAdmissionInput input, long triggerRevision)
    {
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("domain", "cis.management.scheduler.event.v1");
            writer.WriteString("triggerRevision", triggerRevision.ToString(CultureInfo.InvariantCulture));
            writer.WriteString("occurredAtUtc", input.Command.OccurredAtUtc);
            writer.WritePropertyName("contract");
            JsonSerializer.Serialize(writer, input.Command.Contract, Json);
            writer.WriteString("payloadJson", input.Command.PayloadJson);
            writer.WriteString("scheduledAtUtc", input.Command.ScheduledAtUtc);
            writer.WriteString("correlationId", input.Command.CorrelationId);
            writer.WriteString("causationId", input.Command.CausationId);
            writer.WriteString("manualTaskId", input.ManualTaskId);
            writer.WriteString("manualApplicationId", input.ManualApplicationId);
            writer.WriteString("manualReason", input.ManualReason);
            writer.WriteStartObject("producer");
            writer.WriteString("kind", input.Producer.Kind);
            writer.WriteString("issuer", input.Producer.Issuer);
            writer.WriteString("subject", input.Producer.Subject);
            writer.WriteString("application", input.Producer.Application);
            writer.WriteString("environment", input.Producer.Environment);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return SHA256.HashData(output.GetBuffer().AsSpan(0, checked((int)output.Length)));
    }

}
