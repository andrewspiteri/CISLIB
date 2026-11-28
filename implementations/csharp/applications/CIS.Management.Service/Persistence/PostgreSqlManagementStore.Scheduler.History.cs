using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

// Supplied only by the server's native caller/registration projection. This value grants no lease.
internal sealed record SchedulerWorkerAuthority(ManagementRegistrationOwner Owner, string RegistrationId,
    ManagementWorkerBuildReference Build, string EffectivePolicy)
{
    internal string? ReportedInstanceId
    {
        get; init;
    }
    internal bool RegistrationClosed
    {
        get; init;
    }
}

internal sealed record SchedulerReportEffect(ManagementReportReceipt? Receipt, string? RejectionCode = null);

internal sealed record SchedulerRunPredecessor(ManagementSchedulerRun Run, bool IsManual, bool EstablishedTerminal);

internal sealed record SchedulerHistoryCleanup(int Attempts, int Capsules, int Aggregates, long ReleasedBytes)
{
    internal int CompactedEvents
    {
        get; init;
    }
}

public sealed partial class PostgreSqlManagementStore
{
    internal async Task<SchedulerWorkerAuthority?> ReadSchedulerWorkerAuthorityAsync(ILocalTransactionContext context,
        ManagementRegistrationOwner owner, string registrationId, ManagementWorkerBuildReference build, string effectivePolicy,
        ManagementSchedulerOptions selected, CancellationToken cancellationToken, bool requireLive = true)
    {
        ManagementSql.RequireContext(context);
        if (!ManagementWire.IsScalarText(effectivePolicy, 1024))
        {
            return null;
        }
        return await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            RegistrationRow? row = await ReadRegistrationAsync(connection, transaction, Guid.Parse(registrationId), "", token);
            if (row is null || !Owned(row, owner) || row.Request.ApplicationVersion != build.ApplicationVersion
                || requireLive && !SchedulerLiveRegistration(row))
            {
                return null;
            }
            return new SchedulerWorkerAuthority(owner, registrationId, build, effectivePolicy)
            {
                ReportedInstanceId = row.Request.ReportedInstanceId,
                RegistrationClosed = row.ClosedAtUtc is not null
            };
        }, cancellationToken);
    }

    private bool SchedulerLiveRegistration(RegistrationRow row)
    {
        string seen = row.ObservationReceivedAtUtc ?? row.RegisteredAtUtc;
        return row.ClosedAtUtc is null && row.DatabaseNowUtc - DateTime.ParseExact(seen,
            "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal) <= Options.StaleAfter;
    }

    private async Task<T> SchedulerHistoryWriteAsync<T>(ILocalTransactionContext context, ManagementSchedulerOptions selected,
        Func<DbConnection, DbTransaction, CancellationToken, Task<T>> action, CancellationToken token)
    {
        ManagementSql.RequireContext(context);
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, token);
        }
        return await context.UseAdoNetAsync(async (connection, transaction, next) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, next);
            RequireSchedulerCatalog(catalog, selected);
            return await action(connection, transaction, next);
        }, token);
    }

    private static bool SchedulerOwnerMatches(SchedulerWorkerAuthority worker, ManagementSchedulerExecutionIdentity executor)
        => worker.Owner.Application == executor.Application && worker.Owner.Environment == executor.Environment
            && worker.Owner.Issuer == executor.Issuer && worker.Owner.Subject == executor.Subject;

    private async Task<ManagementCapabilityDefinition?> ReadSchedulerHistoryDefinitionAsync(DbConnection connection,
        DbTransaction transaction, ManagementCapabilityKey key, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction,
            $"SELECT body FROM {Table("scheduler_definition")} WHERE key_text=@key", ("key", SchedulerDefinitionPosition(key)));
        return await command.ExecuteScalarAsync(token) is byte[] body ? DecodeSchedulerDefinition(body) : null;
    }

    private async Task<ManagementSchedulerRunCapsule?> ReadSchedulerHistoryCapsuleAsync(DbConnection connection,
        DbTransaction transaction, Guid app, Guid run, ManagementSchedulerOptions selected, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction,
            $"SELECT body FROM {Table("scheduler_run_capsule")} WHERE application_id=@app AND run_id=@run", ("app", app), ("run", run));
        return await command.ExecuteScalarAsync(token) is byte[] body
            ? ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(body, selected.WireLimits)
                ?? throw new ManagementSchemaException("The retained Scheduler capsule is unreadable.") : null;
    }

    private async Task<SchedulerHistoryAttempt?> ReadSchedulerHistoryAttemptAsync(DbConnection connection,
        DbTransaction transaction, Guid run, Guid attempt, ManagementSchedulerOptions selected, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT body,admission_digest,report_digest,report_sequence,logical_bytes,report_body,last_progress_at,
                terminal_sequence,terminal_digest,terminal_received_at
            FROM {Table("scheduler_attempt")} WHERE run_id=@run AND attempt_id=@attempt FOR UPDATE
            """, ("run", run), ("attempt", attempt));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }
        ManagementSchedulerAttempt value = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerAttempt>(reader.GetFieldValue<byte[]>(0), selected.WireLimits)
            ?? throw new ManagementSchemaException("The retained Scheduler attempt is unreadable.");
        if (value.RunId != run.ToString("D") || value.AttemptId != attempt.ToString("D"))
        {
            throw new ManagementSchemaException("Scheduler attempt identity conflicts with its native row.");
        }
        return new(value, reader.GetFieldValue<byte[]>(1), reader.IsDBNull(2) ? null : reader.GetFieldValue<byte[]>(2), reader.GetInt64(3),
            reader.GetInt64(4), reader.IsDBNull(5) ? 0 : reader.GetFieldValue<byte[]>(5).Length,
            reader.IsDBNull(6) ? null : reader.GetDateTime(6), reader.IsDBNull(7) ? null : reader.GetInt64(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<byte[]>(8), reader.IsDBNull(9) ? null : ManagementSql.Timestamp(reader, 9));
    }

    private static byte[] SchedulerHistoryDigest<T>(T value) where T : class
        => SHA256.HashData(ManagementSchedulerWire.EncodeRequest(value));

    private async Task UpdateSchedulerHistoryRunAsync(DbConnection connection, DbTransaction transaction, Guid run,
        ManagementSchedulerRun value, SchedulerPendingRunControl before, ManagementSchedulerOptions selected,
        CancellationToken token, bool? established = null, bool? settled = null, ManagementSchedulerEffectProvenance? provenance = null)
    {
        if (value.State is "succeeded" or "failed" or "cancelled")
        {
            await ClearSchedulerWorkerDiagnosticAsync(connection, transaction, run, token);
        }
        byte[] body = ManagementSchedulerWire.EncodeResponse(value, selected.WireLimits);
        await ExecuteSchedulerAsync(connection, transaction, $"""
            UPDATE {Table("scheduler_run")} SET body=@body,state=@state,cancellation_requested=@cancel,
                control_revision=control_revision+1,control_reserved_bytes=record_byte_limit-octet_length(@body),
                terminal_established=coalesce(CAST(@established AS boolean),terminal_established),all_settled=coalesce(CAST(@settled AS boolean),all_settled),
                completed_at=CASE WHEN CAST(@completed AS timestamptz) IS NULL THEN completed_at ELSE CAST(@completed AS timestamptz) END,
                provenance_body=CASE WHEN convert_from(provenance_body,'UTF8')::jsonb->>'state'='established' THEN provenance_body
                    ELSE coalesce(CAST(@provenance AS bytea),provenance_body) END
            WHERE run_id=@run AND control_revision<9223372036854775807
            """, token, ("body", body), ("state", value.State), ("cancel", value.CancellationRequested), ("run", run),
            ("established", established), ("settled", settled), ("completed", value.CompletedAtUtc),
            ("provenance", provenance is null ? null : ManagementSchedulerWire.EncodeResponse(provenance)));
    }

    private sealed record SchedulerHistoryAttempt(ManagementSchedulerAttempt Value, byte[] AdmissionDigest, byte[]? ReportDigest,
        long Sequence, long LogicalBytes, int ReportBytes, DateTime? LastProgressAt,
        long? TerminalSequence, byte[]? TerminalDigest, string? TerminalReceivedAt);
}
