using System.Globalization;
using System.Security.Cryptography;
using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresOperationProtectionTests
{
    [TestMethod]
    public async Task OnlinePreparationBackfillsOnlyTheActivatedScopeAndFencesAdmittedOldWork()
    {
        await using PostgresOperationFixture original = await PostgresOperationFixture.CreateAsync();
        string oldAlpha = "cis_old_alpha_" + Guid.NewGuid().ToString("N");
        string oldBeta = "cis_old_beta_" + Guid.NewGuid().ToString("N");
        string compatible = "cis_compatible_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string alphaOwner = original.Application.Application;
        string environment = original.Application.Environment;
        bool removedOldAlpha = false;
        using var historical = new HistoricalMigrationFixture();
        await historical.BuildAsync();
        try
        {
            await original.ExecuteAsync($"""
                CREATE ROLE {oldAlpha} LOGIN PASSWORD '{password}';
                CREATE ROLE {oldBeta} LOGIN PASSWORD '{password}';
                CREATE ROLE {compatible} LOGIN PASSWORD '{password}';
                GRANT USAGE ON SCHEMA "{original.Schema}" TO {oldAlpha}, {oldBeta};
                GRANT SELECT ON {original.Qualified("schema_version")} TO {oldAlpha}, {oldBeta};
                GRANT SELECT, INSERT, UPDATE, DELETE ON {original.JournalTable} TO {oldAlpha}, {oldBeta};
                GRANT INSERT ON {original.BusinessTable}, {original.OutgoingTable} TO {oldAlpha}, {oldBeta}, {compatible};
                """);

            await using PostgresOperationFixture alpha = original.OpenClient(oldAlpha, password);
            await using PostgresOperationFixture beta = original.OpenClient(oldBeta, password);
            await using PostgresOperationFixture runtime = original.OpenClient(compatible, password,
                new(ShortBase, ShortBase), Policies(), prepared: true);
            await using AsyncServiceScope alphaScope = alpha.CreateScope();
            await using AsyncServiceScope betaScope = beta.CreateScope();
            await using AsyncServiceScope runtimeScope = runtime.CreateScope();
            IDurableOperationService oldAlphaService = alphaScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            IDurableOperationService oldBetaService = betaScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            IDurableOperationService compatibleService = runtimeScope.ServiceProvider.GetRequiredService<IDurableOperationService>();

            DebitReceipt seeded = await CreateAndCommitAsync(alpha, oldAlphaService, "seed-alpha", "alpha");
            _ = await CreateAndCommitAsync(beta, oldBetaService, "seed-beta", "beta");
            string alphaCredentials = new NpgsqlConnectionStringBuilder(alpha.Source.ConnectionString) { Password = password }.ConnectionString;
            string betaCredentials = new NpgsqlConnectionStringBuilder(beta.Source.ConnectionString) { Password = password }.ConnectionString;
            await historical.RunAsync(betaCredentials, "operations", "round-trip", original.Schema, alphaOwner, environment,
                "tenant-beta", "historical-before");
            var expansionPlan = new PostgreSqlMigrationPlan("operations-expand",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema, requireFeature: true)]);
            PostgreSqlMigrationResult expansion = await expansionPlan.PrepareAsync(original.Source, runtime.Source);
            Assert.IsTrue(expansion.Succeeded, expansion.ToString());
            OperationLookup<DebitReceipt> intermediate = await compatibleService.GetResultAsync<DebitReceipt>(Lookup("seed-alpha"));
            Assert.AreEqual(OperationLookupDisposition.Found, intermediate.Disposition);
            Assert.IsNull(intermediate.Reference);
            Assert.AreEqual(seeded, intermediate.Decision?.Value);

            var activation = new PostgreSqlOperationLifecycleActivation(alphaOwner, environment, "tenant-alpha", compatible, [oldAlpha]);
            PostgreSqlMigrationModule feature = PostgreSqlOperationSchema.GetMigrationModule(original.Schema, activation: activation);
            var activePlan = new PostgreSqlMigrationPlan("operations-activate", [feature], new()
            {
                BatchSize = 1
            });
            var boundedPlan = new PostgreSqlMigrationPlan("operations-bounded", [feature], new()
            {
                BatchSize = 1,
                MaxBatches = 1
            });
            PostgreSqlMigrationResult partial = await boundedPlan.PrepareAsync(original.Source, runtime.Source);
            Assert.AreEqual(PostgreSqlMigrationOutcome.Blocked, partial.Outcome, partial.Detail);
            Assert.IsTrue((await expansionPlan.ValidateAsync(runtime.Source)).Succeeded);
            Assert.IsFalse((await activePlan.ValidateAsync(runtime.Source)).Succeeded);

            await using (NpgsqlConnection blocker = await original.Source.OpenConnectionAsync())
            await using (NpgsqlTransaction admissionGate = await blocker.BeginTransactionAsync())
            {
                long gate = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(sizeof(long)));
                await using (var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@gate)", blocker, admissionGate))
                {
                    hold.Parameters.AddWithValue("gate", gate);
                    await hold.ExecuteNonQueryAsync();
                }
                Task admitted = historical.RunAsync(alphaCredentials, "operations", "hold", original.Schema, alphaOwner, environment,
                    "tenant-alpha", "historical-admitted", gate.ToString(CultureInfo.InvariantCulture));
                try
                {
                    await using NpgsqlConnection observer = await original.Source.OpenConnectionAsync();
                    _ = await PostgresOperationFixture.FindBlockedBackendAsync(observer, blocker.ProcessID);
                    await original.ExecuteAsync($"""
                        ALTER ROLE {oldAlpha} NOLOGIN;
                        REVOKE USAGE ON SCHEMA "{original.Schema}" FROM {oldAlpha};
                        """);
                    PostgreSqlMigrationResult refused = await activePlan.PrepareAsync(original.Source, runtime.Source);
                    Assert.IsFalse(refused.Succeeded);
                    StringAssert.Contains(refused.Detail ?? "", "unsettled work");
                }
                finally
                {
                    try
                    {
                        await admissionGate.CommitAsync();
                    }
                    finally
                    {
                        await admitted;
                    }
                }
            }

            PostgreSqlMigrationResult activated = await activePlan.PrepareAsync(original.Source, runtime.Source);
            Assert.IsTrue(activated.Succeeded, activated.ToString());
            await Assert.ThrowsExactlyAsync<PostgresException>(async () =>
            {
                await using NpgsqlConnection denied = await alpha.Source.OpenConnectionAsync();
            });
            await historical.RunAsync(alphaCredentials, "operations", "denied", original.Schema, alphaOwner, environment,
                "tenant-alpha", "historical-reentry");
            await original.ExecuteAsync($"DROP OWNED BY {oldAlpha}; DROP ROLE {oldAlpha};");
            removedOldAlpha = true;
            PostgreSqlMigrationResult repeated = await activePlan.PrepareAsync(original.Source, runtime.Source);
            Assert.IsTrue(repeated.Succeeded, repeated.Detail);
            await using (NpgsqlConnection observer = await original.Source.OpenConnectionAsync())
            await using (var pending = new NpgsqlCommand($"""
                SELECT count(*) FROM {original.JournalTable} WHERE scope = 'tenant-beta' AND incarnation_id IS NULL
                """, observer))
            {
                Assert.AreEqual(2L, await pending.ExecuteScalarAsync());
                pending.CommandText = $"""
                    SELECT result_payload FROM {original.JournalTable}
                    WHERE scope = 'tenant-alpha' AND idempotency_key = 'historical-admitted' AND finalized
                    """;
                object? pendingValue = await pending.ExecuteScalarAsync();
                Assert.IsInstanceOfType<byte[]>(pendingValue);
                CollectionAssert.AreEqual("original"u8.ToArray(), (byte[])pendingValue!);
            }

            OperationLookup<DebitReceipt> recovered = await compatibleService.GetResultAsync<DebitReceipt>(Lookup("seed-alpha"));
            Assert.AreEqual(OperationLookupDisposition.Found, recovered.Disposition);
            Assert.AreEqual(seeded, recovered.Decision?.Value);
            Assert.IsNotNull(recovered.Reference);
            Assert.AreEqual(OperationLookupDisposition.Found, (await oldBetaService.GetResultAsync<DebitReceipt>(
                new("Debit", "beta", "seed-beta"))).Disposition);
            _ = await CreateAndCommitAsync(beta, oldBetaService, "post-activation-beta", "beta");
            await historical.RunAsync(betaCredentials, "operations", "round-trip", original.Schema, alphaOwner, environment,
                "tenant-beta", "historical-after");
            Assert.AreEqual(OperationLookupDisposition.NotFound,
                (await oldBetaService.GetResultAsync<DebitReceipt>(Lookup("seed-alpha"))).Disposition);

            IOperationProtectionService protection = runtimeScope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
            AuthorizedProtectionChange create = await AuthorizeAsync(protection, OperationProtectionTarget.Initial(Lookup("active")),
                OperationProtectionChange.CreateAndAttach(Locator("online-lease"), ReservationContract));
            await using (ILocalTransaction transaction = await runtime.Factory.BeginAsync("Ledger"))
            {
                OperationExecution<DebitReceipt> operation = await PrepareAsync(runtime, compatibleService, transaction.Context, "active");
                OperationProtectionChangeResult applied = await protection.ApplyAsync(transaction.Context, create, operation.Reference);
                Assert.IsTrue(applied.RequestedGuaranteeSatisfied);
                await CommitAsync(transaction);
            }

            // This target omits the owner backfill from its manifest. Its runtime still understands existing protections.
            var rollbackPlan = new PostgreSqlMigrationPlan("operations-compatible-rollback",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema)]);
            Assert.IsTrue((await rollbackPlan.PrepareAsync(original.Source, runtime.Source)).Succeeded);
            await original.ExecuteAsync($"ALTER TABLE {original.JournalTable} DISABLE ROW LEVEL SECURITY");
            try
            {
                PostgreSqlMigrationResult drift = await rollbackPlan.ValidateAsync(runtime.Source);
                Assert.IsFalse(drift.Succeeded);
                StringAssert.Contains(drift.Detail ?? "", "packaged scoped lifecycle fence");
            }
            finally
            {
                await original.ExecuteAsync($"ALTER TABLE {original.JournalTable} ENABLE ROW LEVEL SECURITY");
            }
            Assert.IsTrue((await rollbackPlan.ValidateAsync(runtime.Source)).Succeeded);
            await using PostgresOperationFixture rollback = original.OpenClient(compatible, password,
                new(ShortBase, ShortBase), Policies(acceptNew: false), prepared: true);
            await using AsyncServiceScope rollbackScope = rollback.CreateScope();
            var rollbackService = rollbackScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            var maintenance = rollbackScope.ServiceProvider.GetRequiredService<IOperationRetentionMaintenance>();
            OperationMaintenanceResult retention = await maintenance.RunAsync(new("Debit", "alpha"));
            Assert.AreEqual(0, retention.ConfirmedRowsDeleted);
            Assert.AreEqual(OperationLookupDisposition.Found,
                (await rollbackService.GetResultAsync<DebitReceipt>(Lookup("active"))).Disposition);
            var rollbackProtection = rollbackScope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
            AuthorizedProtectionChange disabled = await AuthorizeAsync(rollbackProtection,
                OperationProtectionTarget.Initial(Lookup("disabled")),
                OperationProtectionChange.CreateAndAttach(Locator("creation-disabled"), ReservationContract));
            await using (ILocalTransaction refused = await rollback.Factory.BeginAsync("Ledger"))
            {
                OperationExecution<DebitReceipt> staged = await PrepareAsync(rollback, rollbackService, refused.Context, "disabled");
                OperationProtectionChangeResult rejected = await rollbackProtection.ApplyAsync(refused.Context, disabled, staged.Reference);
                Assert.AreEqual(OperationProtectionChangeDisposition.Disabled, rejected.Changes.Single().Disposition);
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await refused.CommitAsync()).Outcome);
            }
            Assert.AreEqual(OperationLookupDisposition.NotFound,
                (await rollbackService.GetResultAsync<DebitReceipt>(Lookup("disabled"))).Disposition);
        }
        finally
        {
            if (!removedOldAlpha)
            {
                await original.ExecuteAsync($"DROP OWNED BY {oldAlpha}; DROP ROLE {oldAlpha};");
            }
            await original.ExecuteAsync($"""
                DROP OWNED BY {oldBeta}, {compatible};
                DROP ROLE {oldBeta}, {compatible};
                """);
        }
    }

    [TestMethod]
    public async Task PreparationRejectsAnExtraNoncollatableJournalPrimaryKeyColumnBeforeAdoption()
    {
        await using PostgresOperationFixture original = await PostgresOperationFixture.CreateAsync();
        string login = "cis_bad_key_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await original.ExecuteAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}'");
        try
        {
            await original.ExecuteAsync($"""
                ALTER TABLE {original.JournalTable} DROP CONSTRAINT operation_journal_pkey,
                    ADD PRIMARY KEY (application, environment, scope, operation_name, idempotency_key, claim_xid)
                """);
            await using PostgresOperationFixture runtime = original.OpenClient(login, password, prepared: true);
            var plan = new PostgreSqlMigrationPlan("operations-malformed-baseline",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema)]);
            PostgreSqlMigrationResult result = await plan.PrepareAsync(original.Source, runtime.Source);
            Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, result.Outcome);
            StringAssert.Contains(result.Detail ?? "", "exact ordinal idempotency key");

            await using NpgsqlConnection observer = await original.Source.OpenConnectionAsync();
            await using var history = new NpgsqlCommand($"SELECT to_regclass('{original.Qualified("cis_migration_history")}') IS NULL", observer);
            Assert.AreEqual(true, await history.ExecuteScalarAsync());
        }
        finally
        {
            await original.ExecuteAsync($"DROP OWNED BY {login}; DROP ROLE {login};");
        }
    }

    [TestMethod]
    [DataRow("ALTER COLUMN claim_xid DROP DEFAULT", "required claim defaults")]
    [DataRow("ALTER COLUMN finalized DROP DEFAULT", "required claim defaults")]
    [DataRow("ALTER COLUMN finalized SET DEFAULT true", "required claim defaults")]
    [DataRow("ENABLE ROW LEVEL SECURITY", "row-level security without a recorded lifecycle fence")]
    public async Task PreparationRejectsAnUnusableOrdinaryJournalBeforeAdoption(string alteration, string diagnosis)
    {
        await using PostgresOperationFixture original = await PostgresOperationFixture.CreateAsync();
        string login = "cis_bad_journal_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await original.ExecuteAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}'");
        try
        {
            await original.ExecuteAsync($"ALTER TABLE {original.JournalTable} {alteration}");
            await using PostgresOperationFixture runtime = original.OpenClient(login, password, prepared: true);
            var plan = new PostgreSqlMigrationPlan("operations-unusable-journal",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema)]);
            PostgreSqlMigrationResult refused = await plan.PrepareAsync(original.Source, runtime.Source);
            Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, refused.Outcome);
            StringAssert.Contains(refused.Detail, diagnosis);

            await using NpgsqlConnection observer = await original.Source.OpenConnectionAsync();
            await using var history = new NpgsqlCommand($"SELECT to_regclass('{original.Qualified("cis_migration_history")}') IS NULL", observer);
            Assert.AreEqual(true, await history.ExecuteScalarAsync());
        }
        finally
        {
            await original.ExecuteAsync($"DROP OWNED BY {login}; DROP ROLE {login};");
        }
    }

    [TestMethod]
    [DataRow("DROP DEFAULT")]
    [DataRow("SET DEFAULT 1")]
    [DataRow("DROP NOT NULL")]
    public async Task PreparationRejectsIncompatibleLifecycleMembershipDefaultBeforeAdoption(string alteration)
    {
        await using PostgresOperationFixture original = await CreateAsync();
        string login = "cis_bad_membership_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await original.ExecuteAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}'");
        try
        {
            await original.ExecuteAsync($"ALTER TABLE {original.JournalTable} ALTER COLUMN membership_count {alteration}");
            await using PostgresOperationFixture runtime = original.OpenClient(login, password, prepared: true);
            var plan = new PostgreSqlMigrationPlan("operations-invalid-membership-default",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema)]);
            PostgreSqlMigrationResult refused = await plan.PrepareAsync(original.Source, runtime.Source);
            Assert.AreEqual(PostgreSqlMigrationOutcome.Failed, refused.Outcome);
            StringAssert.Contains(refused.Detail, "required insert defaults");

            await using NpgsqlConnection observer = await original.Source.OpenConnectionAsync();
            await using var history = new NpgsqlCommand($"SELECT to_regclass('{original.Qualified("cis_migration_history")}') IS NULL", observer);
            Assert.AreEqual(true, await history.ExecuteScalarAsync());
        }
        finally
        {
            await original.ExecuteAsync($"DROP OWNED BY {login}; DROP ROLE {login};");
        }
    }

    [TestMethod]
    public async Task FreshActivationDoesNotBlockAnAdmittedWriterFromEnteringItsScope()
    {
        await using PostgresOperationFixture original = await PostgresOperationFixture.CreateAsync();
        string login = "cis_scoped_lock_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await original.ExecuteAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}'");
        try
        {
            await using PostgresOperationFixture runtime = original.OpenClient(login, password, prepared: true);
            var expanded = new PostgreSqlMigrationPlan("operations-expansion",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema, requireFeature: true)]);
            PostgreSqlMigrationResult ready = await expanded.PrepareAsync(original.Source, runtime.Source);
            Assert.IsTrue(ready.Succeeded, ready.Detail);
            string application = original.Application.Application;
            string environment = original.Application.Environment;
            var alpha = new OperationIdentity(application, environment, "tenant-alpha", "Debit", "alpha-claim");
            var beta = new OperationIdentity(application, environment, "tenant-beta", "Debit", "beta-claim");
            var fingerprint = new OperationFingerprint(new("lock-fixture", 1), new byte[32]);
            var result = new OperationStoredResult(new("lock-fixture-result", 1), OperationBusinessDecision.Succeeded, "result"u8.ToArray());
            var activation = new PostgreSqlOperationLifecycleActivation(application, environment, beta.Scope, login, []);
            var plan = new PostgreSqlMigrationPlan("operations-fresh-lock-order",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema, activation: activation)], new()
                {
                    LockTimeout = TimeSpan.FromSeconds(10),
                    StatementTimeout = TimeSpan.FromSeconds(20)
                });

            ILocalTransaction writer = await runtime.Factory.BeginAsync("Ledger");
            Task<PostgreSqlMigrationResult>? preparation = null;
            try
            {
                int writerPid = await PostgresOperationFixture.PidAsync(writer.Context);
                Assert.AreEqual(OperationClaimDisposition.Acquired,
                    (await runtime.Journal.TryClaimAsync(writer.Context, alpha, fingerprint)).Disposition);
                preparation = plan.PrepareAsync(original.Source, runtime.Source);
                await using NpgsqlConnection observer = await original.Source.OpenConnectionAsync();
                _ = await PostgresOperationFixture.FindBlockedBackendAsync(observer, writerPid);

                Assert.AreEqual(OperationClaimDisposition.Acquired,
                    (await runtime.Journal.TryClaimAsync(writer.Context, beta, fingerprint)).Disposition);
                await runtime.Journal.WriteCompletedAsync(writer.Context, alpha, fingerprint, result, new());
                await runtime.Journal.WriteCompletedAsync(writer.Context, beta, fingerprint, result, new());
                await CommitAsync(writer);
            }
            finally
            {
                try
                {
                    await writer.DisposeAsync();
                }
                finally
                {
                    if (preparation is not null)
                    {
                        await ((Task)preparation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                }
            }

            Assert.IsNotNull(preparation);
            PostgreSqlMigrationResult refused = await preparation;
            Assert.IsFalse(refused.Succeeded);
            StringAssert.Contains(refused.Detail, "has retained evidence");
        }
        finally
        {
            await original.ExecuteAsync($"DROP OWNED BY {login}; DROP ROLE {login};");
        }
    }

    [TestMethod]
    public async Task FreshOperationsInstallationActivatesWithoutInventedRetiredLogin()
    {
        await using PostgresOperationFixture original = await PostgresOperationFixture.CreateAsync();
        string schema = "cis_fresh_operations_" + Guid.NewGuid().ToString("N");
        string login = "cis_fresh_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await original.ExecuteAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}'");
        try
        {
            await using PostgresOperationFixture runtime = original.OpenClient(login, password, prepared: true);
            var activation = new PostgreSqlOperationLifecycleActivation(original.Application.Application,
                original.Application.Environment, "tenant-fresh", login, []);
            var plan = new PostgreSqlMigrationPlan("operations-fresh",
                [PostgreSqlOperationSchema.GetMigrationModule(schema, activation: activation)]);
            PostgreSqlMigrationResult result = await plan.PrepareAsync(original.Source, runtime.Source);
            Assert.IsTrue(result.Succeeded, result.Detail);
            PostgreSqlMigrationHistory install = result.Modules.Single().Completed.Single(step => step.Id == "operations-install-v1");
            Assert.AreEqual("installed", install.Provenance);
            Assert.IsTrue((await plan.ValidateAsync(runtime.Source)).Succeeded);
            Assert.IsTrue((await plan.PrepareAsync(original.Source, runtime.Source)).Succeeded);

            await using (NpgsqlConnection fixtureConnection = await original.Source.OpenConnectionAsync())
            await using (var seed = new NpgsqlCommand($"""
                INSERT INTO "{schema}".operation_journal
                    (application, environment, scope, operation_name, idempotency_key, fingerprint_contract,
                        fingerprint_version, fingerprint)
                VALUES (@application, @environment, 'tenant-existing', 'Debit', 'legacy', 'fixture', 1, @fingerprint)
                """, fixtureConnection))
            {
                seed.Parameters.AddWithValue("application", activation.Application);
                seed.Parameters.AddWithValue("environment", activation.Environment);
                seed.Parameters.AddWithValue("fingerprint", new byte[32]);
                await seed.ExecuteNonQueryAsync();
            }
            var existing = new PostgreSqlMigrationPlan("operations-existing-scope",
                [PostgreSqlOperationSchema.GetMigrationModule(schema, activation: activation with { Scope = "tenant-existing" })]);
            PostgreSqlMigrationResult refused = await existing.PrepareAsync(original.Source, runtime.Source);
            Assert.IsFalse(refused.Succeeded);
            StringAssert.Contains(refused.Detail ?? "", "has retained evidence");
        }
        finally
        {
            await original.ExecuteAsync($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE; DROP OWNED BY {login}; DROP ROLE {login};");
        }
    }

    [TestMethod]
    public async Task PreparationAdoptsOfflineLifecycleWithoutReallocatingRetainedIdentities()
    {
        await using PostgresOperationFixture original = await CreateAsync();
        await using AsyncServiceScope originalScope = original.CreateScope();
        var oldService = originalScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var oldProtection = originalScope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        string login = "cis_adoption_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        OperationProtectionLocator protection = Locator("preparation-adoption");
        AuthorizedProtectionChange change = await AuthorizeAsync(oldProtection, OperationProtectionTarget.Initial(Lookup("offline")),
            OperationProtectionChange.CreateAndAttach(protection, ReservationContract));
        OperationExecution<DebitReceipt> before;
        await using (ILocalTransaction owner = await original.Factory.BeginAsync("Ledger"))
        {
            before = await PrepareAsync(original, oldService, owner.Context, "offline");
            Assert.IsTrue((await oldProtection.ApplyAsync(owner.Context, change, before.Reference)).RequestedGuaranteeSatisfied);
            await CommitAsync(owner);
        }

        await original.ExecuteAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}'");
        try
        {
            await using PostgresOperationFixture runtime = original.OpenClient(login, password, lifecycle: Policies(acceptNew: false),
                prepared: true);
            await using AsyncServiceScope runtimeScope = runtime.CreateScope();
            var plan = new PostgreSqlMigrationPlan("operations-offline-adoption",
                [PostgreSqlOperationSchema.GetMigrationModule(original.Schema, requireFeature: true)]);
            PostgreSqlMigrationResult adopted = await plan.PrepareAsync(original.Source, runtime.Source);
            Assert.IsTrue(adopted.Succeeded, adopted.ToString());
            PostgreSqlMigrationHistory install = adopted.Modules.Single().Completed.Single(step => step.Id == "operations-install-v1");
            Assert.AreEqual("adopted", install.Provenance);
            Assert.AreEqual("operations-offline-v2", install.Baseline);
            await using (NpgsqlConnection observer = await original.Source.OpenConnectionAsync())
            await using (var marker = new NpgsqlCommand($"SELECT version FROM {original.Qualified("schema_version")}", observer))
            {
                Assert.AreEqual(2, await marker.ExecuteScalarAsync());
            }

            var current = runtimeScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            OperationLookup<DebitReceipt> recovered = await current.GetResultAsync<DebitReceipt>(Lookup("offline"));
            Assert.AreEqual(OperationLookupDisposition.Found, recovered.Disposition);
            Assert.AreEqual(before.Reference, recovered.Reference);
            Assert.AreEqual(before.Decision?.Value, recovered.Decision?.Value);
            var inspection = runtimeScope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
            OperationProtectionInspection retained = await inspection.InspectAsync(
                OperationProtectionInspectionRequest.Operation(Lookup("offline"), recovered.Reference!));
            Assert.IsNotNull(retained.Memberships);
            Assert.HasCount(1, retained.Memberships);

            await original.ExecuteAsync($"ALTER POLICY operation_lifecycle_owner ON {original.JournalTable} USING (true) WITH CHECK (true)");
            PostgreSqlMigrationResult drift = await plan.ValidateAsync(runtime.Source);
            Assert.IsFalse(drift.Succeeded);
            StringAssert.Contains(drift.Detail ?? "", "packaged scoped lifecycle fence");
        }
        finally
        {
            await original.ExecuteAsync($"DROP OWNED BY {login}; DROP ROLE {login};");
        }
    }

    private static async Task<DebitReceipt> CreateAndCommitAsync(PostgresOperationFixture fixture,
        IDurableOperationService service, string key, string scope)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger");
        OperationExecution<DebitReceipt> operation = await service.ExecuteAsync<DebitInput, DebitReceipt>(owner.Context,
            PostgresOperationFixture.Request(key: key, scope: scope), fixture.HandleAsync);
        Assert.AreEqual(OperationExecutionDisposition.Prepared, operation.Disposition);
        Assert.IsNotNull(operation.Decision?.Value);
        await CommitAsync(owner);
        return operation.Decision.Value;
    }
}
