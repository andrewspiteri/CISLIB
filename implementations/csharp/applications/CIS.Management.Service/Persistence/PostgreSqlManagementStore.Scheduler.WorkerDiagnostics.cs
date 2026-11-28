using System.Data.Common;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Persistence;

internal sealed record SchedulerWaitingEffect(ManagementSchedulerRun? Run, string? RejectionCode = null);

public sealed partial class PostgreSqlManagementStore
{
    private const int SchedulerWorkerDiagnosticMetadataBytes = 128;
    private sealed record SchedulerWorkerDiagnostic(string RegistrationId, string ReasonCode, string ReceivedAtUtc);

    internal Task<SchedulerWaitingEffect> ReportSchedulerWaitingAsync(ILocalTransactionContext context,
        ManagementRegistrationOwner owner, string registrationId, string runId, ManagementSchedulerWaitingObservation command,
        ManagementSchedulerOptions selected, CancellationToken token)
    {
        _ = ManagementSchedulerWire.EncodeRequest(command, selected.WireLimits);
        return SchedulerHistoryWriteAsync(context, selected, async (connection, transaction, next) =>
        {
            Guid run = Guid.Parse(runId);
            Guid app;
            await using (DbCommand find = ManagementSql.Command(connection, transaction,
                $"SELECT application_id FROM {Table("scheduler_run")} WHERE run_id=@run", ("run", run)))
            {
                if (await find.ExecuteScalarAsync(next) is not Guid actual)
                {
                    return new SchedulerWaitingEffect(null, "management.scheduler.not_found");
                }
                app = actual;
            }
            SchedulerPendingRunControl? control = await ReadSchedulerRunControlLockedAsync(connection, transaction, app, run, selected, next);
            ManagementSchedulerRunCapsule? capsule = control is null ? null
                : await ReadSchedulerHistoryCapsuleAsync(connection, transaction, app, run, selected, next);
            RegistrationRow? registration = await ReadRegistrationAsync(connection, transaction, Guid.Parse(registrationId), "FOR SHARE OF r", next);
            if (control is null || capsule is null || registration is null || registration.ApplicationId != app
                || !Owned(registration, owner) || !SchedulerLiveRegistration(registration)
                || !SchedulerHistoryOwnerMatches(owner, capsule.ExecutionIdentity))
            {
                return new(null, "management.scheduler.not_found");
            }
            if (control.Run.State is not ("pending" or "retryPending" or "outcomeUnknown"))
            {
                return new(null, "management.scheduler.waiting_unavailable");
            }
            byte[]? previous;
            long previousCharge;
            await using (DbCommand read = ManagementSql.Command(connection, transaction,
                $"SELECT worker_waiting_body,worker_waiting_bytes FROM {Table("scheduler_run")} WHERE run_id=@run", ("run", run)))
            await using (DbDataReader reader = await read.ExecuteReaderAsync(next))
            {
                _ = await reader.ReadAsync(next);
                previous = reader.IsDBNull(0) ? null : reader.GetFieldValue<byte[]>(0);
                previousCharge = reader.GetInt64(1);
            }
            SchedulerWorkerDiagnostic? retained = ReadSchedulerWorkerDiagnostic(previous);
            if (command.ReasonCode == "compatible")
            {
                if (retained?.RegistrationId != registrationId)
                {
                    return new(ProjectSchedulerWorkerDiagnostic(control.Run, previous, selected.WireLimits));
                }
                await ClearSchedulerWorkerDiagnosticAsync(connection, transaction, run, next);
                return new(control.Run);
            }
            if (retained?.RegistrationId == registrationId && retained.ReasonCode == command.ReasonCode)
            {
                return new(ProjectSchedulerWorkerDiagnostic(control.Run, previous, selected.WireLimits));
            }
            string now = await SchedulerNowAsync(connection, transaction, next);
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(new SchedulerWorkerDiagnostic(registrationId, command.ReasonCode, now), Json);
            if (body.Length > 1024)
            {
                return new(null, "management.scheduler.diagnostic_too_large");
            }
            ManagementSchedulerRun projected = control.Run with
            {
                WorkerWaitingReason = command.ReasonCode,
                WorkerWaitingRegistrationId = registrationId,
                WorkerWaitingReceivedAtUtc = now
            };
            try
            {
                _ = ManagementSchedulerWire.EncodeResponse(projected, selected.WireLimits);
            }
            catch (ArgumentException)
            {
                return new(null, "management.scheduler.diagnostic_too_large");
            }
            long charge = body.LongLength + SchedulerWorkerDiagnosticMetadataBytes;
            long delta = charge - previousCharge;
            // Optional diagnostics acquire their own actual quota. The admitted control,
            // cancellation and attempt/restoration reservations are never their capacity.
            if (delta > 0)
            {
                ManagementSchedulerCatalogState catalog = await ReadSchedulerCatalogRowAsync(connection, transaction, true, next);
                if (delta > catalog.QuotaBytes!.Value - catalog.UsedBytes)
                {
                    throw new ManagementBackendException("management.scheduler.capacity_exceeded");
                }
            }
            await ChargeSchedulerAsync(connection, transaction, delta, next);
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_run")} SET worker_waiting_body=@body,worker_waiting_bytes=@bytes,
                    logical_bytes=logical_bytes+@delta WHERE run_id=@run
                """, next, ("body", body), ("bytes", charge), ("delta", delta), ("run", run));
            return new(projected);
        }, token);
    }

    private async Task ClearSchedulerWorkerDiagnosticAsync(DbConnection connection, DbTransaction transaction, Guid run, CancellationToken token)
    {
        // Essential settlement does not parse optional observations. The schema's exact
        // charge fact suffices even if optional diagnostic content cannot be interpreted.
        long bytes;
        await using (DbCommand clear = ManagementSql.Command(connection, transaction, $"""
            WITH previous AS (SELECT worker_waiting_bytes FROM {Table("scheduler_run")} WHERE run_id=@run FOR UPDATE), changed AS (
                UPDATE {Table("scheduler_run")} r SET worker_waiting_body=NULL,worker_waiting_bytes=0,
                    logical_bytes=r.logical_bytes-p.worker_waiting_bytes FROM previous p
                WHERE r.run_id=@run RETURNING p.worker_waiting_bytes)
            SELECT worker_waiting_bytes FROM changed
            """, ("run", run)))
        {
            bytes = await clear.ExecuteScalarAsync(token) is long charge ? charge : 0;
        }
        if (bytes != 0)
        {
            await ChargeSchedulerAsync(connection, transaction, -bytes, token);
        }
    }

    private static ManagementSchedulerRun ProjectSchedulerWorkerDiagnostic(ManagementSchedulerRun run, byte[]? body,
        ManagementSchedulerWireLimits? limits = null)
    {
        SchedulerWorkerDiagnostic? value = ReadSchedulerWorkerDiagnostic(body);
        if (value is null)
        {
            return run;
        }
        ManagementSchedulerRun projected = run with
        {
            WorkerWaitingReason = value.ReasonCode,
            WorkerWaitingRegistrationId = value.RegistrationId,
            WorkerWaitingReceivedAtUtc = value.ReceivedAtUtc
        };
        try
        {
            _ = ManagementSchedulerWire.EncodeResponse(projected, limits);
            return projected;
        }
        catch (ArgumentException)
        {
            // Optional observation cannot make an otherwise usable bounded Run unreadable.
            return run;
        }
    }

    private static SchedulerWorkerDiagnostic? ReadSchedulerWorkerDiagnostic(byte[]? body)
    {
        if (body is null || body.Length is < 1 or > 1024)
        {
            return null;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(body, new()
            {
                MaxDepth = 4
            });
            JsonElement value = document.RootElement;
            string[] names = ["registrationId", "reasonCode", "receivedAtUtc"];
            JsonProperty[] fields = value.EnumerateObject().ToArray();
            if (fields.Length != 3 || fields.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != 3
                || fields.Any(item => !names.Contains(item.Name, StringComparer.Ordinal)))
            {
                return null;
            }
            string? registration = value.GetProperty("registrationId").GetString();
            string? reason = value.GetProperty("reasonCode").GetString();
            string? received = value.GetProperty("receivedAtUtc").GetString();
            return ManagementWire.IsUuid(registration) && reason == "noCompatibleWorkerVersion" && ManagementWire.IsTimestamp(received)
                ? new(registration!, reason, received!) : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}
