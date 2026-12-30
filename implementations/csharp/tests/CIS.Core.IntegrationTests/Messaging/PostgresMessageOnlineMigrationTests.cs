using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[DoNotParallelize]
public sealed partial class PostgresMessageOnlineMigrationTests
{
    private const string Application = PostgresMessageFixture.Application;
    private const string Environment = PostgresMessageFixture.EnvironmentName;
    private const string OtherApplication = "rm04-other-service";
    private const string Route = "CountryEvents";

    [TestMethod]
    public Task OwnerActivationRetiresOldAccessAndPolicyRemovalStillEnforcesFiniteRows()
        => ExerciseOwnerActivationAsync(historical: null);

    [TestMethod]
    [TestCategory("HistoricalRuntime")]
    public async Task PinnedPreExpiryPublisherCoexistsAndCannotReenterTheActivatedOwner()
    {
        using var historical = new HistoricalMigrationFixture();
        await historical.BuildAsync();
        await ExerciseOwnerActivationAsync(historical);
    }

    private static async Task ExerciseOwnerActivationAsync(HistoricalMigrationFixture? historical)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin oldOwner = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin otherOwner = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin compatible = await MigrationLogin.CreateAsync(fixture);
        var ordinary = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema
        });
        var physical = new PostgreSqlMigrationPlan("messaging-compatible", [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);

        MessageStageReceipt? before = null;
        if (historical is null)
        {
            before = await StageAsync(otherOwner, ordinary, OtherApplication);
        }
        else
        {
            await historical.RunAsync(otherOwner.ConnectionString, "messaging", "round-trip", fixture.Schema, OtherApplication, Environment, "LegacyRoute");
        }
        PostgreSqlMigrationResult prepared = historical is null
            ? await physical.PrepareAsync(fixture.Source, compatible.Source)
            : await historical.RunDuringAsync(otherOwner.ConnectionString, () => physical.PrepareAsync(fixture.Source, compatible.Source),
                "messaging", "watch", fixture.Schema, OtherApplication, Environment, "LegacyRoute");
        Assert.IsTrue(prepared.Succeeded, prepared.Detail);
        Assert.AreEqual("adopted", prepared.Modules.Single().Completed.Single(step => step.Id == "install-v2").Provenance);
        Assert.AreEqual(2, await VersionAsync(fixture));
        if (historical is null)
        {
            await CompleteOrdinaryPublicationAsync(otherOwner, ordinary, OtherApplication, before!.RecordId);
        }
        else
        {
            await historical.RunAsync(otherOwner.ConnectionString, "messaging", "round-trip", fixture.Schema, OtherApplication, Environment, "LegacyRoute");
        }

        var activation = new PostgreSqlMessagingExpiryActivation(Application, Environment, compatible.Name, [oldOwner.Name]);
        var activate = new PostgreSqlMigrationPlan("messaging-finite", [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, activation: activation)]);
        var awareWithoutPolicy = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            EnforceDeliveryExpiry = true
        });
        var producer = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            EnforceDeliveryExpiry = true,
            DeliveryExpiryBindings = [new(Application, Environment, "Messaging", Route, new("country.updated", 1),
                new("retention", 1, TimeSpan.FromSeconds(2)), "revision-one")]
        });
        await Assert.ThrowsExactlyAsync<PostgresException>(() => StageAsync(compatible, producer, Application));
        MessageStageReceipt existing = await StageAsync(oldOwner, ordinary, Application);
        MessageReservation outstanding;
        if (historical is null)
        {
            await using ILocalTransaction transaction = await oldOwner.Factory.BeginAsync("Messaging");
            outstanding = (await ordinary.ReserveAsync(transaction.Context, new(Application, Environment, Guid.NewGuid()))).Single();
            Assert.AreEqual(existing.RecordId, outstanding.RecordId);
            Assert.AreEqual(TransactionOutcome.Committed, (await transaction.CommitAsync()).Outcome);
        }
        else
        {
            Guid reservationOwner = Guid.NewGuid();
            await historical.RunAsync(oldOwner.ConnectionString, "messaging", "reserve", fixture.Schema, Application,
                Environment, Route, reservationOwner.ToString(), existing.RecordId.ToString());
            outstanding = await ReadHistoricalReservationAsync(fixture, existing, reservationOwner);
        }

        await using (NpgsqlConnection oldSession = await oldOwner.Source.OpenConnectionAsync())
        {
            await oldOwner.RetireAsync();
            PostgreSqlMigrationResult blocked = await activate.PrepareAsync(fixture.Source, compatible.Source);
            Assert.IsFalse(blocked.Succeeded);
        }
        PostgreSqlMigrationResult active = historical is null
            ? await activate.PrepareAsync(fixture.Source, compatible.Source)
            : await historical.RunDuringAsync(otherOwner.ConnectionString, () => activate.PrepareAsync(fixture.Source, compatible.Source),
                "messaging", "watch", fixture.Schema, OtherApplication, Environment, "LegacyRoute");
        Assert.IsTrue(active.Succeeded, active.Detail);
        await Assert.ThrowsExactlyAsync<PostgresException>(async () =>
        {
            await using NpgsqlConnection denied = await oldOwner.Source.OpenConnectionAsync();
        });
        await using (ILocalTransaction resumed = await compatible.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationBodyRead body = await awareWithoutPolicy.ReadReservedPublicationAsync(resumed.Context, outstanding);
            Assert.AreEqual(MessagePublicationBodyDisposition.Available, body.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await resumed.CommitAsync()).Outcome);
        }

        MessageStageReceipt finite = await StageAsync(compatible, producer, Application);
        Assert.IsNotNull(finite.DeliveryExpiry);
        if (historical is not null)
        {
            await historical.RunAsync(compatible.ConnectionString, "messaging", "fenced", fixture.Schema, Application, Environment, "AnotherRoute");
            await historical.RunAsync(oldOwner.ConnectionString, "messaging", "denied", fixture.Schema, Application, Environment, "AnotherRoute");
            await historical.RunAsync(otherOwner.ConnectionString, "messaging", "round-trip", fixture.Schema, OtherApplication, Environment, "LegacyRoute");
        }
        await using (NpgsqlConnection noMarker = await compatible.Source.OpenConnectionAsync())
        await using (var probe = new NpgsqlCommand($"SELECT count(*) FROM {fixture.Table("outbox")} WHERE application=@application", noMarker))
        {
            probe.Parameters.AddWithValue("application", Application);
            Assert.AreEqual(0L, (long)(await probe.ExecuteScalarAsync())!);
        }
        await using (ILocalTransaction legacyRoute = await otherOwner.Factory.BeginAsync("Messaging"))
        {
            Assert.IsEmpty(await ordinary.ReserveAsync(legacyRoute.Context,
                new(Application, Environment, Guid.NewGuid())
                {
                    StoreAlias = "DifferentStore"
                }));
        }
        MessageStageReceipt after = await StageAsync(otherOwner, ordinary, OtherApplication);
        await CompleteOrdinaryPublicationAsync(otherOwner, ordinary, OtherApplication, after.RecordId);

        await fixture.WaitForDatabaseTimeAsync(finite.DeliveryExpiry.DeadlineUtc);
        await using (ILocalTransaction cleanup = await compatible.Factory.BeginAsync("Messaging"))
        {
            MessageMaintenanceCounts result = await awareWithoutPolicy.MaintainAsync(cleanup.Context, new(Application, Environment, new()));
            Assert.AreEqual(1, result.DeliveryExpiry!.PayloadsCleared);
            Assert.AreEqual(TransactionOutcome.Committed, (await cleanup.CommitAsync()).Outcome);
        }
        await using (ILocalTransaction observation = await compatible.Factory.BeginAsync("Messaging"))
        {
            MessageInspectionRecord record = (await awareWithoutPolicy.InspectAsync(observation.Context, new(Application, Environment)))
                .Single(item => item.RecordId == finite.RecordId);
            Assert.AreEqual("outbox.expired", record.State);
            Assert.IsFalse(record.DeliveryExpiry!.HasPayload);
            Assert.AreEqual(finite.DeliveryExpiry.DeadlineUtc, record.DeliveryExpiry.DeadlineUtc);
        }

        var older = new PostgreSqlMigrationPlan("messaging-ordinary-contract", [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema)]);
        PostgreSqlMigrationResult compatibleSuperset = await older.PrepareAsync(fixture.Source, otherOwner.Source);
        Assert.IsTrue(compatibleSuperset.Succeeded, compatibleSuperset.Detail);
        Assert.AreEqual(10, compatibleSuperset.Modules.Single().Completed.Count);
    }

    [TestMethod]
    public async Task FreshSchemaActivationNeedsOnlyTheOrdinaryRuntimeLogin()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        string schema = "cis_msg_fresh_" + Guid.NewGuid().ToString("N");
        var activation = new PostgreSqlMessagingExpiryActivation(Application, Environment, runtime.Name, []);
        var plan = new PostgreSqlMigrationPlan("messaging-fresh-finite", [PostgreSqlMessagingSchema.GetMigrationModule(schema, activation: activation)]);
        try
        {
            PostgreSqlMigrationResult installed = await plan.PrepareAsync(fixture.Source, runtime.Source);
            Assert.IsTrue(installed.Succeeded, installed.Detail);
            Assert.AreEqual("installed", installed.Modules.Single().Completed.Single(step => step.Id == "install-v2").Provenance);
            var producer = new PostgreSqlMessagingStore(new()
            {
                Schema = schema,
                EnforceDeliveryExpiry = true,
                DeliveryExpiryBindings = [new(Application, Environment, "Messaging", Route, new("country.updated", 1),
                    new("retention", 1, TimeSpan.FromSeconds(2)), "revision-one")]
            });
            Assert.IsNotNull((await StageAsync(runtime, producer, Application)).DeliveryExpiry);
            Assert.IsTrue((await plan.PrepareAsync(fixture.Source, runtime.Source)).Succeeded);
        }
        finally
        {
            await fixture.SqlAsync($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE");
        }
    }

    [TestMethod]
    public async Task OfflineExpiryAdoptionPreservesPhysicalMarkerAndValidatesExistingIndexDefinitions()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        var plan = new PostgreSqlMigrationPlan("messaging-adopt-offline-expiry",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);

        PostgreSqlMigrationResult adopted = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(adopted.Succeeded, adopted.Detail);
        Assert.AreEqual(3, await VersionAsync(fixture));
        Assert.AreEqual(6, adopted.Modules.Single().Completed.Count(step => step.Provenance == "adopted"));
        Assert.AreEqual("applied", adopted.Modules.Single().Completed.Single(step => step.Id == "outbox_delivery_expiry_recorded").Provenance);
        Assert.IsTrue((await plan.PrepareAsync(fixture.Source, runtime.Source)).Succeeded);

        await fixture.SqlAsync($"DROP INDEX {fixture.Table("outbox_delivery_expiry_due")}; CREATE INDEX outbox_delivery_expiry_due ON {fixture.Table("outbox")}(record_id)");
        PostgreSqlMigrationResult malformed = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsFalse(malformed.Succeeded);
        StringAssert.Contains(malformed.Detail!, "does not match the packaged index definition");
    }

    /// <summary>A previous release owes exactly one concurrent index. Its original step receipts remain intact.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RecordedExpiryIndexUpgradesExistingHistoryAndRejectsPhysicalDrift(bool offline)
    {
        const string index = "outbox_delivery_expiry_recorded";
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: offline);
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        PostgreSqlMigrationModule current = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true);
        PostgreSqlMigrationStep addition = current.Steps.Last();
        Assert.AreEqual(index, addition.Id);
        Assert.IsFalse(addition.Transactional);
        Assert.IsEmpty(addition.AdoptFrom);

        var old = new PostgreSqlMigrationPlan("messaging-before-recorded-index",
            [current with { Steps = current.Steps.SkipLast(1).ToArray() }]);
        PostgreSqlMigrationResult original = await old.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(original.Succeeded, original.Detail);
        var plan = new PostgreSqlMigrationPlan("messaging-recorded-index", [current]);
        PostgreSqlMigrationResult missing = await plan.ValidateAsync(runtime.Source);
        Assert.IsFalse(missing.Succeeded);
        Assert.AreEqual(index, missing.Modules.Single().Pending.Single());

        string wrong = $"CREATE INDEX {index} ON {fixture.Table("outbox")}(application, environment, expiry_deadline, record_id)";
        await fixture.SqlAsync(wrong);
        PostgreSqlMigrationResult conflict = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsFalse(conflict.Succeeded);
        StringAssert.Contains(conflict.Detail!, "does not match the packaged index definition");
        await fixture.SqlAsync($"DROP INDEX {fixture.Table(index)}");

        PostgreSqlMigrationResult upgraded = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(upgraded.Succeeded, upgraded.Detail);
        var completed = upgraded.Modules.Single().Completed;
        var previous = original.Modules.Single().Completed;
        CollectionAssert.IsSubsetOf(previous.ToArray(), completed.ToArray());
        var receipt = completed.Except(previous).Single();
        Assert.AreEqual(index, receipt.Id);
        Assert.AreEqual("applied", receipt.Provenance);
        Assert.AreEqual(offline ? 3 : 2, await VersionAsync(fixture));
        Assert.IsTrue((await plan.ValidateAsync(runtime.Source)).Succeeded);
        Assert.IsTrue((await old.ValidateAsync(runtime.Source)).Succeeded);

        // A receipt alone never proves that the partial predicate still holds.
        await fixture.SqlAsync($"DROP INDEX {fixture.Table(index)}; {wrong}");
        PostgreSqlMigrationResult drift = await plan.ValidateAsync(runtime.Source);
        Assert.IsFalse(drift.Succeeded);
        StringAssert.Contains(drift.Detail!, "does not match the packaged index definition");
        Assert.IsFalse((await plan.PrepareAsync(fixture.Source, runtime.Source)).Succeeded);
    }

    private static async Task<MessageReservation> ReadHistoricalReservationAsync(PostgresMessageFixture fixture,
        MessageStageReceipt receipt, Guid reservationOwner)
    {
        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT encoded_length,reservation_version,reserved_until,created_at,attempts
            FROM {fixture.Table("outbox")}
            WHERE record_id=@record AND state=1 AND reservation_owner=@owner
            """, connection);
        command.Parameters.AddWithValue("record", receipt.RecordId);
        command.Parameters.AddWithValue("owner", reservationOwner);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        return new(receipt.RecordId, receipt.MessageId, Application, Environment, new(Route), MessageRecordPurpose.Application,
            1, 0, null, receipt.Digest, reader.GetInt32(0), reservationOwner, reader.GetInt64(1),
            reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3), reader.GetInt32(4));
    }

    private static async Task<int> VersionAsync(PostgresMessageFixture fixture)
    {
        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"SELECT version FROM {fixture.Table("schema_version")}", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<MessageStageReceipt> StageAsync(MigrationLogin login, PostgreSqlMessagingStore store, string application)
    {
        await using ILocalTransaction transaction = await login.Factory.BeginAsync("Messaging");
        MessageStageReceipt staged = await store.StageAsync(transaction.Context,
            PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message()) with
            {
                Application = application
            });
        Assert.AreEqual(TransactionOutcome.Committed, (await transaction.CommitAsync()).Outcome);
        return staged;
    }

    private static async Task CompleteOrdinaryPublicationAsync(MigrationLogin login, PostgreSqlMessagingStore store, string application, Guid expected)
    {
        await using ILocalTransaction transaction = await login.Factory.BeginAsync("Messaging");
        MessageReservation reservation = (await store.ReserveAsync(transaction.Context, new(application, Environment, Guid.NewGuid()))).Single();
        Assert.AreEqual(expected, reservation.RecordId);
        Assert.IsNotNull(await store.ReadReservedMessageAsync(transaction.Context, reservation));
        Assert.IsTrue(await store.RecordPublicationAsync(transaction.Context, new(reservation, new(MessagePublicationDisposition.Confirmed))));
        Assert.AreEqual(TransactionOutcome.Committed, (await transaction.CommitAsync()).Outcome);
    }

    private sealed class MigrationLogin : IAsyncDisposable
    {
        private readonly PostgresMessageFixture fixture;
        private readonly ServiceProvider services;
        private bool removed;

        private MigrationLogin(PostgresMessageFixture fixture, string name, string connectionString, NpgsqlDataSource source, ServiceProvider services)
        {
            this.fixture = fixture;
            this.services = services;
            Name = name;
            ConnectionString = connectionString;
            Source = source;
        }

        internal string Name
        {
            get;
        }
        internal string ConnectionString
        {
            get;
        }
        internal NpgsqlDataSource Source
        {
            get;
        }
        internal ILocalTransactionFactory Factory => services.GetRequiredService<ILocalTransactionFactory>();

        internal static async Task<MigrationLogin> CreateAsync(PostgresMessageFixture fixture)
        {
            string name = "cis_msg_" + Guid.NewGuid().ToString("N");
            string password = Guid.NewGuid().ToString("N");
            await fixture.SqlAsync($"""
                CREATE ROLE {name} LOGIN PASSWORD '{password}';
                GRANT USAGE ON SCHEMA "{fixture.Schema}" TO {name};
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA "{fixture.Schema}" TO {name};
                """);
            var settings = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Username = name, Password = password, Pooling = false };
            NpgsqlDataSource source = NpgsqlDataSource.Create(settings.ConnectionString);
            var collection = new ServiceCollection();
            collection.AddCisAdoNetDatabase("Messaging", _ => source, new AdoNetDatabaseOptions
            {
                SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
            });
            return new(fixture, name, settings.ConnectionString, source, collection.BuildServiceProvider());
        }

        internal Task RetireAsync() => fixture.SqlAsync($"ALTER ROLE {Name} NOLOGIN; REVOKE USAGE ON SCHEMA \"{fixture.Schema}\" FROM {Name};");

        internal async Task RemoveAsync()
        {
            await fixture.SqlAsync($"DROP OWNED BY {Name}; DROP ROLE {Name};");
            removed = true;
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            await Source.DisposeAsync();
            if (!removed)
            {
                await RemoveAsync();
            }
        }
    }
}
