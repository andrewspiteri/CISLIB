using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeVersion13UpgradePreservesPendingCancelledRunReportsCapsulesReceiptsAndProtectedReferences()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        await AddTask(fixture, setup);
        string eventId = Guid.NewGuid().ToString("D");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, eventId, Timestamp(), EventContract, "{\"Value\":\"retained version13 reports\"}")))
        {
            await Receipt(response);
        }
        string[] runs = (await ReadReceipt(fixture.Client("operator-a"), fixture, setup, eventId)).RunIds!.ToArray();
        await Effect(fixture, context => setup.Store.CancelSchedulerPendingRunAsync(context,
            fixture.ApplicationA, runs[0], selected, CancellationToken.None));
        string[] bytes = await AdmissionLimitRetainedBytes(fixture);
        string[] reservations = await HistoryMigrationReservations(fixture);
        string[] references = await HistoryMigrationReferences(fixture);
        long charge = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        await fixture.StopReplicasAsync();

        // Reconstruct the actual prior physical layout. The fixture has no later attempt,
        // calendar or worker diagnostic history; changing only the marker would not exercise migration.
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_calendar"));
        string T(string name) => AdmissionLimitTable(fixture, name);
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"""
                    DROP TABLE {T("scheduler_attempt")};
                    DROP TABLE {T("scheduler_daily_aggregate")};
                    DROP TABLE {T("scheduler_calendar")};
                    ALTER TABLE {T("scheduler_run")} DROP COLUMN worker_waiting_body,DROP COLUMN worker_waiting_bytes;
                    DROP INDEX {T("scheduler_run_terminal_history")};
                    ALTER TABLE {T("scheduler_run")} DROP CONSTRAINT scheduler_run_provenance_budget;
                    ALTER TABLE {T("scheduler_run")} DROP COLUMN business_attempts_used,DROP COLUMN terminal_established,
                        DROP COLUMN all_settled,DROP COLUMN history_pruned,DROP COLUMN completed_at,DROP COLUMN provenance_body;
                    ALTER TABLE {T("scheduler_run")} ADD CONSTRAINT scheduler_run_run_id_fkey
                        FOREIGN KEY(run_id) REFERENCES {T("scheduler_run_capsule")}(run_id);
                    ALTER TABLE {T("management_schema_version")} DROP CONSTRAINT management_schema_version_version_check;
                    UPDATE {T("management_schema_version")} SET version=13;
                    ALTER TABLE {T("management_schema_version")} ADD CONSTRAINT management_schema_version_version_check CHECK(version=13);
                    """;
                await command.ExecuteNonQueryAsync(token);
            });
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        await using (ILocalTransaction read = await fixture.Transactions.BeginAsync("management"))
        {
            await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementSchema.ValidateAsync(read.Context, fixture.Options.Persistence.Schema));
            Assert.IsEmpty((await read.RollbackAsync()).CleanupErrors);
        }
        Assert.AreEqual(13L, await AdmissionLimitScalar(fixture, $"SELECT version::bigint FROM {T("management_schema_version")}"));
        CollectionAssert.AreEqual(bytes, await AdmissionLimitRetainedBytes(fixture));
        CollectionAssert.AreEqual(reservations, await HistoryMigrationReservations(fixture));
        await using (ILocalTransaction upgrade = await fixture.Transactions.BeginAsync("management"))
        {
            await ManagementSchema.InstallAsync(upgrade.Context, fixture.Options.Persistence.Schema,
                fixture.Options.Persistence, backend: fixture.Options.Backend);
            TransactionCompletion completion = await upgrade.CommitAsync();
            Assert.AreEqual(TransactionOutcome.Committed, completion.Outcome);
            Assert.IsEmpty(completion.CleanupErrors);
        }
        await using (ILocalTransaction read = await fixture.Transactions.BeginAsync("management"))
        {
            await ManagementSchema.ValidateAsync(read.Context, fixture.Options.Persistence.Schema);
            Assert.IsEmpty((await read.RollbackAsync()).CleanupErrors);
        }
        Assert.AreEqual((long)ManagementSchema.Version, await AdmissionLimitScalar(fixture, $"SELECT version::bigint FROM {T("management_schema_version")}"));
        CollectionAssert.AreEqual(bytes, await AdmissionLimitRetainedBytes(fixture));
        CollectionAssert.AreEqual(reservations, await HistoryMigrationReservations(fixture));
        CollectionAssert.AreEqual(references, await HistoryMigrationReferences(fixture));
        Assert.AreEqual(charge, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
        await using (ILocalTransaction read = await fixture.Transactions.BeginAsync("management"))
        {
            ManagementSchedulerRunDetail? pending = await setup.Store.ReadSchedulerRunDetailAsync(read.Context,
                fixture.ApplicationA, runs[1], selected, CancellationToken.None);
            ManagementSchedulerRunDetail? cancelled = await setup.Store.ReadSchedulerRunDetailAsync(read.Context,
                fixture.ApplicationA, runs[0], selected, CancellationToken.None);
            Assert.AreEqual("pending", pending!.Run.State);
            Assert.AreEqual("cancelled", cancelled!.Run.State);
            Assert.IsNotNull(pending.Capsule);
            Assert.IsNotNull(cancelled.Capsule);
            SchedulerRunPredecessor? terminal = await setup.Store.ReadSchedulerPredecessorAsync(read.Context,
                fixture.ApplicationA, runs[0], selected, CancellationToken.None);
            Assert.IsTrue(terminal!.EstablishedTerminal);
            Assert.IsFalse(terminal.IsManual);
            Assert.IsEmpty((await read.RollbackAsync()).CleanupErrors);
        }
    }

    private static Task<string[]> HistoryMigrationReservations(ManagementHostFixture fixture)
        => HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',run_id,ordinary_records_used,terminal_records_used,ordinary_reserved_bytes,
                terminal_reserved_bytes,control_reserved_bytes,record_byte_limit,logical_bytes)
            FROM {AdmissionLimitTable(fixture, "scheduler_run")} ORDER BY run_id
            """);

    private static Task<string[]> HistoryMigrationReferences(ManagementHostFixture fixture)
        => HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',owner_kind,application_id,object_id,revision,binding_id,assignment_generation,release_id)
            FROM {AdmissionLimitTable(fixture, "scheduler_settings_reference")} ORDER BY owner_kind,application_id,object_id,revision,release_id
            """);

    private static async Task<string[]> HistoryStoreStrings(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }
        return values.ToArray();
    }
}
