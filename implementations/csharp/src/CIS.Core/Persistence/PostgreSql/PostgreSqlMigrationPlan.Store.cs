using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CIS.Transactions;

namespace CIS.Persistence.PostgreSql;

public sealed partial class PostgreSqlMigrationPlan
{
    private static PostgreSqlMigrationModule[] Resolve(IEnumerable<PostgreSqlMigrationModule> definitions)
    {
        var known = new Dictionary<string, PostgreSqlMigrationModule>(StringComparer.Ordinal);
        foreach (PostgreSqlMigrationModule module in definitions)
        {
            ArgumentNullException.ThrowIfNull(module);
            ArgumentNullException.ThrowIfNull(module.Recognize);
            ArgumentNullException.ThrowIfNull(module.Verify);
            ValidateToken(module.Name);
            ValidateToken(module.Contract);
            _ = PostgreSqlMigrationContext.QuoteIdentifier(module.Schema);
            if (module.Activate is not null && module.VerifyActivation is null)
            {
                throw new ArgumentException("Activation requires a durable verification callback.", nameof(definitions));
            }
            PostgreSqlMigrationStep install = Freeze(module.Installation);
            if (!install.Transactional || install.Batch is not null)
            {
                throw new ArgumentException("Fresh installation must be transactional.", nameof(definitions));
            }
            PostgreSqlMigrationStep[] steps = module.Steps.Select(Freeze).ToArray();
            if (steps.Length > 256 || steps.Prepend(install).Select(step => step.Id).Distinct(StringComparer.Ordinal).Count() != steps.Length + 1)
            {
                throw new ArgumentException("A module has too many or conflicting migration steps.", nameof(definitions));
            }
            if (!known.TryAdd(module.Name, module with
            {
                Installation = install,
                Steps = steps,
                DependsOn = [.. module.DependsOn]
            }))
            {
                throw new ArgumentException($"Conflicting migration module {module.Name}.", nameof(definitions));
            }
        }
        if (known.Count is < 1 or > 32)
        {
            throw new ArgumentException("Register one to 32 modules per PostgreSQL database.", nameof(definitions));
        }

        var ordered = new List<PostgreSqlMigrationModule>(known.Count);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in known.Keys.Order(StringComparer.Ordinal))
        {
            Visit(name);
        }
        return [.. ordered];

        void Visit(string name)
        {
            if (visited.Contains(name))
            {
                return;
            }
            if (!known.TryGetValue(name, out PostgreSqlMigrationModule? module))
            {
                throw new ArgumentException("A required migration module is missing.", nameof(definitions));
            }
            if (!visiting.Add(name))
            {
                throw new ArgumentException($"Migration module dependency cycle at {name}.", nameof(definitions));
            }
            foreach (string dependency in module.DependsOn)
            {
                Visit(dependency);
            }
            visiting.Remove(name);
            visited.Add(name);
            ordered.Add(module);
        }
    }

    private static PostgreSqlMigrationStep Freeze(PostgreSqlMigrationStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentException.ThrowIfNullOrWhiteSpace(step.Content);
        ArgumentNullException.ThrowIfNull(step.Apply);
        ValidateToken(step.Id);
        if ((step.Batch is not null && !step.Transactional)
            || ((!step.Transactional || step.AdoptFrom.Count != 0) && step.Verify is null))
        {
            throw new ArgumentException("Nontransactional or adopted steps require actual state verification, and batches require transactions.");
        }
        foreach (string baseline in step.AdoptFrom)
        {
            ValidateToken(baseline);
        }
        return step with
        {
            AdoptFrom = [.. step.AdoptFrom]
        };
    }

    private static void ValidateToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!TokenPattern().IsMatch(token))
        {
            throw new ArgumentException("Migration identifiers have 1–128 ASCII letters, digits, dots, underscores or hyphens.");
        }
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9._-]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    private async Task<DbConnection> OpenAsync(DbDataSource source, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(options.StatementTimeout);
        DbConnection connection = await source.OpenConnectionAsync(budget.Token).ConfigureAwait(false);
        try
        {
            PostgreSqlMigrationContext context = Context(connection);
            await using DbCommand settings = context.Command("SET search_path TO pg_catalog");
            _ = await settings.ExecuteNonQueryAsync(budget.Token).ConfigureAwait(false);
            await SetTimeoutAsync(context, "lock_timeout", options.LockTimeout, false, budget.Token).ConfigureAwait(false);
            await SetTimeoutAsync(context, "statement_timeout", options.StatementTimeout, false, budget.Token).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task SetTimeoutAsync(PostgreSqlMigrationContext context, string setting, TimeSpan timeout, bool local,
        CancellationToken token)
    {
        string milliseconds = ((long)timeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        await using DbCommand command = context.Command("SELECT set_config(@setting,@timeout,@local)",
            ("setting", setting), ("timeout", milliseconds), ("local", local));
        _ = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
    }

    private async Task AcquireAsync(DbConnection connection, string schema, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using DbCommand command = Context(connection).Command("SELECT pg_advisory_lock(hashtextextended(@key,0))",
            ("key", LockName(schema)));
        command.CommandTimeout = CommandSeconds(options.LockTimeout);
        _ = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
    }

    private async Task ReleaseAsync(DbConnection connection)
    {
        using var budget = new CancellationTokenSource(options.LockTimeout);
        // Also clears a lock acquired just as client cancellation was observed.
        if (connection.State == System.Data.ConnectionState.Open)
        {
            try
            {
                await using DbCommand command = Context(connection).Command("SELECT pg_advisory_unlock_all()");
                command.CommandTimeout = CommandSeconds(options.LockTimeout);
                _ = await command.ExecuteScalarAsync(budget.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (TransactionText.IsOrdinary(error))
            {
                // Disposal closes the lease. A PostgreSQL data source must reset pooled sessions.
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private static string LockName(string schema) => $"cislib.migrations:{schema}";

    private async Task RequireWritablePrimaryAsync(DbConnection connection, CancellationToken token)
    {
        await using DbCommand command = Context(connection).Command("""
            SELECT NOT pg_catalog.pg_is_in_recovery()
                AND pg_catalog.current_setting('default_transaction_read_only') = 'off'
            """);
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException("PostgreSQL preparation and runtime require a writable primary.");
        }
    }

    private async Task VerifyDatabasePairAsync(DbConnection deployment, DbConnection observer, DatabaseIdentity database,
        DatabaseIdentity runtime, CancellationToken token)
    {
        const string mismatch = "Preparation and runtime must use the same PostgreSQL database with distinct credentials.";
        if (database.Name != runtime.Name || database.Oid != runtime.Oid || database.Role == runtime.Role || database.Login == runtime.Login)
        {
            throw new PostgreSqlMigrationException(mismatch);
        }
        await RequireWritablePrimaryAsync(deployment, token).ConfigureAwait(false);
        await RequireWritablePrimaryAsync(observer, token).ConfigureAwait(false);

        // The two-integer advisory key space is database-local and separate from the schema locks.
        // ReleaseAsync clears the deployment lock. The observer probe releases any lock at the end of its standalone statement.
        byte[] nonce = RandomNumberGenerator.GetBytes(sizeof(long));
        int first = BitConverter.ToInt32(nonce, 0);
        int second = BitConverter.ToInt32(nonce, sizeof(int));
        await using DbCommand hold = Context(deployment).Command("SELECT pg_catalog.pg_try_advisory_lock(@first,@second)",
            ("first", first), ("second", second));
        if (await hold.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException("Could not establish the PostgreSQL database identity.");
        }

        await using DbCommand probe = Context(observer).Command("SELECT pg_catalog.pg_try_advisory_xact_lock(@first,@second)",
            ("first", first), ("second", second));
        if (await probe.ExecuteScalarAsync(token).ConfigureAwait(false) is not false)
        {
            throw new PostgreSqlMigrationException(mismatch);
        }
    }

    private async Task<DatabaseIdentity> IdentityAsync(DbConnection connection, CancellationToken token)
    {
        await using DbCommand command = Context(connection).Command("""
            SELECT d.datname, d.oid::bigint, current_user, session_user
            FROM pg_catalog.pg_database d WHERE d.datname=pg_catalog.current_database()
            """);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new PostgreSqlMigrationException("The selected PostgreSQL database identity could not be verified.");
        }
        return new(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3));
    }

    private sealed record DatabaseIdentity(string Name, long Oid, string Role, string Login);

    private static string HistoryTable(string schema) => PostgreSqlMigrationContext.QuoteIdentifier(schema) + ".cis_migration_history";

    private static async Task CreateHistoryAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await using DbCommand command = context.Command($"""
            CREATE TABLE IF NOT EXISTS {HistoryTable(context.Schema)}
            (
                module text COLLATE "C" NOT NULL CHECK (length(module) BETWEEN 1 AND 128),
                step text COLLATE "C" NOT NULL CHECK (length(step) BETWEEN 1 AND 128),
                contract text COLLATE "C" NOT NULL CHECK (length(contract) BETWEEN 1 AND 128),
                checksum text NOT NULL CHECK (length(checksum)=64 AND checksum !~ '[^0-9a-f]'),
                provenance text NOT NULL CHECK (provenance IN ('installed','adopted','applied')),
                baseline text NOT NULL CHECK (length(baseline) BETWEEN 1 AND 128),
                completed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                PRIMARY KEY (module,step)
            )
            """);
        _ = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static async Task GrantHistoryAsync(PostgreSqlMigrationContext context, string role, CancellationToken token)
    {
        string table = HistoryTable(context.Schema);
        await using DbCommand check = context.Command("""
            SELECT has_table_privilege(@role::name,@table,'SELECT')
               AND NOT has_table_privilege(@role::name,@table,'INSERT,UPDATE,DELETE,TRUNCATE,TRIGGER,MAINTAIN')
               AND NOT has_any_column_privilege(@role::name,@table,'INSERT,UPDATE')
               AND NOT EXISTS (
                   SELECT 1 FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) acl
                    WHERE c.oid=to_regclass(@table) AND acl.grantee=0 AND acl.privilege_type NOT IN ('SELECT','REFERENCES'))
            """,
            ("role", role), ("table", table));
        if (await check.ExecuteScalarAsync(token).ConfigureAwait(false) is true)
        {
            return;
        }
        string quoted = role.Replace("\"", "\"\"", StringComparison.Ordinal);
        await using DbCommand grant = context.Command($"""
            REVOKE ALL ON {table} FROM PUBLIC, "{quoted}";
            GRANT SELECT ON {table} TO "{quoted}";
            """);
        _ = await grant.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static async Task RequireReadOnlyHistoryAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await using DbCommand command = context.Command("""
            SELECT has_schema_privilege(@schema,'USAGE') AND NOT has_schema_privilege(@schema,'CREATE')
               AND has_table_privilege(@table,'SELECT')
               AND NOT has_table_privilege(@table,'INSERT,UPDATE,DELETE,TRUNCATE,TRIGGER,MAINTAIN')
               AND NOT has_any_column_privilege(@table,'INSERT,UPDATE')
               AND EXISTS (
                   SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                   WHERE c.oid=to_regclass(@table)
                     AND NOT pg_has_role(session_user,c.relowner,'MEMBER')
                     AND NOT pg_has_role(session_user,n.nspowner,'MEMBER'))
            """, ("schema", context.Schema), ("table", HistoryTable(context.Schema)));
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException("Runtime credentials require schema usage and read-only migration history access.");
        }
    }

    private static async Task RecordAsync(PostgreSqlMigrationContext context, PostgreSqlMigrationModule module,
        PostgreSqlMigrationStep step, string provenance, string baseline, CancellationToken token)
    {
        ValidateToken(baseline);
        await using DbCommand command = context.Command($"""
            INSERT INTO {HistoryTable(context.Schema)} (module,step,contract,checksum,provenance,baseline)
            VALUES (@module,@step,@contract,@checksum,@provenance,@baseline)
            """, ("module", module.Name), ("step", step.Id), ("contract", module.Contract),
            ("checksum", Checksum(step)), ("provenance", provenance), ("baseline", baseline));
        _ = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static async Task<List<PostgreSqlMigrationHistory>> ReadHistoryAsync(PostgreSqlMigrationContext context,
        PostgreSqlMigrationModule module, CancellationToken token)
    {
        string table = HistoryTable(module.Schema);
        var history = new List<PostgreSqlMigrationHistory>();
        await using (DbCommand exists = context.Command("SELECT to_regclass(@table) IS NOT NULL", ("table", table)))
        {
            if (await exists.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
            {
                return history;
            }
        }
        await using (DbCommand shape = context.Command("""
            SELECT EXISTS (
                SELECT 1 FROM pg_class c JOIN pg_constraint p ON p.conrelid=c.oid
                    JOIN pg_index i ON i.indexrelid=p.conindid
                 WHERE c.oid=to_regclass(@table) AND c.relkind='r' AND c.relpersistence='p' AND NOT c.relrowsecurity
                   AND p.contype='p' AND i.indisvalid AND i.indisready AND i.indislive
                   AND pg_get_constraintdef(p.oid)='PRIMARY KEY (module, step)'
                   AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid=c.oid AND NOT t.tgisinternal))
            """, ("table", table)))
        {
            if (await shape.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
            {
                throw new PostgreSqlMigrationException($"Malformed history registry for {module.Name}.");
            }
        }
        await using DbCommand command = context.Command($"""
            SELECT step,checksum,provenance,baseline,contract FROM {table} WHERE module=@module ORDER BY step
            """, ("module", module.Name));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var item = new PostgreSqlMigrationHistory(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
            if (!TokenPattern().IsMatch(item.Id) || !TokenPattern().IsMatch(item.Baseline)
                || item.Provenance is not ("installed" or "adopted" or "applied")
                || item.Checksum.Length != 64 || item.Checksum.Any(character => !char.IsAsciiHexDigitLower(character)))
            {
                throw new PostgreSqlMigrationException($"Malformed history for {module.Name}.");
            }
            if (reader.GetString(4) != module.Contract)
            {
                throw new PostgreSqlMigrationException($"Incompatible persisted runtime contract for {module.Name}.");
            }
            history.Add(item);
        }
        CheckHistory(module, history);
        var known = module.Steps.Prepend(module.Installation).Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        return [.. history.Where(item => known.Contains(item.Id)), .. history.Where(item => !known.Contains(item.Id)).Take(128)];
    }

    private static void CheckHistory(PostgreSqlMigrationModule module, List<PostgreSqlMigrationHistory> history)
    {
        if (history.Count == 0)
        {
            return;
        }
        Dictionary<string, PostgreSqlMigrationHistory> byId = history.ToDictionary(item => item.Id, StringComparer.Ordinal);
        if (!byId.TryGetValue(module.Installation.Id, out PostgreSqlMigrationHistory? install)
            || install.Provenance is not ("installed" or "adopted")
            || (install.Provenance == "installed") != (install.Baseline == "fresh")
            || history.Any(item => item.Baseline != install.Baseline || (item.Id != install.Id && item.Provenance == "installed")))
        {
            throw new PostgreSqlMigrationException($"History has inconsistent installation provenance for {module.Name}.");
        }
        bool pending = false;
        foreach (PostgreSqlMigrationStep step in module.Steps.Prepend(module.Installation))
        {
            if (!byId.TryGetValue(step.Id, out PostgreSqlMigrationHistory? item))
            {
                pending = true;
                continue;
            }
            if (item.Checksum != Checksum(step))
            {
                throw new PostgreSqlMigrationException($"Migration content changed for {module.Name}/{step.Id}.");
            }
            if (pending)
            {
                throw new PostgreSqlMigrationException($"History is missing a required predecessor of {module.Name}/{step.Id}.");
            }
        }
    }
}
