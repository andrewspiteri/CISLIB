using System.Data;
using System.Data.Common;
using CIS.Audit;
using CIS.Management;
using CIS.Management.Service.Metadata;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Security;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NativeOriginalAdmissionUsesRealAuditAndOutboxAcrossCommitAcknowledgementLossOrRequiredAuditRefusal(bool refuseAudit)
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        string[] tasks = [(await AddTask(fixture, setup)).TaskId, (await AddTask(fixture, setup)).TaskId];
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract,
            "{\"Value\":\"original fault boundary\"}");
        var producer = new ManagementSchedulerActor("application", ManagementHostFixture.Issuer, "workload-b",
            Application: "managed-b", Environment: "Development");
        var input = new SchedulerEventAdmissionInput(fixture.ApplicationB, setup.TriggerId, occurrence, producer);
        ManagementSchedulerCatalogState before = await AdmissionLimitCatalog(setup, selected);
        string[] originalRows = await AdmissionLimitRetainedBytes(fixture);
        string[] originalOutgoing = await AdmissionFaultOutgoing(fixture);
        long originalMessageCharge = await AdmissionFaultMessageCharge(fixture);

        // Native HTTP grant behavior is covered by the sibling cases. This participant-level
        // composition uses the same real SQL store, Audit writer and Messaging outbox owners.
        using var boundary = new NativeCommitBoundarySource(fixture.Source);
        var services = new ServiceCollection();
        services.AddCisAdoNetDatabase("management", _ => boundary, new()
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        ILocalTransactionFactory factory = provider.GetRequiredService<ILocalTransactionFactory>();
        var store = new PostgreSqlManagementStore(factory, fixture.Options.Persistence);
        LocalApplicationIdentity local = LocalApplicationIdentity.Capture();
        ManagementDeliveryOptions delivery = fixture.Options.Delivery!;
        MessagingSnapshot snapshot = delivery.CreateMessagingSnapshot(schedulerSelected: true);
        await using var resources = new MessagingResourceBudget(snapshot.Settings);
        AuditOptions ordinaryAudit = delivery.CreateAuditOptions();
        await using var capture = new AuditCaptureEngine(local, ordinaryAudit.Limits, TimeProvider.System, resources);
        var messages = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Options.MessagingSchema,
            MaximumRetainedEnvelopeBytes = delivery.MaximumRetainedEnvelopeBytes
        });
        var outbox = new MessageOutbox(snapshot, messages, resources, local);
        AuditOptions writerAudit = refuseAudit ? new(ManagementDeliveryOptions.AuditRoute, new(256)) : ordinaryAudit;
        await using var writer = new AuditWriter(writerAudit, local, outbox, new MessageSubmissionClient(outbox, factory));
        writer.BeginAccepting();
        int stageCalls = 0;
        var staged = new List<MessageStageReceipt>();
        try
        {
            await using ILocalTransaction owner = await factory.BeginAsync("management");
            Task<SchedulerAdmissionEffect> Admit()
                => store.AdmitSchedulerEventAsync(owner.Context, input, selected,
                    (capsules, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        bool exact = capsules.Count == tasks.Length && capsules.All(capsule =>
                            capsule.ApplicationId == fixture.ApplicationA && tasks.Contains(capsule.TaskId, StringComparer.Ordinal)
                            && capsule.Trigger.ApplicationId == fixture.ApplicationB && capsule.Trigger.TriggerId == setup.TriggerId
                            && capsule.EventId == occurrence.EventId && capsule.ExecutionIdentity.Subject == "workload-a");
                        return Task.FromResult(exact);
                    }, async (capsules, token) =>
                    {
                        stageCalls++;
                        Assert.HasCount(2, capsules);
                        IAuditCapture records = new AuditCapture(capture, null);
                        CapturedAuditRecord record = records.CaptureLocalSystem(ManagementSchedulerAudit.EventDefinition,
                            new(fixture.ApplicationB, setup.TriggerId, "trigger", "event", "Native participant admission",
                                "management.scheduler.event_accepted", null, null, null),
                            new(AuditOutcome.Succeeded, target: new(local.Application, local.Environment,
                                SchedulerAuthority.TriggerResource, SchedulerAuthority.Resource(fixture.ApplicationB, setup.TriggerId)),
                                domainEventId: occurrence.EventId), token);
                        AuditStageResult audit = await writer.StageAsync(owner.Context, record, token);
                        if (refuseAudit)
                        {
                            Assert.IsTrue(record.OriginalBytes.Length > 256);
                            Assert.AreEqual(AuditStageDisposition.Unavailable, audit.Disposition);
                            Assert.AreEqual("audit.record_too_large", audit.Error?.Code);
                            Assert.IsTrue(owner.Context.IsRollbackOnly);
                            throw new InvalidOperationException("The required native Audit writer refused the complete record.");
                        }
                        Assert.AreEqual(AuditStageDisposition.Staged, audit.Disposition);
                        Assert.IsNotNull(audit.Receipt);
                        staged.Add(audit.Receipt);
                        MessageStageResult work = await outbox.PublishAsync(owner.Context, ManagementSchedulerWorkNotifications.RouteAlias,
                            new ManagementSchedulerWorkNotification(), cancellationToken: token);
                        Assert.AreEqual(MessageStageDisposition.Staged, work.Disposition);
                        Assert.IsNotNull(work.Receipt);
                        staged.Add(work.Receipt);
                        return await AdmissionFaultStagedBytes(owner.Context, fixture, local, staged, token);
                    }, CancellationToken.None);

            if (refuseAudit)
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                {
                    _ = await Admit();
                });
                Assert.IsTrue(owner.Context.IsRollbackOnly);
                TransactionCompletion rolledBack = await owner.CommitAsync();
                Assert.AreEqual(TransactionOutcome.NotCommitted, rolledBack.Outcome);
                Assert.IsEmpty(rolledBack.CleanupErrors);
                Assert.AreEqual(0, boundary.ConfirmedNativeCommits);
                Assert.IsGreaterThan(0, boundary.RollbackInvocations);
                CollectionAssert.AreEqual(originalRows, await AdmissionLimitRetainedBytes(fixture));
                CollectionAssert.AreEqual(originalOutgoing, await AdmissionFaultOutgoing(fixture));
                Assert.AreEqual(originalMessageCharge, await AdmissionFaultMessageCharge(fixture));
                Assert.AreEqual(before.UsedBytes, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
                Assert.AreEqual(0L, await Rows(fixture, "scheduler_event"));
                Assert.AreEqual(0L, await Rows(fixture, "scheduler_run"));
                Assert.AreEqual(0L, await Rows(fixture, "scheduler_run_capsule"));
            }
            else
            {
                SchedulerAdmissionEffect prepared = await Admit();
                Assert.IsNotNull(prepared.Receipt);
                Assert.IsNull(prepared.RejectionCode);
                Assert.HasCount(2, staged);
                // Arm only after both real outgoing rows and Scheduler effects were staged.
                boundary.FailAfterNextCommit();
                TransactionCompletion uncertain = await owner.CommitAsync();
                Assert.AreEqual(TransactionOutcome.Unknown, uncertain.Outcome);
                Assert.AreEqual(1, boundary.CommitInvocations);
                Assert.AreEqual(1, boundary.ConfirmedNativeCommits);
                Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
                Assert.AreEqual(2L, await Rows(fixture, "scheduler_run"));
                Assert.AreEqual(2L, await Rows(fixture, "scheduler_run_capsule"));
                Assert.AreEqual(originalOutgoing.Length + 2L, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
                string[] committed = await AdmissionLimitRetainedBytes(fixture);
                string[] outgoing = await AdmissionFaultOutgoing(fixture);
                long messageCharge = await AdmissionFaultMessageCharge(fixture);
                long used = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
                Assert.IsGreaterThan(before.UsedBytes, used);

                // The separately hosted native root recovers persisted facts without our fault factory.
                ManagementSchedulerEventReceipt found = await ReadReceipt(fixture.Client("operator-a", 1), fixture, setup, occurrence.EventId);
                CollectionAssert.AreEqual(prepared.Receipt.RunIds!.ToArray(), found.RunIds!.ToArray());
                Assert.AreEqual(prepared.Receipt.AcceptedAtUtc, found.AcceptedAtUtc);
                using (HttpResponseMessage replay = await Submit(fixture.Client("workload-b", 1), fixture, setup, occurrence))
                {
                    Assert.AreEqual("replayed", (await Receipt(replay)).Disposition);
                }
                CollectionAssert.AreEqual(committed, await AdmissionLimitRetainedBytes(fixture));
                CollectionAssert.AreEqual(outgoing, await AdmissionFaultOutgoing(fixture));
                Assert.AreEqual(messageCharge, await AdmissionFaultMessageCharge(fixture));
                Assert.AreEqual(used, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
                Assert.AreEqual(1, boundary.ConfirmedNativeCommits);
            }
            Assert.AreEqual(1, stageCalls);
        }
        finally
        {
            await outbox.StopAsync();
        }
    }

    private static async Task<long> AdmissionFaultStagedBytes(ILocalTransactionContext context, ManagementHostFixture fixture,
        LocalApplicationIdentity local, IReadOnlyList<MessageStageReceipt> receipts, CancellationToken token)
    {
        long bytes = 0;
        foreach (MessageStageReceipt receipt in receipts)
        {
            bytes = checked(bytes + await context.UseAdoNetAsync(async (connection, transaction, next) =>
            {
                await using DbCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"SELECT octet_length(envelope) FROM \"{fixture.Options.MessagingSchema}\".outbox WHERE record_id=@id AND application=@application AND environment=@environment";
                foreach ((string name, DbType type, object value) in new (string, DbType, object)[]
                    { ("id", DbType.Guid, receipt.RecordId), ("application", DbType.String, local.Application), ("environment", DbType.String, local.Environment) })
                {
                    DbParameter parameter = command.CreateParameter();
                    parameter.ParameterName = name;
                    parameter.DbType = type;
                    parameter.Value = value;
                    command.Parameters.Add(parameter);
                }
                int length = (int)(await command.ExecuteScalarAsync(next)
                    ?? throw new InvalidOperationException("The actual staged outgoing row is missing."));
                Assert.IsGreaterThan(0, length);
                return (long)length;
            }, token));
        }
        return bytes;
    }

    private static async Task<string[]> AdmissionFaultOutgoing(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand(
            $"SELECT record_id::text,encode(envelope,'hex') FROM \"{fixture.Options.MessagingSchema}\".outbox ORDER BY record_id");
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        var records = new List<string>();
        while (await reader.ReadAsync())
        {
            records.Add(reader.GetString(0) + "/" + reader.GetString(1));
        }
        return records.ToArray();
    }

    private static Task<long> AdmissionFaultMessageCharge(ManagementHostFixture fixture)
        => AdmissionLimitScalar(fixture,
            $"SELECT coalesce(sum(retained_bytes),0)::bigint FROM \"{fixture.Options.MessagingSchema}\".storage_budget");
}
