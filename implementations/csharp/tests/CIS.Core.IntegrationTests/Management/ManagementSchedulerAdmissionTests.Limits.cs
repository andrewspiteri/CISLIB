using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task OneInvalidSelectedResourceRefusesTheWholeNativeFanoutBeforeAnyOutgoingIntent()
    {
        ManagementSchedulerOptions selected = Deployment(payload: new("object", false,
            [new("Value", true, new("string", false)), new("Resource", true, new("string", false))]));
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        await AddTask(fixture, setup, resource: new("field", EventPath: "/Resource"));
        ManagementSchedulerCatalogState before = await AdmissionLimitCatalog(setup, selected);
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract,
            "{\"Value\":\"valid input\",\"Resource\":\" \"}");
        using HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence);
        await AdmissionLimitProblem(response, "management.scheduler.capture_unavailable");
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run_capsule"));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(0L, await Wakeups(fixture));
        Assert.AreEqual(before.UsedBytes, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
    }

    [TestMethod]
    public async Task NativeExactly64TargetsCommitAndA65thRefusesTheWholeNewEventWithoutChangingOriginalResults()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        var tasks = new List<string>();
        for (int index = 0; index < 64; index++)
        {
            tasks.Add((await AddTask(fixture, setup)).TaskId);
        }
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract,
            "{\"Value\":\"exactly64\"}");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            await Receipt(response);
        }
        ManagementSchedulerEventReceipt original = await ReadReceipt(fixture.Client("operator-a"), fixture, setup, occurrence.EventId);
        Assert.AreEqual(64, original.RunCount);
        Assert.HasCount(64, original.RunIds!);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(64L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(64L, await Rows(fixture, "scheduler_run_capsule"));
        CollectionAssert.AreEquivalent(tasks.ToArray(), (await Capsules(fixture)).Select(item => item.TaskId).ToArray());
        string[] retained = await AdmissionLimitRetainedBytes(fixture);

        await AddTask(fixture, setup);
        ManagementSchedulerCatalogState before = await AdmissionLimitCatalog(setup, selected);
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b", 1), fixture, setup,
            occurrence with
            {
                EventId = Guid.NewGuid().ToString("D")
            }))
        {
            await AdmissionLimitProblem(response, "management.scheduler.fanout_exceeded");
        }
        CollectionAssert.AreEqual(retained, await AdmissionLimitRetainedBytes(fixture));
        Assert.AreEqual(before.UsedBytes, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(64L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(64L, await Rows(fixture, "scheduler_run_capsule"));
        ManagementSchedulerEventReceipt recovered = await ReadReceipt(fixture.Client("operator-a"), fixture, setup, occurrence.EventId);
        CollectionAssert.AreEqual(original.RunIds!.ToArray(), recovered.RunIds!.ToArray());
        Assert.AreEqual(original.AcceptedAtUtc, recovered.AcceptedAtUtc);
    }

    [TestMethod]
    public async Task NativeIndividuallyValidLargeCapsulesRefuseA64TargetAdmissionAbove4MiBWithoutPartialWrites()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        string payload = JsonSerializer.Serialize(new
        {
            Value = new string('x', 63 * 1024)
        });
        Assert.IsLessThanOrEqualTo(ManagementSchedulerLimits.MaximumPayloadBytes, Encoding.UTF8.GetByteCount(payload));
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, payload);
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule[] first = await Capsules(fixture);
        Assert.HasCount(1, first);
        int capsuleBytes = ManagementSchedulerWire.EncodeResponse(first[0]).Length;
        Assert.IsLessThanOrEqualTo(ManagementSchedulerLimits.MaximumCapsuleBytes, capsuleBytes);
        Assert.IsTrue(64L * capsuleBytes > ManagementSchedulerLimits.MaximumAdmissionBytes,
            "The real accepted capsule's fixed-width identities and captured input already exceed the whole-admission bound at64 targets.");
        for (int index = 1; index < 64; index++)
        {
            await AddTask(fixture, setup);
        }
        string[] retained = await AdmissionLimitRetainedBytes(fixture);
        ManagementSchedulerCatalogState before = await AdmissionLimitCatalog(setup, selected);
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b", 1), fixture, setup,
            occurrence with
            {
                EventId = Guid.NewGuid().ToString("D")
            }))
        {
            await AdmissionLimitProblem(response, "management.scheduler.admission_too_large");
        }
        CollectionAssert.AreEqual(retained, await AdmissionLimitRetainedBytes(fixture));
        Assert.AreEqual(before.UsedBytes, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run_capsule"));
        Assert.AreEqual(1, (await ReadReceipt(fixture.Client("operator-a"), fixture, setup, occurrence.EventId)).RunCount);
    }

    [TestMethod]
    public async Task NativeFullLogicalQuotaStillCancelsAnAcceptedPendingRunUsingOnlyItsProtectedControlReserve()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract,
            "{\"Value\":\"protected settlement\"}");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            await Receipt(response);
        }
        string runId = (await ReadReceipt(fixture.Client("operator-a"), fixture, setup, occurrence.EventId)).RunIds!.Single();
        SchedulerPendingRunControl before = await AdmissionLimitControl(fixture, setup, runId, selected);
        Assert.IsTrue(before.PendingAdmissionPermitted);
        Assert.AreEqual(0, before.OrdinaryRecordsUsed);
        Assert.AreEqual(0, before.TerminalRecordsUsed);
        Assert.AreEqual("0", before.Run.AttemptCount);
        Assert.IsTrue(before.OrdinaryReservedBytes >= 64L * selected.WireLimits.MaximumBodyBytes);
        Assert.IsTrue(before.TerminalReservedBytes >= selected.WireLimits.MaximumBodyBytes);
        Assert.IsGreaterThan(0L, before.ControlReservedBytes);
        string[] immutable = (await AdmissionLimitRetainedBytes(fixture)).Where(item => !item.StartsWith("run|", StringComparison.Ordinal)).ToArray();
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        long runCharge = await AdmissionLimitScalar(fixture, "SELECT logical_bytes FROM " + AdmissionLimitTable(fixture, "scheduler_run"));
        ManagementSchedulerCatalogState current = await AdmissionLimitCatalog(setup, selected);
        var full = new ManagementSchedulerOptions(selected.Definitions, current.UsedBytes, selected.WorkloadBindings);
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            await setup.Store.ApplySchedulerCatalogAsync(owner.Context, full, CancellationToken.None);
            TransactionCompletion completion = await owner.CommitAsync();
            Assert.AreEqual(TransactionOutcome.Committed, completion.Outcome);
            Assert.IsEmpty(completion.CleanupErrors);
        }
        ManagementSchedulerCatalogState atCapacity = await AdmissionLimitCatalog(setup, full);
        Assert.AreEqual(current.UsedBytes, atCapacity.UsedBytes);
        Assert.AreEqual(atCapacity.UsedBytes, atCapacity.QuotaBytes);
        await Effect(fixture, context => setup.Store.CancelSchedulerPendingRunAsync(context,
            fixture.ApplicationA, runId, full, CancellationToken.None));

        SchedulerPendingRunControl cancelled = await AdmissionLimitControl(fixture, setup, runId, full);
        Assert.AreEqual("cancelled", cancelled.Run.State);
        Assert.IsTrue(cancelled.Run.CancellationRequested);
        Assert.IsFalse(cancelled.PendingAdmissionPermitted);
        Assert.AreEqual("0", cancelled.Run.AttemptCount);
        Assert.AreEqual(before.ControlRevision + 1, cancelled.ControlRevision);
        Assert.IsTrue(cancelled.ControlReservedBytes < before.ControlReservedBytes);
        Assert.AreEqual(before.OrdinaryRecordsUsed, cancelled.OrdinaryRecordsUsed);
        Assert.AreEqual(before.TerminalRecordsUsed, cancelled.TerminalRecordsUsed);
        Assert.AreEqual(before.OrdinaryReservedBytes, cancelled.OrdinaryReservedBytes);
        Assert.AreEqual(before.TerminalReservedBytes, cancelled.TerminalReservedBytes);
        Assert.AreEqual(runCharge, await AdmissionLimitScalar(fixture, "SELECT logical_bytes FROM " + AdmissionLimitTable(fixture, "scheduler_run")));
        Assert.AreEqual(atCapacity.UsedBytes, (await AdmissionLimitCatalog(setup, full)).UsedBytes);
        CollectionAssert.AreEqual(immutable, (await AdmissionLimitRetainedBytes(fixture)).Where(item => !item.StartsWith("run|", StringComparison.Ordinal)).ToArray());
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
    }

    private static async Task AdmissionLimitProblem(HttpResponseMessage response, string code)
    {
        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode, await response.Content.ReadAsStringAsync());
        ManagementSchedulerProblem? problem = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerProblem>(
            await response.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(problem);
        Assert.AreEqual(code, problem.Code);
    }

    private static async Task<ManagementSchedulerCatalogState> AdmissionLimitCatalog(AdmissionSetup setup, ManagementSchedulerOptions selected)
    {
        ManagementStoreResult<ManagementSchedulerCatalogState> result = await setup.Store.ReadSchedulerCatalogAsync(selected, CancellationToken.None);
        Assert.IsTrue(result.IsKnownCommitted, result.Code);
        Assert.IsNotNull(result.Value);
        return result.Value;
    }

    private static async Task<SchedulerPendingRunControl> AdmissionLimitControl(ManagementHostFixture fixture,
        AdmissionSetup setup, string runId, ManagementSchedulerOptions selected)
    {
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("management");
        SchedulerPendingRunControl? result = await setup.Store.ReadSchedulerPendingAdmissionAsync(owner.Context,
            fixture.ApplicationA, runId, selected, CancellationToken.None);
        Assert.IsNotNull(result);
        TransactionCompletion completion = await owner.RollbackAsync();
        Assert.IsEmpty(completion.CleanupErrors);
        return result;
    }

    private static async Task<long> AdmissionLimitScalar(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static string AdmissionLimitTable(ManagementHostFixture fixture, string table)
        => "\"" + fixture.Options.Persistence.Schema + "\".\"" + table + "\"";

    private static async Task<string[]> AdmissionLimitRetainedBytes(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand($"""
            SELECT kind,object_key,encode(body,'hex'),encode(extra,'hex'),encode(authority,'hex') FROM (
                SELECT 'event' AS kind,concat_ws('/',application_id,trigger_id,event_id,event_scope) AS object_key,body,receipt_body AS extra,receipt_targets AS authority
                FROM {AdmissionLimitTable(fixture, "scheduler_event")}
                UNION ALL SELECT 'run',run_id::text,body,''::bytea,''::bytea FROM {AdmissionLimitTable(fixture, "scheduler_run")}
                UNION ALL SELECT 'capsule',run_id::text,body,digest,''::bytea FROM {AdmissionLimitTable(fixture, "scheduler_run_capsule")}
            ) retained ORDER BY kind,object_key
            """);
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join('|', reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }
        return rows.ToArray();
    }
}
