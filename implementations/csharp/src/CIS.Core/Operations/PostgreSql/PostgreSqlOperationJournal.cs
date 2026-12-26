using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Operations.PostgreSql;

/// <summary>Production PostgreSQL operation journal using only the owner's public BCL ADO.NET capability.</summary>
/// <remarks>The caller installs the versioned schema explicitly and owns its data source and transaction completion.
/// Commands are sequential and awaited. A claim conflict is followed by a new ReadCommitted statement snapshot.</remarks>
public sealed partial class PostgreSqlOperationJournal : IOperationJournal, IOperationProtectionJournal
{
    private readonly PostgreSqlOperationSettings settings;
    private readonly string? createAndAttachSql;
    private readonly string? attachSql;
    private readonly ConditionalWeakTable<ILocalTransactionContext, FencedClaim> fencedClaims = new();

    private sealed record FencedClaim(OperationIdentity Identity, bool Lifecycle);

    /// <summary>Copies schema and command limits without opening a database or performing migrations.</summary>
    /// <remarks>Lifecycle journals render the two fixed initial-membership statements for their own schema
    /// and resolve the JSON metadata used to interpret protection evidence. No financial request, clock,
    /// connection, prepared server plan or authorization decision is created or cached here.</remarks>
    /// <example>Register a lifecycle journal once for an installation before an application opens its first writer.</example>
    public PostgreSqlOperationJournal(PostgreSqlOperationOptions? options = null)
    {
        settings = new(options);
        if (SupportsLifecycleRetention)
        {
            PrepareProtectionMetadata();
            createAndAttachSql = FreshBindingSql(create: true);
            attachSql = FreshBindingSql(create: false);
        }
    }

    internal PostgreSqlOperationSettings Settings => settings;

    /// <inheritdoc />
    public bool SupportsLifecycleRetention => settings.UsePreparedSchema
        || settings.SchemaVersion == PostgreSqlOperationSchema.LifecycleVersion;

    /// <inheritdoc />
    public Task<OperationClaim> TryClaimAsync(ILocalTransactionContext context, OperationIdentity identity,
        OperationFingerprint fingerprint, CancellationToken cancellationToken = default) =>
        ClaimAsync(context, identity, fingerprint, null, cancellationToken);

    Task<OperationClaim> IOperationRetentionJournal.TryClaimAsync(ILocalTransactionContext context, OperationIdentity identity,
        OperationFingerprint fingerprint, OperationScope admittedScope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(admittedScope);
        if (!SupportsLifecycleRetention)
        {
            throw new NotSupportedException("Select the lifecycle-aware PostgreSQL operation schema before using retained resource binding.");
        }
        if (identity.Scope != admittedScope.Scope)
        {
            throw new ArgumentException("The admitted resource must use the operation's exact trusted scope.", nameof(admittedScope));
        }
        return ClaimAsync(context, identity, fingerprint, admittedScope, cancellationToken);
    }

    private async Task<OperationClaim> ClaimAsync(ILocalTransactionContext context, OperationIdentity identity,
        OperationFingerprint fingerprint, OperationScope? admittedScope, CancellationToken cancellationToken)
    {
        Validate(context, identity);
        ArgumentNullException.ThrowIfNull(fingerprint);
        bool failedClaimStatement = false;
        try
        {
            return await context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                bool lifecycle = settings.UsePreparedSchema
                    ? await CheckLifecycleScopeAsync(connection, transaction, identity.Application,
                        identity.Environment, identity.Scope, token).ConfigureAwait(false)
                    : SupportsLifecycleRetention;
                OperationScope? boundScope = lifecycle ? admittedScope : null;
                string resourceColumns = boundScope is null ? "" : ", authority_database, resource_type, resource_identifier";
                string resourceValues = boundScope is null ? "" : ", @database, @resource_type, @resource_identifier";
                bool observingWinner = false;
                try
                {
                    await using (DbCommand command = Command(connection, transaction, $"""
                        WITH contract AS MATERIALIZED ({ClaimContract}), claimed AS (
                            INSERT INTO {settings.Journal}
                                (application, environment, scope, operation_name, idempotency_key,
                                 fingerprint_contract, fingerprint_version, fingerprint{resourceColumns})
                            SELECT @application, @environment, @scope, @operation, @key, @fingerprint_contract,
                                @fingerprint_version, @fingerprint{resourceValues}
                            FROM contract WHERE supported
                            ON CONFLICT (application, environment, scope, operation_name, idempotency_key) DO NOTHING
                            RETURNING true
                        )
                        SELECT EXISTS(SELECT FROM claimed) FROM contract WHERE supported
                        """))
                    {
                        AddIdentity(command, identity);
                        AddFingerprint(command, fingerprint);
                        if (boundScope is not null)
                        {
                            AddResource(command, context.DatabaseName, boundScope.ResourceType, boundScope.ResourceIdentifier);
                        }
                        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not bool acquired)
                        {
                            throw UnsupportedVersion();
                        }

                        if (acquired)
                        {
                            // Only a native one-owner context can retain the scope lock. Never retain a handle or a grant.
                            if (settings.UsePreparedSchema && AdoNetLocalTransaction.IsFactoryParticipant(context))
                            {
                                fencedClaims.AddOrUpdate(context, new(identity, lifecycle));
                            }

                            return new OperationClaim(OperationClaimDisposition.Acquired);
                        }
                    }

                    // A new statement is essential: the conflicting committed winner need not be visible
                    // in the INSERT statement's snapshot under PostgreSQL ReadCommitted.
                    observingWinner = true;
                    OperationJournalRecord? winner = await ReadRowAsync(connection, transaction, identity,
                        context.DatabaseName, lifecycle, token).ConfigureAwait(false);
                    return winner is null ? new(OperationClaimDisposition.MissingAfterConflict)
                        : new(OperationClaimDisposition.Existing, winner);
                }
                catch (DbException error) when ((!observingWinner || lifecycle)
                    && error.SqlState is "55P03" or "40001" or "40P01")
                {
                    failedClaimStatement = true;
                    throw;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException error) when (failedClaimStatement && context.IsRollbackOnly
            && !cancellationToken.IsCancellationRequested && (error.SqlState is "55P03" or "40001" or "40P01"))
        {
            // This catch is deliberately outside UseAdoNetAsync, after RM-02 has poisoned the owner.
            return new(error.SqlState == "55P03" ? OperationClaimDisposition.Contended : OperationClaimDisposition.RetryRequired);
        }
    }

    /// <inheritdoc />
    public Task<OperationJournalRecord?> ReadAsync(ILocalTransactionContext context, OperationIdentity identity,
        CancellationToken cancellationToken = default)
    {
        Validate(context, identity);
        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            bool lifecycle = await CheckLifecycleScopeAsync(connection, transaction,
                identity.Application, identity.Environment, identity.Scope, token).ConfigureAwait(false);
            return await ReadRowAsync(connection, transaction, identity, context.DatabaseName, lifecycle, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<OperationJournalTimes> WriteCompletedAsync(ILocalTransactionContext context, OperationIdentity identity,
        OperationFingerprint fingerprint, OperationStoredResult result, OperationRetentionPolicy retention,
        CancellationToken cancellationToken = default)
    {
        Validate(context, identity);
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(retention);
        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            bool lifecycle = SupportsLifecycleRetention;
            if (settings.UsePreparedSchema)
            {
                lifecycle = fencedClaims.TryGetValue(context, out FencedClaim? claim) && claim.Identity == identity
                    ? claim.Lifecycle
                    : await CheckLifecycleScopeAsync(connection, transaction, identity.Application, identity.Environment,
                        identity.Scope, token).ConfigureAwait(false);
            }

            if (lifecycle)
            {
                return await WriteProtectedCompletedAsync(connection, transaction, identity, fingerprint,
                    result, retention, token).ConfigureAwait(false);
            }

            await using DbCommand command = Command(connection, transaction, $"""
                WITH recording AS (SELECT clock_timestamp() AS at)
                UPDATE {settings.Journal} AS journal
                SET finalized = true, result_contract = @result_contract, result_version = @result_version,
                    business_decision = @business_decision, result_payload = @payload,
                    error_code = @error_code, error_message = @error_message, recorded_at = recording.at,
                    result_expires_at = CASE WHEN @result_ticks IS NULL THEN NULL
                        ELSE recording.at + ceil(@result_ticks::numeric / 10) * INTERVAL '1 microsecond' END,
                    protection_expires_at = CASE WHEN @protection_ticks IS NULL THEN NULL
                        ELSE recording.at + ceil(@protection_ticks::numeric / 10) * INTERVAL '1 microsecond' END
                FROM recording
                WHERE {FinalizationContract(lifecycle: false)}
                    AND application = @application AND environment = @environment AND scope = @scope
                    AND operation_name = @operation AND idempotency_key = @key
                    AND fingerprint_contract = @fingerprint_contract AND fingerprint_version = @fingerprint_version
                    AND fingerprint = @fingerprint AND NOT finalized AND claim_xid = pg_current_xact_id()
                RETURNING clock_timestamp(), recorded_at, result_expires_at, protection_expires_at
                """);
            AddIdentity(command, identity);
            AddFingerprint(command, fingerprint);
            AddResult(command, result);
            Parameter(command, "result_ticks", DbType.Int64, retention.ResultRetention?.Ticks);
            Parameter(command, "protection_ticks", DbType.Int64, retention.DuplicateProtectionRetention?.Ticks);
            await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The original transaction must finalize its own incomplete operation claim exactly once.");
            }
            OperationJournalTimes times = Times(reader, 0);
            if (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                throw new InvalidOperationException("Operation finalization affected an invalid number of rows.");
            }
            return times;
        }, cancellationToken);
    }

    // Prepared layouts require an owner fence and a post-lock snapshot before choosing columns.
    private string ClaimContract => settings.UsePreparedSchema
        ? "SELECT true AS supported"
        : $"SELECT version = {settings.SchemaVersion} AS supported FROM {settings.VersionTable} WHERE singleton";

    private string FinalizationContract(bool lifecycle)
    {
        if (settings.UsePreparedSchema && lifecycle)
        {
            return $"""
                EXISTS (SELECT FROM {settings.VersionTable} WHERE singleton AND (version = 2 OR
                    (version = 1 AND current_setting('cis.operations_lifecycle_xid', true) = pg_current_xact_id()::text)))
                """;
        }

        return $"EXISTS (SELECT FROM {settings.VersionTable} WHERE singleton AND version = {(lifecycle ? 2 : 1)})";
    }

    private static InvalidOperationException UnsupportedVersion() =>
        new("Install the supported CIS.Operations PostgreSQL schema version before accessing its journal.");

    private async Task<int> CheckVersionAsync(DbConnection connection, DbTransaction transaction, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction,
            $"SELECT version FROM {settings.VersionTable} WHERE singleton");
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not int version || version != settings.SchemaVersion)
        {
            throw UnsupportedVersion();
        }
        return version;
    }

    private async Task<OperationJournalRecord?> ReadRowAsync(DbConnection connection, DbTransaction transaction,
        OperationIdentity identity, string databaseName, bool lifecycle, CancellationToken token)
    {
        if (lifecycle)
        {
            Guid? incarnation = await LockCommittedOperationAsync(connection, transaction, identity, null,
                exclusive: false, token).ConfigureAwait(false);
            return incarnation is Guid bound
                ? await ReadProtectedRowAsync(connection, transaction, identity, bound, token, databaseName).ConfigureAwait(false)
                : null;
        }

        await using DbCommand command = Command(connection, transaction, $"""
            SELECT clock_timestamp(), recorded_at, result_expires_at, protection_expires_at,
                application, environment, scope, operation_name, idempotency_key,
                fingerprint_contract, fingerprint_version, fingerprint, finalized,
                result_contract, result_version, business_decision, result_payload, error_code, error_message
            FROM {settings.Journal}
            WHERE application = @application AND environment = @environment AND scope = @scope
                AND operation_name = @operation AND idempotency_key = @key
                AND claim_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """);
        AddIdentity(command, identity);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return null;
        }
        return ReadRecord(reader, identity);
    }

    private static OperationJournalRecord ReadRecord(DbDataReader reader, OperationIdentity requested,
        OperationJournalTimes? protectedTimes = null, bool? effectiveResultExpired = null)
    {
        DateTimeOffset observed = Timestamp(reader, 0);
        OperationJournalTimes times;
        try
        {
            times = protectedTimes ?? Times(reader, 0);
        }
        catch (ArgumentException)
        {
            return new(requested, null, null, new(observed), reader.GetBoolean(12), isCorrupt: true);
        }

        OperationFingerprint? fingerprint = null;
        bool finalized = reader.GetBoolean(12);
        try
        {
            var actual = new OperationIdentity(reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetString(7), reader.GetString(8));
            if (actual != requested)
            {
                return new(actual, null, null, times, finalized, isCorrupt: true);
            }
            fingerprint = new(new(reader.GetString(9), reader.GetInt32(10)), reader.GetFieldValue<byte[]>(11));
            if (!finalized)
            {
                return new(actual, fingerprint, null, times, isFinalized: false);
            }
            if (times.RecordedAtUtc is null || reader.IsDBNull(13) || reader.IsDBNull(14) || reader.IsDBNull(15))
            {
                return new(actual, fingerprint, null, times, finalized, isCorrupt: true);
            }
            var contract = new OperationContract(reader.GetString(13), reader.GetInt32(14));
            var decision = (OperationBusinessDecision)reader.GetInt16(15);
            if (reader.IsDBNull(16) && reader.IsDBNull(17) && reader.IsDBNull(18))
            {
                return new(actual, fingerprint, null, times, finalized, isCorrupt: !(effectiveResultExpired ?? times.IsResultExpired));
            }
            ReadOnlyMemory<byte>? payload = reader.IsDBNull(16) ? (ReadOnlyMemory<byte>?)null
                : new ReadOnlyMemory<byte>(reader.GetFieldValue<byte[]>(16));
            if (reader.IsDBNull(17) != reader.IsDBNull(18))
            {
                throw new ArgumentException("The retained rejection evidence is incomplete.");
            }

            OperationError? error = reader.IsDBNull(17) ? null
                : new(reader.GetString(17), reader.GetString(18));
            var result = new OperationStoredResult(contract, decision, payload, error);
            return new(actual, fingerprint, result, times, finalized);
        }
        catch (ArgumentException)
        {
            // Invalid retained contract data blocks execution. It is never interpreted as an absent key.
            return new(requested, fingerprint, null, times, finalized, isCorrupt: true);
        }
    }

    internal DbCommand Command(DbConnection connection, DbTransaction transaction, string sql)
    {
        DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = settings.CommandTimeoutSeconds;
        return command;
    }

    private static void Validate(ILocalTransactionContext context, OperationIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(identity);
        if (context.Isolation != TransactionIsolation.ReadCommitted)
        {
            throw new NotSupportedException("The PostgreSQL operation journal supports ReadCommitted only.");
        }
    }

    private static void AddIdentity(DbCommand command, OperationIdentity identity)
    {
        Parameter(command, "application", DbType.String, identity.Application);
        Parameter(command, "environment", DbType.String, identity.Environment);
        Parameter(command, "scope", DbType.String, identity.Scope);
        Parameter(command, "operation", DbType.String, identity.OperationName);
        Parameter(command, "key", DbType.String, identity.Key);
    }

    private static void AddFingerprint(DbCommand command, OperationFingerprint fingerprint)
    {
        Parameter(command, "fingerprint_contract", DbType.String, fingerprint.Contract.Identifier);
        Parameter(command, "fingerprint_version", DbType.Int32, fingerprint.Contract.Version);
        Parameter(command, "fingerprint", DbType.Binary, fingerprint.Digest.ToArray());
    }

    private static void AddResult(DbCommand command, OperationStoredResult result)
    {
        Parameter(command, "result_contract", DbType.String, result.Contract.Identifier);
        Parameter(command, "result_version", DbType.Int32, result.Contract.Version);
        Parameter(command, "business_decision", DbType.Int16, (short)result.Decision);
        Parameter(command, "payload", DbType.Binary, result.Value?.ToArray());
        Parameter(command, "error_code", DbType.String, result.Error?.Code);
        Parameter(command, "error_message", DbType.String, result.Error?.Message);
    }

    private static void AddResource(DbCommand command, string databaseName, string? resourceType, string? resourceIdentifier)
    {
        Parameter(command, "database", DbType.String, databaseName);
        Parameter(command, "resource_type", DbType.String, resourceType);
        Parameter(command, "resource_identifier", DbType.String, resourceIdentifier);
    }

    internal static void Parameter(DbCommand command, string name, DbType type, object? value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static OperationJournalTimes Times(DbDataReader reader, int offset) => new(
        Timestamp(reader, offset), OptionalTimestamp(reader, offset + 1),
        OptionalTimestamp(reader, offset + 2), OptionalTimestamp(reader, offset + 3));

    private static DateTimeOffset Timestamp(DbDataReader reader, int ordinal) => reader.GetFieldValue<DateTimeOffset>(ordinal);

    private static DateTimeOffset? OptionalTimestamp(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Timestamp(reader, ordinal);
}
