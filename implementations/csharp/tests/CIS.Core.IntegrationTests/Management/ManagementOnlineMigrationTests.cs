using System.Security.Cryptography;
using CIS.Management.Service;
using CIS.Management.Service.Persistence;
using CIS.Persistence.PostgreSql;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed class ManagementOnlineMigrationTests
{
    [TestMethod]
    public async Task LegacyVersionElevenAdoptsWithoutRecreatingAuthorityOrCatalog()
    {
        await using ManagementDatabaseFixture fixture = await ManagementDatabaseFixture.CreateAsync();
        string role = "mgmt_adopt_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string schema = fixture.Options.Schema;
        await fixture.SqlAsync($"""
            CREATE ROLE "{role}" LOGIN PASSWORD '{password}' NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
            GRANT USAGE ON SCHEMA "{schema}" TO "{role}";
            GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA "{schema}" TO "{role}";
            REVOKE INSERT,UPDATE,DELETE ON {fixture.Table("management_schema_version")} FROM "{role}";
            """);
        try
        {
            var runtimeConnection = new NpgsqlConnectionStringBuilder(fixture.Source.ConnectionString)
            {
                Username = role,
                Password = password
            };
            await using NpgsqlDataSource runtime = NpgsqlDataSource.Create(runtimeConnection.ConnectionString);
            PostgreSqlMigrationModule management = ManagementSchema.GetMigrationModule(schema, new(), "operations", "messaging")
                with
            {
                DependsOn = []
            };
            var plan = new PostgreSqlMigrationPlan("management-existing-v11", [management]);
            string identity = await IdentitiesAsync();
            PostgreSqlMigrationResult adopted = await plan.PrepareAsync(fixture.Source, runtime);
            Assert.IsTrue(adopted.Succeeded, $"{adopted.Outcome} {adopted.Step} {adopted.Detail}");
            PostgreSqlMigrationStatus status = adopted.Modules.Single();
            Assert.IsTrue(status.Completed.Any(item => item.Id == "management.rule-engine-counters.1"
                && item.Baseline == "legacy-11" && item.Provenance == "adopted"));
            Assert.AreEqual(identity, await IdentitiesAsync());
            Assert.AreEqual(11L, await fixture.ScalarAsync($"SELECT version FROM {fixture.Table("management_schema_version")}"));
            Assert.IsTrue((await plan.ValidateAsync(runtime)).Succeeded);

            // Both the deployment gate and startup read the legacy marker with the runtime login.
            await fixture.SqlAsync($"REVOKE SELECT ON {fixture.Table("management_schema_version")} FROM \"{role}\"");
            PostgreSqlMigrationResult refusedPreparation = await plan.PrepareAsync(fixture.Source, runtime);
            PostgreSqlMigrationResult refusedStartup = await plan.ValidateAsync(runtime);
            AssertMarkerDenied(refusedPreparation);
            AssertMarkerDenied(refusedStartup);
            await fixture.SqlAsync($"GRANT SELECT ON {fixture.Table("management_schema_version")} TO \"{role}\"");
            Assert.IsTrue((await plan.ValidateAsync(runtime)).Succeeded);
        }
        finally
        {
            await fixture.SqlAsync($"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\"");
        }

        static void AssertMarkerDenied(PostgreSqlMigrationResult result)
        {
            Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, result.Outcome);
            Assert.AreEqual("management/verification", result.Step);
            StringAssert.Contains(result.Detail ?? "", "42501");
        }

        async Task<string> IdentitiesAsync()
        {
            await using NpgsqlCommand command = fixture.Source.CreateCommand($"""
                SELECT concat(a.authority_id,':',c.catalog_id)
                FROM {fixture.Table("management_authority")} a CROSS JOIN {fixture.Table("configuration_catalog")} c
                """);
            return (string)(await command.ExecuteScalarAsync())!;
        }
    }

    [TestMethod]
    public async Task LegacyReleaseBackfillResumesAcrossPublicationAndNativeQuotaCleanup()
    {
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false);
        string T(string table) => $"\"{fixture.Options.Persistence.Schema}\".\"{table}\"";
        const string ruleset = "11000000-0000-0000-0000-000000000001";
        const string definition = "12000000-0000-0000-0000-000000000001";
        const string binding = "13000000-0000-0000-0000-000000000001";
        string ReleaseId(int value) => $"14000000-0000-0000-0000-00000000000{value}";
        string VersionId(int value) => $"15000000-0000-0000-0000-00000000000{value}";
        string LegacyRelease(int value, bool pinned) => $"""
            INSERT INTO {T("rule_engine_version")}(ruleset_key,version_id,schema_revision,edit_revision,definition,saved_at)
                VALUES ('{ruleset}','{VersionId(value)}','1',{value + 1},'\x11',clock_timestamp());
            INSERT INTO {T("rule_engine_deployed_version")}(ruleset_key,version_id,first_assigned_at)
                VALUES ('{ruleset}','{VersionId(value)}',clock_timestamp());
            INSERT INTO {T("configuration_release")}(release_id,binding_id,actor,created_at,reason,encoded_bytes,logical_bytes,pinned)
                VALUES ('{ReleaseId(value)}','{binding}','owner',clock_timestamp(),'reason',2,264,{pinned});
            INSERT INTO {T("rule_engine_deployment_release")}(release_id,ruleset_key,version_id)
                VALUES ('{ReleaseId(value)}','{ruleset}','{VersionId(value)}');
            """;

        await using (NpgsqlCommand legacy = fixture.Source.CreateCommand($"""
            DROP TABLE {T("cis_migration_history")};
            DROP FUNCTION {T("management_preserve_legacy_release_link")}() CASCADE;
            DROP FUNCTION {T("management_capture_pending_release_cleanup")}() CASCADE;
            DROP FUNCTION {T("management_settle_release_cleanup_credit")}() CASCADE;
            DROP FUNCTION {T("management_assign_counter_visibility")}() CASCADE;
            DROP TABLE {T("rule_engine_release_history")},{T("rule_engine_counter_reset")},{T("rule_engine_counter_execution")},
                {T("rule_engine_counter")},{T("rule_engine_counter_scope")},{T("rule_engine_execution_event")},
                {T("rule_engine_execution_rejection")},{T("rule_engine_execution")};
            ALTER TABLE {T("rule_engine_identity")} DROP COLUMN counter_visible_from_revision;
            ALTER TABLE {T("rule_engine_ruleset")} DROP COLUMN deployment_requested_at, DROP COLUMN deployment_requested_generation;
            ALTER TABLE {T("rule_engine_version")} DROP COLUMN version_note;
            ALTER TABLE {T("management_schema_version")} DROP CONSTRAINT management_schema_version_version_check;
            UPDATE {T("management_schema_version")} SET version=7;
            ALTER TABLE {T("management_schema_version")} ADD CONSTRAINT management_schema_version_version_check CHECK(version=7);
            INSERT INTO {T("configuration_definition")}(definition_id,configuration_id,schema_version,definition_body,definition_digest,logical_bytes)
                VALUES ('{definition}','test',1,'\x11',decode(repeat('00',32),'hex'),1);
            INSERT INTO {T("configuration_binding")}(binding_id,application_id,definition_id,host_scope,logical_bytes)
                VALUES ('{binding}','{fixture.ApplicationA}','{definition}','application',1);
            INSERT INTO {T("rule_engine_ruleset")}(ruleset_key,application_id,ruleset_id,configuration_id,active_schema_revision,
                display_name,enabled,edit_revision,configuration_binding_id)
                VALUES ('{ruleset}','{fixture.ApplicationA}','test','test','1','Test',true,4,'{binding}');
            INSERT INTO {T("rule_engine_schema")}(ruleset_key,schema_revision,definition) VALUES ('{ruleset}','1','\x11');
            {LegacyRelease(1, true)}
            {LegacyRelease(2, false)}
            {LegacyRelease(3, true)}
            UPDATE {T("configuration_catalog")} SET manifest_digest='fixture',quota_bytes=792,used_bytes=792,retained_releases=0 WHERE singleton;
            """))
        {
            await legacy.ExecuteNonQueryAsync();
        }

        await using NpgsqlDataSource runtime = NpgsqlDataSource.Create(fixture.Options.ConnectionString);
        PostgreSqlMigrationPlan bounded = ManagementDatabase.CreatePlan(fixture.Options, new()
        {
            BatchSize = 1,
            MaxBatches = 1
        });
        PostgreSqlMigrationResult partial = await bounded.PrepareAsync(fixture.Source, runtime);
        Assert.AreEqual(PostgreSqlMigrationOutcome.Blocked, partial.Outcome, $"{partial.Step} {partial.Detail}");
        StringAssert.Contains(partial.Step ?? "", "release-history-backfill");
        Assert.AreEqual(1L, await Scalar($"SELECT count(*) FROM {T("rule_engine_release_history")}"));
        Assert.IsFalse((await bounded.ValidateAsync(runtime)).Succeeded);

        var cleaned = await fixture.CreateSetupStore().CleanupAsync(1);
        Assert.IsTrue(cleaned.IsKnownCommitted, cleaned.Code);
        Assert.AreEqual(1, cleaned.Value!.RemovedConfigurationReleases);
        Assert.AreEqual(592L, await Scalar($"SELECT used_bytes FROM {T("configuration_catalog")}"));
        Assert.AreEqual(1L, await Scalar($"SELECT count(*) FROM {T("rule_engine_release_history")} WHERE release_id='{ReleaseId(2)}'"));

        await using (NpgsqlCommand writer = runtime.CreateCommand($"""
            SELECT singleton FROM {T("configuration_catalog")} WHERE singleton FOR UPDATE;
            UPDATE {T("configuration_catalog")} SET quota_bytes=1100,used_bytes=used_bytes+264 WHERE singleton;
            {LegacyRelease(4, true)}
            """))
        {
            await writer.ExecuteNonQueryAsync();
        }
        Assert.AreEqual(200L, await Scalar($"SELECT logical_bytes FROM {T("configuration_release")} WHERE release_id='{ReleaseId(4)}'"));

        PostgreSqlMigrationPlan target = ManagementDatabase.CreatePlan(fixture.Options, new()
        {
            BatchSize = 1
        });
        PostgreSqlMigrationResult ready = await target.PrepareAsync(fixture.Source, runtime);
        Assert.IsTrue(ready.Succeeded, $"{ready.Outcome} {ready.Step} {ready.Detail}");
        Assert.AreEqual(4L, await Scalar($"SELECT count(*) FROM {T("rule_engine_release_history")}"));
        Assert.AreEqual(0L, await Scalar($"SELECT count(*) FROM {T("rule_engine_release_history")} WHERE pending_cleanup_credit"));
        Assert.AreEqual(600L, await Scalar($"SELECT sum(logical_bytes)::bigint FROM {T("configuration_release")}"));
        Assert.AreEqual(856L, await Scalar($"SELECT used_bytes FROM {T("configuration_catalog")}"));
        Assert.AreEqual(7L, await Scalar($"SELECT version::bigint FROM {T("management_schema_version")}"));
        Assert.IsTrue((await target.ValidateAsync(runtime)).Succeeded);

        async Task<long> Scalar(string sql)
        {
            await using NpgsqlCommand command = fixture.Source.CreateCommand(sql);
            return (long)(await command.ExecuteScalarAsync())!;
        }
    }
}
