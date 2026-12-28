using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeVersion14UpgradePreservesUnknownAttemptReportsReceiptsAndAllProtectedReservationsWithoutDiagnosticCharge()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        for (int index = 0; index < 2; index++)
        {
            using HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
                new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"legacy migration responsibility\"}"));
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule[] capsules = await Capsules(fixture);
        await Effect(fixture, context => setup.Store.CancelSchedulerPendingRunAsync(context,
            fixture.ApplicationA, capsules[1].RunId, selected, CancellationToken.None));
        string registration = await HistoryRegistration(fixture, "workload-a");
        await HistoryStoreReplica(fixture);
        HttpClient worker = fixture.Client("workload-a", 2);
        string run = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + capsules[0].RunId;
        var command = new ManagementSchedulerAttemptCommand(1, Guid.NewGuid().ToString("D"), registration, "execution",
            capsules[0].ExecutionContract, new("1.0.0", "legacy-reported-build", "legacy-reported-handler"), "1");
        Assert.AreEqual("admitted", (await HistorySend<ManagementSchedulerAttemptAdmission>(worker, HttpMethod.Post, run + "/attempts", command)).Disposition);
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, run + "/attempts/" + command.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "entered"));
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, run + "/attempts/" + command.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "interrupted", BusinessCompletion: "unknown"));
        // These are native authenticated historical observations; no callback or lease execution is claimed.
        string[] bytes = await AdmissionLimitRetainedBytes(fixture);
        string[] reports = await HistoryStoreAttemptFacts(fixture);
        string[] reservations = await HistoryMigrationReservations(fixture);
        string[] references = await HistoryMigrationReferences(fixture);
        long quota = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
            $"SELECT sum(worker_waiting_bytes)::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")}"));
        await fixture.StopReplicasAsync();
        await HistoryStoreSql(fixture, $"""
            ALTER TABLE {AdmissionLimitTable(fixture, "scheduler_run")} DROP COLUMN worker_waiting_body,DROP COLUMN worker_waiting_bytes;
            ALTER TABLE {AdmissionLimitTable(fixture, "management_schema_version")} DROP CONSTRAINT management_schema_version_version_check;
            UPDATE {AdmissionLimitTable(fixture, "management_schema_version")} SET version=14;
            ALTER TABLE {AdmissionLimitTable(fixture, "management_schema_version")} ADD CONSTRAINT management_schema_version_version_check CHECK(version=14);
            """);
        await using (ILocalTransaction read = await fixture.Transactions.BeginAsync("management"))
        {
            await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementSchema.ValidateAsync(read.Context, fixture.Options.Persistence.Schema));
            Assert.IsEmpty((await read.RollbackAsync()).CleanupErrors);
        }
        Assert.AreEqual(14L, await AdmissionLimitScalar(fixture,
            $"SELECT version::bigint FROM {AdmissionLimitTable(fixture, "management_schema_version")}"));
        CollectionAssert.AreEqual(bytes, await AdmissionLimitRetainedBytes(fixture));
        await using (ILocalTransaction upgrade = await fixture.Transactions.BeginAsync("management"))
        {
            await ManagementSchema.InstallAsync(upgrade.Context, fixture.Options.Persistence.Schema, fixture.Options.Persistence, backend: fixture.Options.Backend);
            TransactionCompletion completion = await upgrade.CommitAsync();
            Assert.AreEqual(TransactionOutcome.Committed, completion.Outcome);
            Assert.IsEmpty(completion.CleanupErrors);
        }
        Assert.AreEqual((long)ManagementSchema.Version, await AdmissionLimitScalar(fixture,
            $"SELECT version::bigint FROM {AdmissionLimitTable(fixture, "management_schema_version")}"));
        CollectionAssert.AreEqual(bytes, await AdmissionLimitRetainedBytes(fixture));
        CollectionAssert.AreEqual(reports, await HistoryStoreAttemptFacts(fixture));
        CollectionAssert.AreEqual(reservations, await HistoryMigrationReservations(fixture));
        CollectionAssert.AreEqual(references, await HistoryMigrationReferences(fixture));
        Assert.AreEqual(quota, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
            $"SELECT sum(worker_waiting_bytes)::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")}"));
        Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
            $"SELECT count(*) FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE worker_waiting_body IS NOT NULL"));
        await using ILocalTransaction current = await fixture.Transactions.BeginAsync("management");
        await ManagementSchema.ValidateAsync(current.Context, fixture.Options.Persistence.Schema);
        ManagementSchedulerRunDetail? unknown = await setup.Store.ReadSchedulerRunDetailAsync(current.Context,
            fixture.ApplicationA, capsules[0].RunId, selected, CancellationToken.None);
        Assert.AreEqual("outcomeUnknown", unknown!.Run.State);
        Assert.AreEqual(command.AttemptId, unknown.Attempts.Single().AttemptId);
        Assert.IsNotNull(unknown.Capsule);
        Assert.IsNull(unknown.Run.WorkerWaitingReason);
        Assert.IsEmpty((await current.RollbackAsync()).CleanupErrors);
    }
}
