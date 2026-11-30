using System.Data;
using System.Data.Common;
using CIS.Operations.Hosting;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Operations.PostgreSql;

internal sealed partial class PostgreSqlOperationRetentionMaintenance
{
    private void ValidateContinuation(OperationMaintenanceContinuation? continuation, CapabilityTarget target,
        OperationDefinition definition, OperationScope scope)
    {
        if (continuation is not null
            && (!journalAdapter.SupportsLifecycleRetention || continuation.Target != target
                || continuation.Database != definition.DatabaseName || continuation.Schema != journalAdapter.Settings.Schema
                || continuation.Operation != definition.Name || continuation.Scope != scope.Scope))
        {
            throw new ArgumentException("Use a retention continuation from the same authoritative operation and scope.", nameof(continuation));
        }
    }

    private Task<BatchResult> LifecycleBatchAsync(ILocalTransactionContext context, CapabilityTarget target,
        string operation, OperationScope scope, OperationMaintenanceRequest request, CancellationToken cancellationToken)
        => context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await journalAdapter.CheckVersionAsync(connection, transaction, token).ConfigureAwait(false);
            List<Candidate> page = await LockPageAsync(connection, transaction, target, operation, scope.Scope,
                request.MaximumRows, request.Continuation?.LastConsideredKey, token).ConfigureAwait(false);

            int skipped = 0;
            int protectedCount = 0;
            int incompatible = 0;
            int cleared = 0;
            int deleted = 0;
            foreach (Candidate candidate in page)
            {
                if (!candidate.Locked)
                {
                    skipped++;
                    continue;
                }

                // A separate statement observes the memberships and database time after the row lock is held.
                var identity = new OperationIdentity(target.Application, target.Environment, scope.Scope, operation, candidate.Key);
                OperationJournalRecord? row = await journalAdapter.ReadProtectedRowAsync(connection, transaction, identity,
                    candidate.Incarnation, token, context.DatabaseName).ConfigureAwait(false);
                if (row is null || row.IsCorrupt || !row.IsFinalized || row.Fingerprint is null || !row.MatchesResource(scope)
                    || row.Retention is not { IsValid: true } retention || row.Reference?.IncarnationId != candidate.Incarnation
                    || (!row.IsResultExpired && (row.Result is null || !retention.HasOriginalPayload)))
                {
                    incompatible++;
                    continue;
                }

                bool deleteRow = retention.EffectiveDuplicateUntilUtc is { } duplicateUntil
                    && duplicateUntil <= row.Times.ObservedAtUtc;
                if (deleteRow)
                {
                    await RemoveEvidenceAsync(connection, transaction, candidate.Incarnation, deleteRow: true, token).ConfigureAwait(false);
                    deleted++;
                }
                else if (row.IsResultExpired && retention.HasOriginalPayload)
                {
                    await RemoveEvidenceAsync(connection, transaction, candidate.Incarnation, deleteRow: false, token).ConfigureAwait(false);
                    cleared++;
                }
                else
                {
                    protectedCount++;
                }
            }

            OperationMaintenanceContinuation? continuation = page.Count == request.MaximumRows
                ? new(target, context.DatabaseName, journalAdapter.Settings.Schema, scope.Scope, operation, page[^1].Key)
                : null;
            return new BatchResult(cleared, deleted, new(page.Count, skipped, protectedCount, incompatible), continuation);
        }, cancellationToken);

    private async Task<List<Candidate>> LockPageAsync(DbConnection connection, DbTransaction transaction,
        CapabilityTarget target, string operation, string scope, int maximum, string? after, CancellationToken token)
    {
        await using DbCommand command = journalAdapter.Command(connection, transaction, $"""
            WITH page AS MATERIALIZED
            (
                SELECT idempotency_key, incarnation_id
                FROM {journalAdapter.Settings.Journal}
                WHERE application = @application AND environment = @environment
                    AND scope = @scope AND operation_name = @operation
                    AND (@after IS NULL OR idempotency_key > @after COLLATE "C")
                ORDER BY idempotency_key COLLATE "C"
                LIMIT @maximum
            ),
            locked AS MATERIALIZED
            (
                SELECT journal.incarnation_id
                FROM page JOIN {journalAdapter.Settings.Journal} AS journal ON journal.incarnation_id = page.incarnation_id
                ORDER BY page.idempotency_key COLLATE "C"
                FOR UPDATE OF journal SKIP LOCKED
            )
            SELECT page.idempotency_key, page.incarnation_id, locked.incarnation_id IS NOT NULL
            FROM page LEFT JOIN locked USING (incarnation_id)
            ORDER BY page.idempotency_key COLLATE "C"
            """);
        PostgreSqlOperationJournal.Parameter(command, "application", DbType.String, target.Application);
        PostgreSqlOperationJournal.Parameter(command, "environment", DbType.String, target.Environment);
        PostgreSqlOperationJournal.Parameter(command, "scope", DbType.String, scope);
        PostgreSqlOperationJournal.Parameter(command, "operation", DbType.String, operation);
        PostgreSqlOperationJournal.Parameter(command, "maximum", DbType.Int32, maximum);
        PostgreSqlOperationJournal.Parameter(command, "after", DbType.String, (object?)after ?? DBNull.Value);

        var page = new List<Candidate>(maximum);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            page.Add(new(reader.GetString(0), reader.GetGuid(1), reader.GetBoolean(2)));
        }
        return page;
    }

    private async Task RemoveEvidenceAsync(DbConnection connection, DbTransaction transaction, Guid incarnation, bool deleteRow,
        CancellationToken token)
    {
        // Whole-row deletion cascades only the exact incarnation's bounded associations.
        string sql = deleteRow
            ? $"DELETE FROM {journalAdapter.Settings.Journal} WHERE incarnation_id = @incarnation"
            : $"""
                UPDATE {journalAdapter.Settings.Journal}
                SET result_payload = NULL, error_code = NULL, error_message = NULL
                WHERE incarnation_id = @incarnation
                """;
        await using DbCommand command = journalAdapter.Command(connection, transaction, sql);
        PostgreSqlOperationJournal.Parameter(command, "incarnation", DbType.Guid, incarnation);
        if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
        {
            throw new InvalidOperationException("Operation maintenance could not settle the exact locked journal incarnation.");
        }
    }

    private sealed record Candidate(string Key, Guid Incarnation, bool Locked);

    private sealed record BatchResult(int Cleared, int Deleted, OperationMaintenanceTraversal? Traversal = null,
        OperationMaintenanceContinuation? Continuation = null);
}
