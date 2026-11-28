using System.Diagnostics;
using System.Net;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    [DataRow("cancel")]
    [DataRow("disable")]
    public async Task NativePendingControlAndItsOwningTransactionSerializeBothControlOrders(string intent)
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask first = await AddTask(fixture, setup);
        ManagementSchedulerTask second = await AddTask(fixture, setup);
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract,
            "{\"Value\":\"serialized control\"}");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule[] capsules = await Capsules(fixture);
        string firstRun = capsules.Single(item => item.TaskId == first.TaskId).RunId;
        string secondRun = capsules.Single(item => item.TaskId == second.TaskId).RunId;

        await Change(first, firstRun);
        var afterFirstControl = await AdmissionLimitControl(fixture, setup, firstRun, selected);
        Assert.IsFalse(afterFirstControl.PendingAdmissionPermitted);
        Assert.AreEqual("0", afterFirstControl.Run.AttemptCount);

        await using ILocalTransaction held = await fixture.Transactions.BeginAsync("management");
        var readBeforeControl = await setup.Store.ReadSchedulerPendingAdmissionAsync(held.Context,
            fixture.ApplicationA, secondRun, selected, CancellationToken.None);
        Assert.IsNotNull(readBeforeControl);
        Assert.IsTrue(readBeforeControl.PendingAdmissionPermitted);
        Task change = Change(second, secondRun);
        try
        {
            await WaitForOwnedNativeLock(fixture, change);
            Assert.IsFalse(change.IsCompleted, "The original context must retain its native admission/control locks after returning the read.");
        }
        finally
        {
            TransactionCompletion released = await held.RollbackAsync();
            Assert.IsEmpty(released.CleanupErrors);
            await change;
        }

        var afterSecondControl = await AdmissionLimitControl(fixture, setup, secondRun, selected);
        Assert.IsFalse(afterSecondControl.PendingAdmissionPermitted);
        Assert.AreEqual("0", afterSecondControl.Run.AttemptCount);
        Assert.AreEqual(0, afterSecondControl.OrdinaryRecordsUsed);
        Assert.AreEqual(0, afterSecondControl.TerminalRecordsUsed);
        Assert.AreEqual(2L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(1L, await Wakeups(fixture));

        async Task Change(ManagementSchedulerTask task, string runId)
        {
            if (intent == "cancel")
            {
                using HttpResponseMessage response = await Cancel(fixture.Client("operator-a", 1), fixture, runId,
                    "pending-cancel-" + runId);
                ManagementSchedulerOperationResult result = await OperationResult(response);
                Assert.AreEqual("cancellationRequested", result.Result!.Kind);
                Assert.AreEqual("committed", result.OriginalCompletion);
            }
            else
            {
                await Effect(fixture, context => setup.Store.ChangeSchedulerTaskStateAsync(context,
                    new(fixture.ApplicationA, task.TaskId, task.ETag, new(1, "disable", "Serialize pending admission with disable")),
                    Editor, selected, CancellationToken.None));
            }
        }
    }

    [TestMethod]
    public async Task NativePendingCancellationRetainsItsOriginalRunWriteAndRejectsUnpermittedCallers()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"cancel\"}");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            await Receipt(response);
        }
        string runId = (await Capsules(fixture)).Single().RunId;
        using (HttpResponseMessage denied = await Cancel(fixture.Client("operator-b"), fixture, runId, "no-run-resource-grant"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode, await denied.Content.ReadAsStringAsync());
        }
        string key = "original-pending-cancel";
        ManagementSchedulerOperationResult original;
        using (HttpResponseMessage response = await Cancel(fixture.Client("operator-a"), fixture, runId, key))
        {
            original = await OperationResult(response);
            Assert.AreEqual(ManagementSchedulerOperations.RunWrite, original.Operation.Name);
        }
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        using (HttpResponseMessage response = await Cancel(fixture.Client("operator-a", 1), fixture, runId, key))
        {
            ManagementSchedulerOperationResult replay = await OperationResult(response);
            Assert.AreEqual("replayed", replay.ResultSource);
            Assert.AreEqual(original.Operation, replay.Operation);
            Assert.AreEqual(original.Result, replay.Result);
        }
        using (HttpResponseMessage response = await fixture.Client("operator-a").GetAsync(
            "applications/" + fixture.ApplicationA + "/scheduler/runs/" + runId + "/operations/" + key))
        {
            ManagementSchedulerOperationResult found = await OperationResult(response);
            Assert.AreEqual("found", found.ResultSource);
            Assert.AreEqual(original.Result, found.Result);
        }
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(1L, await Wakeups(fixture));
        Assert.AreEqual("cancelled", (await AdmissionLimitControl(fixture, setup, runId, selected)).Run.State);
    }

    private static async Task<HttpResponseMessage> Cancel(HttpClient actor, ManagementHostFixture fixture, string runId, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "applications/" + fixture.ApplicationA + "/scheduler/runs/" + runId + "/cancellation")
        {
            Content = new ByteArrayContent(ManagementSchedulerWire.EncodeRequest(new ManagementSchedulerStateCommand(1, "cancel", "Cancel pending work")))
        };
        request.Headers.Add("Idempotency-Key", key);
        request.Content.Headers.ContentType = new("application/json");
        return await actor.SendAsync(request);
    }

    private static async Task WaitForOwnedNativeLock(ManagementHostFixture fixture, Task contender)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (contender.IsCompleted)
            {
                await contender;
                Assert.Fail("The contender completed while the original native control locks were retained.");
            }
            await using var command = fixture.Source.CreateCommand("""
                SELECT count(*) FROM pg_stat_activity WHERE datname=current_database()
                    AND wait_event_type='Lock' AND query LIKE @owned
                """);
            command.Parameters.AddWithValue("owned", "%" + fixture.Options.Persistence.Schema + "%");
            if ((long)(await command.ExecuteScalarAsync())! > 0)
            {
                return;
            }
            await Task.Delay(20);
        }
        Assert.Fail("The contender did not reach the owned PostgreSQL lock boundary within ten seconds.");
    }
}
