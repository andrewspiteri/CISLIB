using System.Data.Common;
using CIS.CommonTesting;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Tests.IntegrationTests.Messaging;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    private sealed partial class NativeWorkerProbe
    {
        internal ILocalTransactionFactory? BusinessTransactions;
        internal Func<ILocalTransactionContext, JobExecutionContext, Task>? StageBusinessOutcome;
        internal TransactionCompletion? BusinessCompletion;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task NativeCommittedOutcomeSharesTheGuardedOriginalTransactionAndSurvivesAckLossProducerDrainAndLateDelivery(bool loseAcknowledgement)
    {
        await using WorkerSetup worker = await PrepareNativeWorker(holdCallback: !loseAcknowledgement, holdCleanup: true);
        ManagementHostFixture fixture = worker.Fixture;
        ManagementSchedulerRunCapsule capsule = worker.Capsules.Single();
        string schema = fixture.Options.Persistence.Schema + "_out";
        bool installed = false;
        var boundary = new NativeCommitBoundarySource(fixture.Source);
        var services = new ServiceCollection();
        services.AddCisAdoNetDatabase("management", _ => boundary,
            new()
            {
                SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
            });
        await using ServiceProvider originalOwners = services.BuildServiceProvider();
        worker.Probe.BusinessTransactions = originalOwners.GetRequiredService<ILocalTransactionFactory>();
        var prepared = WorkerSignal();
        var allowCommit = WorkerSignal();
        Task<ScheduledJobResult>? dispatch = null;
        Task? drain = null;
        try
        {
            await using (ILocalTransaction install = await fixture.Transactions.BeginAsync("management"))
            {
                await PostgreSqlMessagingSchema.InstallAsync(install.Context, schema);
                Assert.AreEqual(TransactionOutcome.Committed, (await install.CommitAsync()).Outcome);
                installed = true;
            }
            await HistoryStoreSql(fixture,
                $"ALTER TABLE {AdmissionLimitTable(fixture, "native_worker_effect")} ADD COLUMN native_xid xid8 NOT NULL DEFAULT pg_current_xact_id()");
            var codec = new ManagementSchedulerOutcomeIntentCodec();
            IManagementSchedulerWorkerClient client = worker.Clients.Services.GetRequiredService<IManagementSchedulerWorkerClient>();
            var handler = new ManagementSchedulerOutcomeMessageHandler(client, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName);
            await using RabbitMqMessageFixture broker = await RabbitMqMessageFixture.CreateAsync(withRequests: false,
                transformSnapshot: initial => new(new MessagingOptions(),
                    [new MessageRouteDefinition<ManagementSchedulerOutcomeIntent>("events", MessageKind.Event, codec)],
                    [new("Messaging", "management")],
                    [new MessageSubscriptionDefinition<ManagementSchedulerOutcomeIntent>("A", "management", "events", codec,
                        _ => handler, (_, value, _, _) => ValueTask.FromResult(new CIS.Security.CapabilityTarget(EnvironmentOptions.ApplicationName,
                            EnvironmentOptions.EnvironmentName, SchedulerAuthority.RunResource,
                            SchedulerAuthority.Resource(value.ApplicationId, value.RunId))), [SchedulerAuthority.WorkerLateReport])]),
                configureSecurity: security => SchedulerDeliveryPolicy(security, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    SchedulerAuthority.WorkerLateReport, SchedulerAuthority.RunResource,
                    SchedulerAuthority.Resource(capsule.ApplicationId, capsule.RunId)));
            var store = new PostgreSqlMessagingStore(new()
            {
                Schema = schema
            });
            await using var resources = new MessagingResourceBudget(broker.Snapshot.Settings);
            var outbox = new MessageOutbox(broker.Snapshot, store, resources, broker.Local);
            await using var publisher = new MessageOutboxPublisher(broker.Snapshot, store, fixture.Transactions,
                broker.Transport, resources, broker.Local);
            await using var dispatcher = new MessageDispatcher(broker.Services, broker.Snapshot, store, fixture.Transactions,
                resources, broker.Local, new MessageDeliveryDispositionCoordinator(broker.Snapshot, store, fixture.Transactions, broker.Local));
            var delivery = new SchedulerDispatchCapture(dispatcher);
            await broker.Transport.StartAsync(delivery.ReceiveAsync);
            MessageStageReceipt? staged = null;
            AdmittedJobRun admitted = worker.Source.CreateRun(capsule, NativeWorkerJob);
            ManagementSchedulerJobAttemptEntry entry = worker.Source.GetAttempt(admitted);
            worker.Probe.StageBusinessOutcome = async (original, execution) =>
            {
                Assert.AreSame(admitted, execution.AdmittedRun);
                MessageStageResult result = await entry.StageOutcomeAsync(execution, original, outbox, "events", "succeeded");
                Assert.AreEqual(MessageStageDisposition.Staged, result.Disposition);
                staged = result.Receipt;
                prepared.TrySetResult();
                await allowCommit.Task;
            };
            try
            {
                dispatch = new ScheduledJobDispatcher(worker.Jobs).DispatchAsync(admitted);
                var progress = new ManagementSchedulerProgress("7", "10", "Actual admitted callback is held at its finite boundary");
                if (!loseAcknowledgement)
                {
                    await worker.Probe.CallbackStarted.Task.WaitAsync(NativeWorkerDeadline);
                    await worker.Client.EnteredConfirmed.Task.WaitAsync(NativeWorkerDeadline);
                    using var reported = await SchedulerAdminRequest(fixture.Client(NativeWorkerSubject), HttpMethod.Put,
                        "applications/" + capsule.ApplicationId + "/scheduler/runs/" + capsule.RunId + "/attempts/" + entry.AttemptId + "/report",
                        new ManagementSchedulerAttemptReport(1, "20", Timestamp(), "progress", Progress: progress));
                    await HistoryDecode<ManagementReportReceipt>(reported);
                    Assert.AreEqual(progress, (await NativeWorkerDetail(worker, capsule)).Attempts.Single().Progress);
                    worker.Probe.CallbackRelease.TrySetResult();
                }
                await prepared.Task.WaitAsync(NativeWorkerDeadline);
                Assert.AreEqual(0L, await Rows(fixture, "native_worker_effect"));
                Assert.AreEqual(0L, await DeliveryBusinessOperations(fixture));
                Assert.AreEqual(0L, await DeliveryCount(fixture, schema, "outbox"));
                Assert.AreEqual(0, (await publisher.PumpAsync()).Attempted);
                if (loseAcknowledgement)
                {
                    boundary.FailAfterNextCommit();
                }
                allowCommit.TrySetResult();
                await worker.Probe.CleanupStarted.Task.WaitAsync(NativeWorkerDeadline);
                Assert.AreEqual(loseAcknowledgement ? TransactionOutcome.Unknown : TransactionOutcome.Committed, worker.Probe.BusinessCompletion!.Outcome);
                Assert.AreEqual(1, boundary.ConfirmedNativeCommits, "The controlled lost acknowledgement follows a real provider commit.");
                Assert.AreEqual(1L, await Rows(fixture, "native_worker_effect"));
                Assert.AreEqual(1L, await DeliveryBusinessOperations(fixture));
                Assert.AreEqual(1L, await DeliveryCount(fixture, schema, "outbox"));
                Assert.IsNotNull(staged);
                Assert.IsFalse(dispatch.IsCompleted, "Committed business work does not prove actual callback/scope cleanup.");
                await AssertDeliveryOriginalTransaction(fixture, schema, capsule.RunId);
                Assert.AreEqual("running", (await NativeWorkerDetail(worker, capsule)).Run.State,
                    "The producer did not synchronously replace durable outgoing responsibility with a Management success call.");

                worker.Gate.Set(new(ManagedWorkAdmissionState.ContinuingOnly, false, 2));
                drain = worker.Jobs.DisposeAsync().AsTask();
                Assert.IsFalse(drain.IsCompleted);
                worker.Probe.CleanupRelease.TrySetResult();
                ScheduledJobResult result = await dispatch.WaitAsync(NativeWorkerDeadline);
                await drain.WaitAsync(NativeWorkerDeadline);
                Assert.AreEqual(loseAcknowledgement ? TransactionOutcome.Unknown : TransactionOutcome.Committed, result.Completion!.Outcome);
                ManagementSchedulerRunDetail beforeDelivery = await NativeWorkerDetail(worker, capsule);
                Assert.AreEqual(loseAcknowledgement ? "outcomeUnknown" : "succeeded", beforeDelivery.Run.State);
                Assert.AreEqual(loseAcknowledgement ? "4" : "20", beforeDelivery.Attempts.Single().Sequence);
                Assert.IsTrue(beforeDelivery.Attempts.Single().CallbackSettled);
                Assert.IsTrue(beforeDelivery.Attempts.Single().CleanupSucceeded);

                using (var closed = await fixture.Client(NativeWorkerSubject).DeleteAsync("registrations/" + entry.RegistrationId))
                {
                    Assert.IsTrue(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
                }
                // New producer work is closed, while its committed native outgoing owner
                // remains usable. The separate Management receiver has its own native authority.
                MessagePumpResult published = await publisher.PumpAsync();
                Assert.AreEqual(1, published.Confirmed);
                Assert.AreEqual(MessageDispatchOutcome.Handled, (await delivery.NextAsync()).Outcome);
                ManagementSchedulerRunDetail settled = await NativeWorkerDetail(worker, capsule);
                Assert.AreEqual("succeeded", settled.Run.State);
                ManagementSchedulerAttempt retained = settled.Attempts.Single();
                Assert.AreEqual(entry.AttemptId, retained.AttemptId);
                Assert.AreEqual(entry.RegistrationId, retained.RegistrationId);
                Assert.AreEqual(entry.AdmissionCommand!.Build, retained.Build);
                Assert.AreEqual(loseAcknowledgement ? "4" : "20", retained.Sequence,
                    "Late original facts preserve the already accepted newer progress/cleanup sequence.");
                Assert.AreEqual("committed", retained.BusinessCompletion);
                Assert.IsTrue(retained.CallbackSettled);
                Assert.IsTrue(retained.CleanupSucceeded);
                if (!loseAcknowledgement)
                {
                    Assert.AreEqual(progress, retained.Progress);
                }
                Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
                    $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{capsule.RunId}'::uuid"));
                Assert.AreEqual(1, worker.Probe.Calls);
                Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
                Assert.AreEqual(1L, await Rows(fixture, "native_worker_effect"));
                Assert.AreEqual(1L, await DeliveryCount(fixture, schema, "processing"));
                Assert.AreEqual(0, (await publisher.PumpAsync()).Attempted);
            }
            finally
            {
                allowCommit.TrySetResult();
                worker.Probe.CallbackRelease.TrySetResult();
                worker.Probe.CleanupRelease.TrySetResult();
                if (dispatch is not null)
                {
                    await dispatch.WaitAsync(NativeWorkerDeadline);
                }
                if (drain is not null)
                {
                    await drain.WaitAsync(NativeWorkerDeadline);
                }
                await outbox.StopAsync();
            }
        }
        finally
        {
            if (installed)
            {
                await HistoryStoreSql(fixture, $"DROP SCHEMA \"{schema}\" CASCADE");
            }
        }
    }

    private static Task<long> DeliveryCount(ManagementHostFixture fixture, string schema, string table)
        => AdmissionLimitScalar(fixture, $"SELECT count(*) FROM \"{schema}\".\"{table}\"");

    private static Task<long> DeliveryBusinessOperations(ManagementHostFixture fixture)
        => AdmissionLimitScalar(fixture, $"SELECT count(*) FROM \"{fixture.Options.OperationsSchema}\".operation_journal WHERE operation_name='NativeWorkerDebit'");

    private static async Task AssertDeliveryOriginalTransaction(ManagementHostFixture fixture, string schema, string runId)
    {
        await using DbConnection connection = await fixture.Source.OpenConnectionAsync();
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT journal.claim_xid=business.native_xid AND business.native_xid=outgoing.staged_xid
            FROM "{fixture.Options.OperationsSchema}".operation_journal journal
            CROSS JOIN {AdmissionLimitTable(fixture, "native_worker_effect")} business
            CROSS JOIN "{schema}".outbox outgoing
            WHERE journal.operation_name='NativeWorkerDebit' AND journal.idempotency_key='{runId}'
                AND business.run_id='{runId}'::uuid AND outgoing.staged_xid=journal.claim_xid
            """;
        Assert.AreEqual(true, await command.ExecuteScalarAsync(), "Guarded business, RM03 and committed outcome intent share the original native transaction.");
    }
}
