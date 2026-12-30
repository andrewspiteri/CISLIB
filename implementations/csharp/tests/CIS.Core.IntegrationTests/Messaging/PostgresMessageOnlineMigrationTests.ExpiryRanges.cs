using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    /// <summary>Exercise the historical three-index v3 store and its upgraded equivalent through a runtime login.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExpiryRangesShareTheWitnessAndSkipLockedRowsWithoutHidingEitherRange(bool upgrade)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        if (upgrade)
        {
            var plan = new PostgreSqlMigrationPlan("messaging-expiry-ranges",
                [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);
            PostgreSqlMigrationResult prepared = await plan.PrepareAsync(fixture.Source, runtime.Source);
            Assert.IsTrue(prepared.Succeeded, prepared.Detail);
        }

        TimeSpan elapsed = TimeSpan.FromTicks(10);
        MessageStageReceipt first = await StageForExpiryAsync(fixture, runtime, "Blue", elapsed);
        MessageStageReceipt second = await StageForExpiryAsync(fixture, runtime, "Green", elapsed);
        MessageStageReceipt blue = await StageForExpiryAsync(fixture, runtime, "Blue", TimeSpan.FromDays(1));
        MessageStageReceipt green = await StageForExpiryAsync(fixture, runtime, "Green", TimeSpan.FromDays(2));
        await StageForExpiryAsync(fixture, runtime, "Blue", TimeSpan.FromDays(3));
        await fixture.WaitForDatabaseTimeAsync(second.DeliveryExpiry!.DeadlineUtc);

        // Model a backward clock without changing any immutable deadline or moving the server clock.
        await fixture.SqlAsync($"""
            UPDATE {fixture.Table("outbox")} SET state=4, expiry_recorded_at=expiry_deadline
            WHERE record_id IN ('{blue.RecordId:D}', '{green.RecordId:D}')
            """);

        MessageExpiryBacklogObservation all = await ObserveRangesAsync(fixture, runtime, null, 4);
        Assert.AreEqual(2, all.Retirement.DueCount);
        Assert.AreEqual(4, all.Payload.DueCount);
        Assert.AreEqual(0, all.Metadata.DueCount);
        Assert.AreEqual((all.ObservedAtUtc - first.DeliveryExpiry!.DeadlineUtc).TotalSeconds,
            all.Payload.OldestAgeSeconds!.Value, 0.000001);
        Assert.AreEqual(all.Retirement.OldestAgeSeconds, all.Payload.OldestAgeSeconds);

        MessageExpiryBacklogObservation overflow = await ObserveRangesAsync(fixture, runtime, null, 3);
        Assert.IsNull(overflow.Payload.DueCount);
        Assert.AreEqual(2, overflow.Retirement.DueCount);
        Assert.AreEqual(2, (await ObserveRangesAsync(fixture, runtime, "Blue", 2)).Payload.DueCount);
        Assert.AreEqual(0, (await ObserveRangesAsync(fixture, runtime, "Absent", 1)).Payload.DueCount);
        Assert.AreEqual(0, (await MaintainRangesAsync(fixture, runtime, "Absent", 1)).DeliveryExpiry!.AffectedRecords);

        await using (NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync())
        await using (NpgsqlTransaction holds = await connection.BeginTransactionAsync())
        {
            await using var command = new NpgsqlCommand($"""
                SELECT record_id FROM {fixture.Table("outbox")}
                WHERE record_id IN ('{first.RecordId:D}', '{green.RecordId:D}') FOR UPDATE
                """, connection, holds);
            await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync())
            {
                Assert.IsTrue(await reader.ReadAsync());
                Assert.IsTrue(await reader.ReadAsync());
            }

            MessageMaintenanceCounts skipped = await MaintainRangesAsync(fixture, runtime, null, 3);
            Assert.AreEqual(new MessageExpiryMaintenanceCounts(2, 1, 2, 0), skipped.DeliveryExpiry);
            Assert.AreEqual(2, skipped.DeliveryExpiryBacklog!.Payload.DueCount);
            Assert.AreEqual(1, skipped.DeliveryExpiryBacklog.Retirement.DueCount);
            await holds.RollbackAsync();
        }

        MessageExpiryBacklogObservation futureOnly = await ObserveRangesAsync(fixture, runtime, "Green", 1);
        Assert.AreEqual(new MessageExpiryQueueObservation(1, 0), futureOnly.Payload);
        Assert.AreEqual(0, futureOnly.Retirement.DueCount);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 0),
            (await MaintainRangesAsync(fixture, runtime, "Blue", 1)).DeliveryExpiry);
        Assert.AreEqual(1, (await ObserveRangesAsync(fixture, runtime, null, 1)).Payload.DueCount);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 0, 1, 0),
            (await MaintainRangesAsync(fixture, runtime, "Green", 1)).DeliveryExpiry);
        Assert.AreEqual(new MessageExpiryQueueObservation(0, null),
            (await ObserveRangesAsync(fixture, runtime, null, 1)).Payload);
        Assert.AreEqual(5L, await fixture.CountAsync("outbox"));
    }

    /// <summary>A source also due for metadata removal consumes only one slot. Metadata ranks behind all sources.</summary>
    [TestMethod]
    public async Task ExpiryRangesKeepSourcePriorityAndSpendRemainingSlotsOnDistinctMetadata()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        TimeSpan elapsed = TimeSpan.FromTicks(10);
        MessageStageReceipt both = await StageForExpiryAsync(fixture, runtime, "Blue", elapsed, elapsed);
        MessageStageReceipt metadata = await StageForExpiryAsync(fixture, runtime, "Blue", elapsed, elapsed);
        MessageStageReceipt recorded = await StageForExpiryAsync(fixture, runtime, "Blue", TimeSpan.FromDays(1));
        await fixture.WaitForDatabaseTimeAsync(metadata.DeliveryExpiry!.MetadataDeadlineUtc!.Value);
        await fixture.SqlAsync($"""
            UPDATE {fixture.Table("outbox")} SET state=4, expiry_recorded_at=expiry_deadline,
                envelope=NULL, expiry_payload_removed_at=expiry_deadline WHERE record_id='{metadata.RecordId:D}';
            UPDATE {fixture.Table("outbox")} SET state=4, expiry_recorded_at=expiry_deadline WHERE record_id='{recorded.RecordId:D}';
            """);

        MessageExpiryBacklogObservation initial = await ObserveRangesAsync(fixture, runtime, "Blue", 2);
        Assert.AreEqual(2, initial.Payload.DueCount);
        Assert.AreEqual(2, initial.Metadata.DueCount);
        Assert.AreEqual(1, initial.Retirement.DueCount);

        // Keep the initial state for a second selection with a different limit.
        await using (ILocalTransaction owner = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessageMaintenanceCounts one = await fixture.Store.MaintainAsync(owner.Context,
                new(Application, Environment, fixture.Policy, 1) { StoreAlias = "Blue" });
            Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 1), one.DeliveryExpiry);
            Assert.AreEqual(new MessageExpiryQueueObservation(1, 0), one.DeliveryExpiryBacklog!.Payload);
            Assert.AreEqual(1, one.DeliveryExpiryBacklog.Metadata.DueCount);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }

        await using (ILocalTransaction owner = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessageMaintenanceCounts two = await fixture.Store.MaintainAsync(owner.Context,
                new(Application, Environment, fixture.Policy, 2) { StoreAlias = "Blue" });
            Assert.AreEqual(new MessageExpiryMaintenanceCounts(2, 1, 2, 1), two.DeliveryExpiry);
            Assert.AreEqual(1, two.DeliveryExpiryBacklog!.Metadata.DueCount);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }

        MessageMaintenanceCounts three = await MaintainRangesAsync(fixture, runtime, "Blue", 3);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(3, 1, 2, 2), three.DeliveryExpiry);
        Assert.AreEqual(0, three.DeliveryExpiryBacklog!.Metadata.DueCount);
        Assert.AreEqual(1L, await fixture.CountAsync("outbox"));
        await using ILocalTransaction verify = await runtime.Factory.BeginAsync("Messaging");
        MessageInspectionRecord retained = (await fixture.Store.InspectAsync(verify.Context, new(Application, Environment))).Single();
        Assert.AreEqual(recorded.RecordId, retained.RecordId);
        Assert.AreNotEqual(both.RecordId, retained.RecordId);
        Assert.IsFalse(retained.DeliveryExpiry!.HasPayload);
    }

    private static Task<MessageStageReceipt> StageForExpiryAsync(PostgresMessageFixture fixture, MigrationLogin runtime,
        string alias, TimeSpan window, TimeSpan? metadata = null)
    {
        var store = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion,
            DeliveryExpiryBindings = [new(Application, Environment, alias, Route, new("country.updated", 1),
                new("event-window", 1, window, metadata), "fixture")]
        });
        return StageAsync(runtime, store, Application);
    }

    private static async Task<MessageExpiryBacklogObservation> ObserveRangesAsync(PostgresMessageFixture fixture,
        MigrationLogin runtime, string? alias, int maximum)
    {
        await using ILocalTransaction owner = await runtime.Factory.BeginAsync("Messaging");
        MessageStoreObservation observed = await fixture.Store.ObserveAsync(owner.Context,
            new(Application, Environment, maximum) { StoreAlias = alias });
        return observed.DeliveryExpiry!;
    }

    private static async Task<MessageMaintenanceCounts> MaintainRangesAsync(PostgresMessageFixture fixture,
        MigrationLogin runtime, string? alias, int maximum)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await using ILocalTransaction owner = await runtime.Factory.BeginAsync("Messaging");
        MessageMaintenanceCounts observed = await fixture.Store.MaintainAsync(owner.Context,
            new(Application, Environment, fixture.Policy, maximum) { StoreAlias = alias }, limit.Token);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return observed;
    }
}
