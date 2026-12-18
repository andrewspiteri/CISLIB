using CIS.Coordination.PostgreSql;
using CIS.Operations.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Coordination.PostgreSql;

[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMigrationConnectionTests
{
    [TestMethod]
    public async Task PreparationRejectsAnotherClusterWithTheSameCatalogIdentityBeforeWriting()
    {
        await using PostgresCoordinationFixture fixture = await PostgresCoordinationFixture.CreateAsync();
        await using OwnedPostgresService foreign = await OwnedPostgresService.CreateDedicatedAsync();
        using IDisposable foreignLease = foreign.AcquireClientLease();
        await using NpgsqlDataSource wrongDeployment = NpgsqlDataSource.Create(foreign.CreateConnectionString(2));
        string role = "migration_" + Guid.NewGuid().ToString("N");
        string password = Guid.NewGuid().ToString("N");

        const string catalogIdentity = "SELECT datname || ':' || oid::text FROM pg_database WHERE datname=current_database()";
        await using NpgsqlCommand runtimeIdentity = fixture.Source.CreateCommand(catalogIdentity);
        await using NpgsqlCommand deploymentIdentity = wrongDeployment.CreateCommand(catalogIdentity);
        Assert.AreEqual(await runtimeIdentity.ExecuteScalarAsync(), await deploymentIdentity.ExecuteScalarAsync());
        await ExecuteAsync(wrongDeployment, $"CREATE ROLE {role} LOGIN PASSWORD '{password}'");
        await fixture.ExecuteAsync($"CREATE ROLE {role} LOGIN PASSWORD '{password}'");

        Exception? failure = null;
        try
        {
            await using NpgsqlDataSource runtime = RuntimeLogin(fixture.Source, role, password);
            var plan = new PostgreSqlMigrationPlan("authoritative-name-and-oid",
                [PostgreSqlCoordinationSchema.GetMigrationModule(fixture.AuthorityId, fixture.Schema)]);
            PostgreSqlMigrationResult existing = await plan.PrepareAsync(fixture.Source, runtime);
            Assert.IsTrue(existing.Succeeded, existing.Detail);

            PostgreSqlMigrationResult refused = await plan.PrepareAsync(wrongDeployment, runtime);
            Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, refused.Outcome, refused.Detail);
            Assert.AreEqual("database/identity", refused.Step);
            StringAssert.Contains(refused.Detail, "same PostgreSQL database");
            await using NpgsqlCommand written = wrongDeployment.CreateCommand(
                $"SELECT to_regclass('{fixture.Schema}.cis_migration_history') IS NOT NULL");
            Assert.AreEqual(false, await written.ExecuteScalarAsync());
            Assert.IsTrue((await plan.ValidateAsync(runtime)).Succeeded);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                await fixture.ExecuteAsync($"DROP OWNED BY {role}; DROP ROLE {role}");
            }
            catch (Exception cleanup) when (failure is not null)
            {
                throw new AggregateException("Database identity verification and runtime role cleanup both failed.", failure, cleanup);
            }
        }
    }

    [TestMethod]
    public async Task ReadOnlyRuntimeCannotPrepareOrAdmitReadinessOnThePrimary()
    {
        await using OwnedPostgresService database = await OwnedPostgresService.CreateDedicatedAsync();
        using IDisposable lease = database.AcquireClientLease();
        await using NpgsqlDataSource deployment = NpgsqlDataSource.Create(database.CreateConnectionString(2));
        string password = Guid.NewGuid().ToString("N");
        const string role = "readiness_runtime";
        const string schema = "cis_journal";
        await ExecuteAsync(deployment, $"""
            CREATE ROLE {role} LOGIN PASSWORD '{password}';
            ALTER ROLE {role} SET default_transaction_read_only = on;
            """);
        await using NpgsqlDataSource runtime = RuntimeLogin(deployment, role, password);
        var plan = new PostgreSqlMigrationPlan("writable-runtime", [PostgreSqlOperationSchema.GetMigrationModule(schema)]);

        PostgreSqlMigrationResult blocked = await plan.PrepareAsync(deployment, runtime);
        Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, blocked.Outcome, blocked.Detail);
        Assert.AreEqual("database/identity", blocked.Step);
        StringAssert.Contains(blocked.Detail, "writable primary");
        await using NpgsqlCommand written = deployment.CreateCommand($"SELECT to_regclass('{schema}.cis_migration_history') IS NOT NULL");
        Assert.AreEqual(false, await written.ExecuteScalarAsync());

        await ExecuteAsync(deployment, $"ALTER ROLE {role} RESET default_transaction_read_only");
        PostgreSqlMigrationResult prepared = await plan.PrepareAsync(deployment, runtime);
        Assert.IsTrue(prepared.Succeeded, prepared.Detail);

        await ExecuteAsync(deployment, $"ALTER ROLE {role} SET default_transaction_read_only = on");
        PostgreSqlMigrationResult readiness = await plan.ValidateAsync(runtime);
        Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, readiness.Outcome, readiness.Detail);
        Assert.AreEqual("database/runtime", readiness.Step);
        StringAssert.Contains(readiness.Detail, "writable primary");
        Assert.IsTrue((await plan.InspectAsync(runtime)).Succeeded);

        await ExecuteAsync(deployment, $"ALTER ROLE {role} RESET default_transaction_read_only");
        Assert.IsTrue((await plan.ValidateAsync(runtime)).Succeeded);
    }

    private static NpgsqlDataSource RuntimeLogin(NpgsqlDataSource source, string role, string password)
    {
        var credentials = new NpgsqlConnectionStringBuilder(source.ConnectionString)
        {
            Username = role,
            Password = password,
            Pooling = false
        };
        return NpgsqlDataSource.Create(credentials.ConnectionString);
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using NpgsqlCommand command = source.CreateCommand(sql);
        _ = await command.ExecuteNonQueryAsync();
    }
}
