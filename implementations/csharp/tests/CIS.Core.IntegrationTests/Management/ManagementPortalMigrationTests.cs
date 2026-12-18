using System.Text.Json;
using CIS.TestSupport;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("RequiresNode")]
[TestCategory("PostgreSql")]
public sealed class ManagementPortalMigrationTests
{
    [TestMethod]
    public async Task LegacySessionsAndKnownExtensionSurvivePreparationWithRestrictedRuntime()
    {
        OwnedPostgresService database = await IntegrationServices.GetPostgresAsync();
        using IDisposable lease = database.AcquireClientLease();
        await using NpgsqlDataSource admin = NpgsqlDataSource.Create(database.CreateConnectionString(4));
        string id = Guid.NewGuid().ToString("N");
        string schema = "cis_portal_" + id;
        string owner = "portal_owner_" + id;
        string runtime = "portal_runtime_" + id;
        string ownerPassword = Guid.NewGuid().ToString("N");
        string runtimePassword = Guid.NewGuid().ToString("N");
        string portal = Path.Combine(ManagementPortalHostTests.RepositoryRoot(), "implementations", "typescript", "applications", "management-portal");
        var credentials = new Dictionary<string, string?>
        {
            ["CIS_PORTAL_RELEASE"] = "portal-native-acceptance",
            ["CIS_PORTAL_SESSION_SCHEMA"] = schema,
            ["CIS_PORTAL_SESSION_DATABASE"] = ConnectionUrl(admin, runtime, runtimePassword),
            ["CIS_PORTAL_MIGRATION_DATABASE"] = ConnectionUrl(admin, owner, ownerPassword)
        };
        Exception? failure = null;
        try
        {
            await ExecuteAsync($"""
                CREATE ROLE {owner} LOGIN PASSWORD '{ownerPassword}';
                CREATE ROLE {runtime} LOGIN PASSWORD '{runtimePassword}';
                CREATE SCHEMA {schema} AUTHORIZATION {owner};
                """);
            string original = await File.ReadAllTextAsync(Path.Combine(portal, "sql", "001-sessions.sql"));
            await ExecuteAsync($"""
                SET ROLE {owner}; SET search_path TO {schema},pg_catalog;
                {original}
                INSERT INTO users (id,name) VALUES ('8a21ca0e-06f3-4eea-916c-3a4dc4e15cd3','Original');
                INSERT INTO sessions ("userId",expires,"sessionToken")
                VALUES ('8a21ca0e-06f3-4eea-916c-3a4dc4e15cd3',clock_timestamp()+interval '1 hour','retained-session');
                RESET ROLE; RESET search_path;
                """);
            string migration = Path.Combine("scripts", "migrate.mts");
            ProcessResult adoption = await ManagementPortalHostTests.RunNodeAsync(portal,
                [migration, "--session-metadata"], credentials);
            using (JsonDocument report = JsonDocument.Parse(adoption.StandardOutput))
            {
                JsonElement history = report.RootElement.GetProperty("history");
                Assert.AreEqual("adopted", history[0].GetProperty("provenance").GetString());
                Assert.AreEqual("applied", history[1].GetProperty("provenance").GetString());
            }
            await ExecuteAsync($"""
                INSERT INTO {schema}.session_metadata (session_id,last_seen_at)
                SELECT id,clock_timestamp() FROM {schema}.sessions WHERE "sessionToken"='retained-session'
                """);
            ProcessResult repeated = await ManagementPortalHostTests.RunNodeAsync(portal, [migration], credentials);
            Assert.AreEqual(adoption.StandardOutput, repeated.StandardOutput);
            var readOnly = new Dictionary<string, string?>(credentials) { ["CIS_PORTAL_MIGRATION_DATABASE"] = null };
            ProcessResult verified = await ManagementPortalHostTests.RunNodeAsync(portal, [migration, "--status"], readOnly);
            Assert.AreEqual(repeated.StandardOutput, verified.StandardOutput);

            string node = System.Environment.GetEnvironmentVariable("CIS_TEST_NODE_EXECUTABLE") ?? "node";
            await AssertSeparateDatabaseRejectedAsync(admin, portal, node, migration, credentials, schema, owner, ownerPassword);
            await AssertRuntimeDisconnectReportedAsync(admin, portal, node, migration, credentials, schema, owner, runtime);

            await ExecuteAsync($"""
                ALTER TABLE {schema}.accounts DROP CONSTRAINT accounts_provider_check;
                ALTER TABLE {schema}.accounts ADD CONSTRAINT accounts_provider_check CHECK (provider = 'cis- management');
                """);
            ProcessResult wrongProvider = await ProcessRunner.RunAsync(node, [migration, "--status"],
                portal, TimeSpan.FromSeconds(20), readOnly);
            Assert.AreNotEqual(0, wrongProvider.ExitCode);
            StringAssert.Contains(wrongProvider.StandardError, "account and token storage checks are incompatible");
            await ExecuteAsync($"""
                ALTER TABLE {schema}.accounts DROP CONSTRAINT accounts_provider_check;
                ALTER TABLE {schema}.accounts ADD CONSTRAINT accounts_provider_check CHECK (provider = 'cis-management');
                """);

            const string laterSql = """
                ALTER TABLE portal_schema_history ADD COLUMN owned_relations text[];
                ALTER TABLE sessions ADD COLUMN note text;
                CREATE TABLE session_labels (session_id uuid PRIMARY KEY REFERENCES sessions(id) ON DELETE CASCADE);
                """;
            string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(laterSql)));
            await ExecuteAsync($"""
                BEGIN;
                SET LOCAL ROLE {owner};
                SET LOCAL search_path TO {schema},pg_catalog;
                {laterSql}
                INSERT INTO portal_schema_history(step,contract,checksum,provenance,owned_relations)
                VALUES ('003-session-labels','portal.sessions.v1','{digest}','applied',ARRAY['session_labels']);
                COMMIT;
                """);
            ProcessResult later = await ManagementPortalHostTests.RunNodeAsync(portal, [migration, "--status"], readOnly);
            using (JsonDocument report = JsonDocument.Parse(later.StandardOutput))
            {
                JsonElement history = report.RootElement.GetProperty("history");
                Assert.AreEqual(3, history.GetArrayLength());
                Assert.AreEqual("003-session-labels", history[2].GetProperty("step").GetString());
                Assert.AreEqual(digest, history[2].GetProperty("checksum").GetString());
            }
            ProcessResult repeatLater = await ManagementPortalHostTests.RunNodeAsync(portal, [migration], credentials);
            Assert.AreEqual(later.StandardOutput, repeatLater.StandardOutput);

            var clientSettings = new NpgsqlConnectionStringBuilder(admin.ConnectionString)
            {
                Username = runtime,
                Password = runtimePassword,
                Pooling = false
            };
            await using (var client = NpgsqlDataSource.Create(clientSettings.ConnectionString))
            {
                await using NpgsqlCommand read = client.CreateCommand($"SELECT \"sessionToken\" FROM {schema}.sessions");
                Assert.AreEqual("retained-session", await read.ExecuteScalarAsync());
                await using NpgsqlCommand stamp = client.CreateCommand($"DELETE FROM {schema}.portal_schema_history");
                PostgresException denied = await Assert.ThrowsExactlyAsync<PostgresException>(() => stamp.ExecuteNonQueryAsync());
                Assert.AreEqual(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            }

            await ExecuteAsync($"GRANT UPDATE (contract) ON {schema}.portal_schema_history TO {runtime}");
            ProcessResult untrusted = await ProcessRunner.RunAsync(node, [migration, "--status"],
                portal, TimeSpan.FromSeconds(20), readOnly);
            Assert.AreNotEqual(0, untrusted.ExitCode);
            StringAssert.Contains(untrusted.StandardError, "protected schema-owner provenance");
            await ExecuteAsync($"REVOKE UPDATE (contract) ON {schema}.portal_schema_history FROM {runtime}");

            await ExecuteAsync($"UPDATE {schema}.portal_schema_history SET contract='portal.sessions.v2' WHERE step='003-session-labels'");
            ProcessResult incompatible = await ProcessRunner.RunAsync(node, [migration, "--status"],
                portal, TimeSpan.FromSeconds(20), readOnly);
            Assert.AreNotEqual(0, incompatible.ExitCode);
            StringAssert.Contains(incompatible.StandardError, "migration history is inconsistent or incompatible");
            await ExecuteAsync($"UPDATE {schema}.portal_schema_history SET contract='portal.sessions.v1' WHERE step='003-session-labels'");

            await ExecuteAsync($"CREATE TABLE {schema}.foreign_table(id integer)");
            ProcessResult blocked = await ProcessRunner.RunAsync(node,
                [Path.Combine("scripts", "deploy-local.mts")], portal, TimeSpan.FromSeconds(20), credentials);
            Assert.AreNotEqual(0, blocked.ExitCode);
            StringAssert.Contains(blocked.StandardError, "foreign or incompatible relations");
            await ExecuteAsync($"DROP TABLE {schema}.foreign_table");
            _ = await ManagementPortalHostTests.RunNodeAsync(portal, [migration], credentials);
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            try
            {
                await ExecuteAsync($"DROP SCHEMA IF EXISTS {schema} CASCADE; DROP ROLE IF EXISTS {runtime}; DROP ROLE IF EXISTS {owner}");
            }
            catch (Exception cleanup) when (failure is not null)
            {
                throw new AggregateException("Portal migration verification and cleanup both failed.", failure, cleanup);
            }
        }

        async Task ExecuteAsync(string sql)
        {
            await using NpgsqlCommand command = admin.CreateCommand(sql);
            _ = await command.ExecuteNonQueryAsync();
        }
    }

    [TestMethod]
    public async Task ReadOnlyRuntimeOnPrimaryBlocksPreparationAndStatusUntilRoleIsWritable()
    {
        OwnedPostgresService database = await IntegrationServices.GetPostgresAsync();
        using IDisposable lease = database.AcquireClientLease();
        await using NpgsqlDataSource admin = NpgsqlDataSource.Create(database.CreateConnectionString(4));
        string id = Guid.NewGuid().ToString("N");
        string schema = "cis_portal_" + id;
        string owner = "portal_owner_" + id;
        string runtime = "portal_runtime_" + id;
        string ownerPassword = Guid.NewGuid().ToString("N");
        string runtimePassword = Guid.NewGuid().ToString("N");
        string portal = Path.Combine(ManagementPortalHostTests.RepositoryRoot(), "implementations", "typescript", "applications", "management-portal");
        string migration = Path.Combine("scripts", "migrate.mts");
        string node = System.Environment.GetEnvironmentVariable("CIS_TEST_NODE_EXECUTABLE") ?? "node";
        var credentials = new Dictionary<string, string?>
        {
            ["CIS_PORTAL_RELEASE"] = "portal-runtime-write-readiness",
            ["CIS_PORTAL_SESSION_SCHEMA"] = schema,
            ["CIS_PORTAL_SESSION_DATABASE"] = ConnectionUrl(admin, runtime, runtimePassword),
            ["CIS_PORTAL_MIGRATION_DATABASE"] = ConnectionUrl(admin, owner, ownerPassword)
        };
        var runtimeOnly = new Dictionary<string, string?>(credentials) { ["CIS_PORTAL_MIGRATION_DATABASE"] = null };
        Exception? failure = null;
        try
        {
            await ExecuteAsync($"""
                CREATE ROLE {owner} LOGIN PASSWORD '{ownerPassword}';
                CREATE ROLE {runtime} LOGIN PASSWORD '{runtimePassword}';
                CREATE SCHEMA {schema} AUTHORIZATION {owner};
                """);
            ProcessResult installed = await ManagementPortalHostTests.RunNodeAsync(portal, [migration], credentials);

            await ExecuteAsync($"ALTER ROLE {runtime} SET default_transaction_read_only TO on");
            var clientSettings = new NpgsqlConnectionStringBuilder(admin.ConnectionString)
            {
                Username = runtime,
                Password = runtimePassword,
                Pooling = false
            };
            await using var client = NpgsqlDataSource.Create(clientSettings.ConnectionString);
            await using NpgsqlCommand write = client.CreateCommand($"INSERT INTO {schema}.users (name) VALUES ('Recovered session user')");
            PostgresException denied = await Assert.ThrowsExactlyAsync<PostgresException>(() => write.ExecuteNonQueryAsync());
            Assert.AreEqual(PostgresErrorCodes.ReadOnlySqlTransaction, denied.SqlState);

            await AssertRejectedAsync([migration, "--session-metadata"], credentials, "credentials");
            await AssertRejectedAsync([migration, "--status"], runtimeOnly, "runtime verification");
            await using NpgsqlCommand extensionAbsent = admin.CreateCommand($"SELECT to_regclass('{schema}.session_metadata') IS NULL");
            Assert.AreEqual(true, await extensionAbsent.ExecuteScalarAsync());

            await ExecuteAsync($"ALTER ROLE {runtime} RESET default_transaction_read_only");
            ProcessResult restored = await ManagementPortalHostTests.RunNodeAsync(portal, [migration, "--status"], runtimeOnly);
            Assert.AreEqual(installed.StandardOutput, restored.StandardOutput);
            Assert.AreEqual(1, await write.ExecuteNonQueryAsync());
            ProcessResult extended = await ManagementPortalHostTests.RunNodeAsync(portal, [migration, "--session-metadata"], credentials);
            ProcessResult verified = await ManagementPortalHostTests.RunNodeAsync(portal, [migration, "--status", "--session-metadata"], runtimeOnly);
            Assert.AreEqual(extended.StandardOutput, verified.StandardOutput);
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            try
            {
                await ExecuteAsync($"DROP SCHEMA IF EXISTS {schema} CASCADE; DROP ROLE IF EXISTS {runtime}; DROP ROLE IF EXISTS {owner}");
            }
            catch (Exception cleanup) when (failure is not null)
            {
                throw new AggregateException("Portal runtime verification and cleanup both failed.", failure, cleanup);
            }
        }

        async Task AssertRejectedAsync(string[] arguments, Dictionary<string, string?> environment, string phase)
        {
            ProcessResult rejected = await ProcessRunner.RunAsync(node, arguments, portal, TimeSpan.FromSeconds(20), environment);
            Assert.AreNotEqual(0, rejected.ExitCode);
            Assert.IsTrue(rejected.OutputDrained);
            Assert.AreEqual(string.Empty, rejected.StandardOutput.Trim());
            using JsonDocument report = JsonDocument.Parse(rejected.StandardError);
            Assert.AreEqual(phase, report.RootElement.GetProperty("phase").GetString());
            Assert.AreEqual("failed", report.RootElement.GetProperty("outcome").GetString());
            StringAssert.Contains(report.RootElement.GetProperty("detail").GetString(), "requires read-write PostgreSQL transactions by default");
        }

        async Task ExecuteAsync(string sql)
        {
            await using NpgsqlCommand command = admin.CreateCommand(sql);
            _ = await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task AssertSeparateDatabaseRejectedAsync(
        NpgsqlDataSource primary, string portal, string node, string migration, Dictionary<string, string?> credentials,
        string schema, string owner, string ownerPassword)
    {
        await using OwnedPostgresService otherDatabase = await OwnedPostgresService.CreateDedicatedAsync();
        using IDisposable lease = otherDatabase.AcquireClientLease();
        await using NpgsqlDataSource other = NpgsqlDataSource.Create(otherDatabase.CreateConnectionString(2));
        const string identity = "SELECT datname || ':' || oid::text FROM pg_database WHERE datname=current_database()";
        await using NpgsqlCommand primaryIdentity = primary.CreateCommand(identity);
        await using NpgsqlCommand otherIdentity = other.CreateCommand(identity);
        Assert.AreEqual(await primaryIdentity.ExecuteScalarAsync(), await otherIdentity.ExecuteScalarAsync());
        await using NpgsqlCommand seed = other.CreateCommand($"""
            CREATE ROLE {owner} LOGIN PASSWORD '{ownerPassword}';
            CREATE SCHEMA {schema} AUTHORIZATION {owner};
            """);
        _ = await seed.ExecuteNonQueryAsync();
        var wrongDatabase = new Dictionary<string, string?>(credentials)
        {
            ["CIS_PORTAL_MIGRATION_DATABASE"] = ConnectionUrl(other, owner, ownerPassword)
        };
        ProcessResult rejected = await ProcessRunner.RunAsync(node, [migration], portal, TimeSpan.FromSeconds(20), wrongDatabase);
        Assert.AreNotEqual(0, rejected.ExitCode);
        using JsonDocument result = JsonDocument.Parse(rejected.StandardError);
        Assert.AreEqual("credentials", result.RootElement.GetProperty("phase").GetString());
        StringAssert.Contains(result.RootElement.GetProperty("detail").GetString(), "same authoritative PostgreSQL primary");
        await using NpgsqlCommand tables = other.CreateCommand($"SELECT to_regclass('{schema}.portal_schema_history') IS NULL");
        Assert.AreEqual(true, await tables.ExecuteScalarAsync());
    }

    private static async Task AssertRuntimeDisconnectReportedAsync(
        NpgsqlDataSource admin, string portal, string node, string migration, Dictionary<string, string?> credentials,
        string schema, string owner, string runtime)
    {
        await using NpgsqlConnection blocker = await admin.OpenConnectionAsync();
        await using NpgsqlTransaction transaction = await blocker.BeginTransactionAsync();
        await using NpgsqlCommand lockCommand = new($"SELECT pg_advisory_xact_lock(hashtext('cislib.portal.schema:{schema}'))",
            blocker, transaction);
        _ = await lockCommand.ExecuteNonQueryAsync();
        Task<ProcessResult> preparation = ProcessRunner.RunAsync(node, [migration], portal, TimeSpan.FromSeconds(20), credentials);
        Exception? observationFailure = null;
        ProcessResult? result = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using NpgsqlCommand waiter = admin.CreateCommand($"""
                SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE usename='{owner}' AND wait_event='advisory')
                """);
            while (await waiter.ExecuteScalarAsync(timeout.Token) is not true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }
            await using NpgsqlCommand disconnect = admin.CreateCommand($"""
                SELECT pg_terminate_backend(pid,1000) FROM pg_stat_activity WHERE usename='{runtime}' AND state='idle'
                """);
            Assert.AreEqual(true, await disconnect.ExecuteScalarAsync(timeout.Token));
        }
        catch (Exception failure)
        {
            observationFailure = failure;
            throw;
        }
        finally
        {
            try
            {
                await transaction.RollbackAsync();
            }
            finally
            {
                try
                {
                    result = await preparation;
                }
                catch (Exception cleanup) when (observationFailure is not null)
                {
                    throw new AggregateException("Portal disconnect observation and preparation settlement both failed.", observationFailure, cleanup);
                }
            }
        }
        Assert.IsNotNull(result);
        Assert.AreNotEqual(0, result.ExitCode);
        Assert.AreEqual(string.Empty, result.StandardOutput.Trim());
        using JsonDocument report = JsonDocument.Parse(result.StandardError);
        Assert.AreEqual("failed", report.RootElement.GetProperty("outcome").GetString());
        Assert.IsTrue(report.RootElement.GetProperty("phase").GetString() is "preparation" or "runtime verification");
        Assert.IsFalse(string.IsNullOrWhiteSpace(report.RootElement.GetProperty("detail").GetString()));
    }

    private static string ConnectionUrl(NpgsqlDataSource dataSource, string role, string password)
    {
        var source = new NpgsqlConnectionStringBuilder(dataSource.ConnectionString);
        return new UriBuilder("postgresql", source.Host!, source.Port)
        {
            UserName = role,
            Password = password,
            Path = "/" + source.Database
        }.Uri.AbsoluteUri;
    }
}
