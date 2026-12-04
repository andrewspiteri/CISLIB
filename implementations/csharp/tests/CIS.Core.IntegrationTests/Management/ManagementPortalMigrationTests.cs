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
            ["CIS_PORTAL_SESSION_DATABASE"] = ConnectionUrl(runtime, runtimePassword),
            ["CIS_PORTAL_MIGRATION_DATABASE"] = ConnectionUrl(owner, ownerPassword)
        };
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

            string node = System.Environment.GetEnvironmentVariable("CIS_TEST_NODE_EXECUTABLE") ?? "node";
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
        finally
        {
            await ExecuteAsync($"DROP SCHEMA IF EXISTS {schema} CASCADE; DROP ROLE IF EXISTS {runtime}; DROP ROLE IF EXISTS {owner}");
        }

        string ConnectionUrl(string role, string password)
        {
            var source = new NpgsqlConnectionStringBuilder(admin.ConnectionString);
            return new UriBuilder("postgresql", source.Host!, source.Port)
            {
                UserName = role,
                Password = password,
                Path = "/" + source.Database
            }.Uri.AbsoluteUri;
        }

        async Task ExecuteAsync(string sql)
        {
            await using NpgsqlCommand command = admin.CreateCommand(sql);
            _ = await command.ExecuteNonQueryAsync();
        }
    }
}
