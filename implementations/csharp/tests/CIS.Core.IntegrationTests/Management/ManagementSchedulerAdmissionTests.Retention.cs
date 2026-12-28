using System.Text;
using CIS.Management;
using CIS.Management.Service;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Transactions;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task CompactOriginalReceiptAndReplayRemainUsableWithoutCancelledRunDetailOrCapsules()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"compact receipt\"}");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            await Receipt(response);
        }
        ManagementSchedulerEventReceipt original = await ReadReceipt(fixture.Client("operator-a"), fixture, setup, occurrence.EventId);
        string runId = original.RunIds!.Single();
        using (HttpResponseMessage response = await Cancel(fixture.Client("operator-a"), fixture, runId, "before-optional-detail-removal"))
        {
            await OperationResult(response);
        }
        Assert.AreEqual("cancelled", (await AdmissionLimitControl(fixture, setup, runId, selected)).Run.State);
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        string protectedBytes = await ProtectedReceiptBytes(fixture);
        // Remove only this fixture's known-terminal detail to exercise the compact dependency.
        // This does not qualify WORK160's age selection, quota release or retention implementation.
        await using (var remove = fixture.Source.CreateCommand($"""
            DELETE FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id=@run AND state='cancelled';
            DELETE FROM {AdmissionLimitTable(fixture, "scheduler_run_capsule")} WHERE run_id=@run
            """))
        {
            remove.Parameters.AddWithValue("run", Guid.Parse(runId));
            Assert.AreEqual(2, await remove.ExecuteNonQueryAsync());
        }
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run_capsule"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run"));
        ManagementSchedulerEventReceipt found = await ReadReceipt(fixture.Client("operator-a", 1), fixture, setup, occurrence.EventId);
        CollectionAssert.AreEqual(original.RunIds!.ToArray(), found.RunIds!.ToArray());
        Assert.AreEqual(original.AcceptedAtUtc, found.AcceptedAtUtc);
        Assert.AreEqual(1, found.RunCount);
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b", 1), fixture, setup, occurrence))
        {
            ManagementSchedulerEventReceipt replay = await Receipt(response);
            Assert.AreEqual("replayed", replay.Disposition);
            Assert.IsNull(replay.RunIds);
            Assert.IsNull(replay.RunCount);
        }
        Assert.AreEqual(protectedBytes, await ProtectedReceiptBytes(fixture));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run"));
    }

    [TestMethod]
    public async Task ExplicitVersionTwelveUpgradePreservesExistingRowsAndReadinessDoesNoRepair()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask retained = await AddTask(fixture, setup);
        await fixture.StopReplicaAsync(0);
        await fixture.StopReplicaAsync(1);
        string before = await PreAdmissionRows(fixture);
        await using (var oldLayout = fixture.Source.CreateCommand($"""
            DROP TABLE {AdmissionLimitTable(fixture, "scheduler_manual_event")};
            DROP TABLE {AdmissionLimitTable(fixture, "scheduler_run")};
            DROP TABLE {AdmissionLimitTable(fixture, "scheduler_event")};
            ALTER TABLE {AdmissionLimitTable(fixture, "management_schema_version")} DROP CONSTRAINT management_schema_version_version_check;
            UPDATE {AdmissionLimitTable(fixture, "management_schema_version")} SET version=12;
            ALTER TABLE {AdmissionLimitTable(fixture, "management_schema_version")} ADD CONSTRAINT management_schema_version_version_check CHECK(version=12)
            """))
        {
            await oldLayout.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsAsync<ManagementSchemaException>(() => ManagementDatabase.ValidateAsync(fixture.Transactions,
            fixture.Options, CancellationToken.None));
        Assert.AreEqual(before, await PreAdmissionRows(fixture));
        Assert.AreEqual(12L, await AdmissionLimitScalar(fixture,
            "SELECT version::bigint FROM " + AdmissionLimitTable(fixture, "management_schema_version")));
        await ManagementDatabase.InstallAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        await ManagementDatabase.ValidateAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual(before, await PreAdmissionRows(fixture));
        Assert.AreEqual((long)ManagementSchema.Version, await AdmissionLimitScalar(fixture,
            "SELECT version::bigint FROM " + AdmissionLimitTable(fixture, "management_schema_version")));
        await ManagementDatabase.InstallAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual(before, await PreAdmissionRows(fixture));
        await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).ToArray()));
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"reconstructed\"}");
        using HttpResponseMessage response = await Submit(fixture.Client("workload-b", 2), fixture, setup, occurrence);
        await Receipt(response);
        Assert.AreEqual(retained.TaskId, (await Capsules(fixture)).Single().TaskId);
    }

    private static async Task<string> ProtectedReceiptBytes(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand($"""
            SELECT encode(semantic_digest,'hex')||'/'||encode(body,'hex')||'/'||encode(receipt_body,'hex')||'/'||encode(receipt_targets,'hex')
            FROM {AdmissionLimitTable(fixture, "scheduler_event")} ORDER BY application_id,trigger_id,event_id,event_scope
            """);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> PreAdmissionRows(ManagementHostFixture fixture)
    {
        string[] tables = ["management_authority", "configuration_catalog", "configuration_definition", "configuration_binding",
            "configuration_publication", "configuration_release", "scheduler_catalog", "scheduler_definition", "scheduler_trigger",
            "scheduler_trigger_revision", "scheduler_task", "scheduler_task_revision"];
        var retained = new StringBuilder();
        foreach (string table in tables)
        {
            // Body columns remain bytea; row JSON renders their exact hex bytes rather than parsing their JSON.
            await using var command = fixture.Source.CreateCommand(
                $"SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text)::text,'[]') FROM {AdmissionLimitTable(fixture, table)} t");
            retained.Append(table).Append(':').Append((string)(await command.ExecuteScalarAsync())!).Append('\n');
        }
        return retained.ToString();
    }
}
