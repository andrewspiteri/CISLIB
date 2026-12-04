using System.Data.Common;
using System.Diagnostics;
using CIS.Coordination;
using CIS.Coordination.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Tests.IntegrationTests.Operations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Coordination.PostgreSql;

[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMigrationPlanTests
{
    [TestMethod]
    public async Task AdoptsLiveFencingAuthorityAndRejectsAnAllocatorChange()
    {
        await using PostgresCoordinationFixture fixture = await PostgresCoordinationFixture.CreateAsync();
        await using RuntimeLogin runtime = await RuntimeLogin.CreateAsync(fixture);
        await fixture.ExecuteAsync($"""
            ALTER TABLE {fixture.Grants} ADD COLUMN note text,
                ADD COLUMN origin text NOT NULL DEFAULT 'current',
                ADD COLUMN diagnostic_id bigint GENERATED ALWAYS AS IDENTITY
            """);
        CoordinationGrant first = await fixture.AcquireAsync();
        var plan = new PostgreSqlMigrationPlan("coordination-adoption", [Definition(fixture)]);
        Task<PostgreSqlMigrationResult> preparation = plan.PrepareAsync(fixture.Source, runtime.Source);
        Task<CoordinationMutationResult> renewal = fixture.Authority.RenewAsync(first, TimeSpan.FromSeconds(30));
        CoordinationGrant independent;
        try
        {
            independent = await fixture.AcquireAsync("independent");
        }
        finally
        {
            // Both native clients must settle before cleanup, with any independent acquisition fault kept primary.
            await Task.WhenAll(preparation, renewal).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        PostgreSqlMigrationResult adopted = await preparation;
        Assert.IsTrue(adopted.Succeeded, adopted.Detail);
        Assert.AreEqual("adopted", adopted.Modules.Single().Completed.Single().Provenance);
        Assert.AreEqual(CoordinationMutationOutcome.Succeeded, (await renewal).Outcome);
        Assert.AreEqual(CoordinationObservationOutcome.FoundLive, (await fixture.Authority.ResolveAsync(first.Acquisition)).Outcome);
        Assert.AreEqual(fixture.AuthorityId, independent.AuthorityId);
        Assert.IsGreaterThan(first.Generation, independent.Generation);

        Assert.AreEqual(CoordinationMutationOutcome.Succeeded, (await fixture.Authority.ReleaseAsync(first)).Outcome);
        CoordinationGrant successor = await fixture.AcquireAsync();
        Assert.IsGreaterThan(independent.Generation, successor.Generation);
        Assert.AreEqual(CoordinationRejectionReason.Superseded,
            (await fixture.Authority.RenewAsync(first, TimeSpan.FromSeconds(30))).RejectionReason);
        Assert.IsTrue((await plan.ValidateAsync(runtime.Source)).Succeeded);

        await fixture.ExecuteAsync($"ALTER SEQUENCE {fixture.Qualified("grant_generation")} CACHE 2");
        PostgreSqlMigrationResult invalid = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, invalid.Outcome);
        Assert.AreEqual(2L, await fixture.ScalarAsync(
            $"SELECT seqcache FROM pg_sequence WHERE seqrelid = '{fixture.Qualified("grant_generation")}'::regclass"));
    }

    [TestMethod]
    [DataRow("SET UNLOGGED")]
    [DataRow("ALTER COLUMN released DROP DEFAULT")]
    [DataRow("ADD COLUMN extra_required text NOT NULL")]
    [DataRow("ADD COLUMN extra_required text NOT NULL DEFAULT NULL")]
    [DataRow("ALTER COLUMN owner_application SET DEFAULT 'unexpected'")]
    [DataRow("ENABLE ROW LEVEL SECURITY")]
    public async Task RefusesIncompatibleGrantShapeBeforeRecordingAdoption(string alteration)
    {
        await using PostgresCoordinationFixture fixture = await PostgresCoordinationFixture.CreateAsync();
        await using RuntimeLogin runtime = await RuntimeLogin.CreateAsync(fixture);
        await fixture.ExecuteAsync($"ALTER TABLE {fixture.Grants} {alteration}");

        var plan = new PostgreSqlMigrationPlan("coordination-malformed-adoption", [Definition(fixture)]);
        PostgreSqlMigrationResult refused = await plan.PrepareAsync(fixture.Source, runtime.Source);

        Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, refused.Outcome);
        StringAssert.Contains(refused.Detail, "grant shape");
        Assert.AreEqual(0L, await fixture.ScalarAsync(
            $"SELECT count(*) FROM pg_class WHERE oid=to_regclass('{fixture.Qualified("cis_migration_history")}')"));
    }

    [TestMethod]
    public async Task RuntimeVerificationRequiresReadingAuthorityMetadata()
    {
        await using PostgresCoordinationFixture fixture = await PostgresCoordinationFixture.CreateAsync();
        await using RuntimeLogin runtime = await RuntimeLogin.CreateAsync(fixture);
        PostgreSqlMigrationModule definition = Definition(fixture);
        var plan = new PostgreSqlMigrationPlan("coordination-runtime-metadata", [definition]);
        PostgreSqlMigrationResult prepared = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(prepared.Succeeded, prepared.Detail);
        await fixture.ExecuteAsync($"REVOKE SELECT ON {fixture.Qualified("authority_metadata")} FROM {runtime.Role}");

        await using DbConnection connection = await runtime.Source.OpenConnectionAsync();
        var context = new PostgreSqlMigrationContext(connection, null, null, fixture.Schema, 1, 15);
        var verification = await Assert.ThrowsExactlyAsync<PostgreSqlMigrationException>(() =>
            definition.VerifyRuntime!(context, CancellationToken.None));
        StringAssert.Contains(verification.Message, "authority metadata");
        Assert.IsFalse((await plan.ValidateAsync(runtime.Source)).Succeeded);
    }

    [TestMethod]
    public async Task FailurePreservesPriorCommitsAndFreshObservationConfirmsLostAcknowledgement()
    {
        await using PostgresCoordinationFixture fixture = await PostgresCoordinationFixture.CreateAsync();
        await using RuntimeLogin runtime = await RuntimeLogin.CreateAsync(fixture);
        PostgreSqlMigrationModule definition = Definition(fixture);
        var previous = new PostgreSqlMigrationPlan("earlier-manifest", [definition]);
        Assert.IsTrue((await previous.PrepareAsync(fixture.Source, runtime.Source)).Succeeded);

        string extension = fixture.Qualified("extension");
        var earlierStep = Sql("extension", $"CREATE TABLE {extension}(id integer PRIMARY KEY)");
        string failed = fixture.Qualified("failed_extension");
        var invalidStep = Sql("extension-details", $"CREATE TABLE {failed}(id integer); SELECT 1/0");
        var plan = new PostgreSqlMigrationPlan("additive-target", [definition with { Steps = [earlierStep, invalidStep] }]);
        PostgreSqlMigrationResult incomplete = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, incomplete.Outcome);
        CollectionAssert.AreEquivalent(new[] { "install-v1", "extension" }, incomplete.Modules.Single().Completed.Select(x => x.Id).ToArray());
        Assert.AreEqual(0L, await fixture.ScalarAsync($"SELECT count(*) FROM pg_class WHERE oid=to_regclass('{failed}')"));
        Assert.IsFalse((await plan.ValidateAsync(runtime.Source)).Succeeded);
        Assert.IsTrue((await previous.ValidateAsync(runtime.Source)).Succeeded);

        // The failed definition was never recorded. The recovery target can finish the pending change.
        var recovery = new PostgreSqlMigrationPlan("corrected-target", [definition with
        {
            Steps = [earlierStep, Sql("extension-details", $"ALTER TABLE {extension} ADD COLUMN reference text")]
        }]);
        await using var lost = new NativeCommitBoundarySource(fixture.Source);
        lost.FailAfterNextCommit();
        PostgreSqlMigrationResult recovered = await recovery.PrepareAsync(lost, runtime.Source);
        Assert.IsTrue(recovered.Succeeded, recovered.Detail);
        StringAssert.Contains(recovered.Detail, "Fresh verification");
        Assert.AreEqual(1, lost.ConfirmedNativeCommits);

        await fixture.ExecuteAsync($"INSERT INTO {extension} VALUES (1,'committed')");
        PostgreSqlMigrationResult rollback = await previous.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(rollback.Succeeded, rollback.Detail);
        Assert.AreEqual(3, rollback.Modules.Single().Completed.Count);
        Assert.AreEqual(1L, await fixture.ScalarAsync($"SELECT count(*) FROM {extension} WHERE reference='committed'"));

        await fixture.ExecuteAsync($"UPDATE {fixture.Qualified("cis_migration_history")} SET checksum=repeat('0',64) WHERE step='extension'");
        Assert.IsFalse((await recovery.PrepareAsync(fixture.Source, runtime.Source)).Succeeded);
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("conflict", [definition, definition]));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("cycle", [definition with { DependsOn = [definition.Name] }]));
    }

    [TestMethod]
    public async Task LockContentionAndInterruptedConcurrentIndexAreBoundedAndRecoverable()
    {
        await using PostgresCoordinationFixture fixture = await PostgresCoordinationFixture.CreateAsync();
        await using RuntimeLogin runtime = await RuntimeLogin.CreateAsync(fixture);
        PostgreSqlMigrationModule definition = Definition(fixture);
        var basePlan = new PostgreSqlMigrationPlan("ordinary", [definition]);
        Assert.IsTrue((await basePlan.PrepareAsync(fixture.Source, runtime.Source)).Succeeded);

        var bounds = new PostgreSqlMigrationOptions { LockTimeout = TimeSpan.FromMilliseconds(500), StatementTimeout = TimeSpan.FromSeconds(8) };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldStep = new PostgreSqlMigrationStep("held", "native prepared step for serialization", async (_, ct) =>
        {
            entered.TrySetResult();
            await finish.Task.WaitAsync(ct);
        });
        var concurrent = new PostgreSqlMigrationPlan("concurrent", [definition with { Steps = [heldStep] }], bounds);
        Task<PostgreSqlMigrationResult> first = concurrent.PrepareAsync(fixture.Source, runtime.Source);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Stopwatch wait = Stopwatch.StartNew();
            PostgreSqlMigrationResult blocked = await concurrent.PrepareAsync(fixture.Source, runtime.Source);
            Assert.AreEqual(PostgreSqlMigrationOutcome.Blocked, blocked.Outcome, blocked.Detail);
            Assert.IsLessThan(TimeSpan.FromSeconds(4), wait.Elapsed);
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            Assert.AreEqual(PostgreSqlMigrationOutcome.Cancelled,
                (await concurrent.PrepareAsync(fixture.Source, runtime.Source, cancel.Token)).Outcome);
            Assert.IsTrue((await basePlan.ValidateAsync(runtime.Source)).Succeeded);
        }
        finally
        {
            finish.TrySetResult();
            await ((Task)first).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        Assert.IsTrue((await first).Succeeded);
        Assert.IsTrue((await concurrent.PrepareAsync(fixture.Source, runtime.Source)).Succeeded);

        string table = fixture.Qualified("build_target");
        await fixture.ExecuteAsync($"CREATE TABLE {table}(id integer); INSERT INTO {table} SELECT generate_series(1,500)");
        string create = $"CREATE INDEX CONCURRENTLY idx_prepare ON {table}(id)";
        string expected = $"CREATE INDEX idx_prepare ON {fixture.Schema}.build_target USING btree (id)";
        var step = new PostgreSqlMigrationStep("build-index", create,
            (context, ct) => PostgreSqlMigrationIndex.ApplyAsync(context, "idx_prepare", expected, create, ct))
        {
            Transactional = false,
            Verify = (context, ct) => PostgreSqlMigrationIndex.VerifyAsync(context, "idx_prepare", expected, ct)
        };
        var indexed = new PostgreSqlMigrationPlan("indexed", [definition with { Steps = [heldStep, step] }], bounds);
        await using (NpgsqlConnection writer = await fixture.Source.OpenConnectionAsync())
        await using (NpgsqlTransaction write = await writer.BeginTransactionAsync())
        {
            await using var insert = new NpgsqlCommand($"INSERT INTO {table} VALUES (501)", writer, write);
            await insert.ExecuteNonQueryAsync();
            PostgreSqlMigrationResult blocked = await indexed.PrepareAsync(fixture.Source, runtime.Source);
            Assert.AreEqual(PostgreSqlMigrationOutcome.Blocked, blocked.Outcome, blocked.Detail);
            Assert.AreEqual(1L, await fixture.ScalarAsync($"""
                SELECT count(*) FROM pg_index WHERE indexrelid=to_regclass('{fixture.Qualified("idx_prepare")}') AND NOT indisvalid
                """));
            await write.CommitAsync();
        }
        PostgreSqlMigrationResult repaired = await indexed.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(repaired.Succeeded, repaired.Detail);
        Assert.AreEqual(501L, await fixture.ScalarAsync($"SELECT count(*) FROM {table}"));
    }

    private static PostgreSqlMigrationModule Definition(PostgresCoordinationFixture fixture)
        => PostgreSqlCoordinationSchema.GetMigrationModule(fixture.AuthorityId, fixture.Schema);

    private static PostgreSqlMigrationStep Sql(string id, string sql) => new(id, sql, async (context, token) =>
    {
        await using DbCommand command = context.Command(sql);
        _ = await command.ExecuteNonQueryAsync(token);
    });

    private sealed class RuntimeLogin(PostgresCoordinationFixture fixture, string role, NpgsqlDataSource source) : IAsyncDisposable
    {
        internal NpgsqlDataSource Source { get; } = source;

        internal string Role => role;

        internal static async Task<RuntimeLogin> CreateAsync(PostgresCoordinationFixture fixture)
        {
            string role = "migration_" + Guid.NewGuid().ToString("N");
            string password = Guid.NewGuid().ToString("N");
            await fixture.ExecuteAsync($"""
                CREATE ROLE {role} LOGIN PASSWORD '{password}';
                GRANT USAGE ON SCHEMA "{fixture.Schema}" TO {role};
                GRANT SELECT, INSERT, UPDATE ON {fixture.Grants} TO {role};
                GRANT SELECT ON {fixture.Qualified("authority_metadata")} TO {role};
                GRANT USAGE ON SEQUENCE {fixture.Qualified("grant_generation")} TO {role};
                """);
            var builder = new NpgsqlConnectionStringBuilder(fixture.Source.ConnectionString)
            {
                Username = role,
                Password = password,
                Pooling = false
            };
            return new RuntimeLogin(fixture, role, NpgsqlDataSource.Create(builder.ConnectionString));
        }

        public async ValueTask DisposeAsync()
        {
            await Source.DisposeAsync();
            await fixture.ExecuteAsync($"DROP OWNED BY {role}; DROP ROLE {role}");
        }
    }
}
