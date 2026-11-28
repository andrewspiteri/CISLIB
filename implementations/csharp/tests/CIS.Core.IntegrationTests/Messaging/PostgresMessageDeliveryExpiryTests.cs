using System.Data.Common;
using CIS.Messaging;
using CIS.Messaging.Hosting;
using CIS.Messaging.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[DoNotParallelize]
public sealed class PostgresMessageDeliveryExpiryTests
{
    private const string Application = PostgresMessageFixture.Application;
    private const string Environment = PostgresMessageFixture.EnvironmentName;
    private const string Route = "CountryEvents";

    [TestMethod]
    public async Task OriginalCommitAcrossDeadlinePreservesBusinessAndFiniteCleanupReleasesOnlyCommittedBytes()
    {
        EncodedMessage finite = PostgresMessageFixture.Message();
        EncodedMessage legacy = PostgresMessageFixture.Message();
        long capacity = finite.Length + legacy.Length;
        var legacyPolicy = new MessageRetentionPolicy();
        TimeSpan window = TimeSpan.FromMilliseconds(300);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(legacyPolicy, capacity,
            deliveryExpirySchema: true, expiryBindings: [Binding(window)]);

        MessageStageReceipt legacyReceipt = await StageCommittedAsync(fixture, legacy, "LegacyEvents");
        Assert.IsNull(legacyReceipt.DeliveryExpiry);
        MessageStageReceipt finiteReceipt;
        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            finiteReceipt = await fixture.Store.StageAsync(original.Context, PostgresMessageFixture.Outgoing(finite));
            MessageDeliveryExpiry captured = finiteReceipt.DeliveryExpiry!;
            Assert.IsNotNull(captured);
            Assert.AreEqual(window, captured.DeadlineUtc - captured.DatabaseRecordedAtUtc);
            Assert.AreNotEqual(finite.Envelope.CreatedAtUtc, captured.DatabaseRecordedAtUtc);
            Assert.IsNull(captured.MetadataDeadlineUtc);

            await fixture.InsertBusinessAsync(original.Context, finiteReceipt.MessageId);
            await fixture.WaitForDatabaseTimeAsync(captured.DeadlineUtc);
            Assert.AreEqual(0L, await fixture.CountAsync("business_record"));
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }

        var policyRemoved = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion,
            MaximumRetainedEnvelopeBytes = capacity
        });
        Assert.AreEqual(1L, await fixture.CountAsync("business_record"));
        await using (ILocalTransaction reserve = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageReservation selected = (await policyRemoved.ReserveForPublicationAsync(reserve.Context,
                new MessageReservationRequest(Application, Environment, Guid.NewGuid()) { StoreAlias = "Messaging" })).Single();
            Assert.AreEqual(legacyReceipt.RecordId, selected.RecordId);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await reserve.RollbackAsync()).Outcome);
        }

        MessageDeliveryExpiryInspection beforeCleanup = (await ReadAsync(fixture, policyRemoved, finiteReceipt)).DeliveryExpiry!;
        Assert.IsTrue(beforeCleanup.DeadlineElapsed);
        Assert.IsTrue(beforeCleanup.PayloadCleanupDue);
        Assert.AreEqual(0L, beforeCleanup.AdmissionSequence);

        await using (ILocalTransaction rollback = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageExpiryMaintenanceCounts candidate = (await policyRemoved.MaintainAsync(rollback.Context,
                new(Application, Environment, legacyPolicy))).DeliveryExpiry!;
            Assert.AreEqual(1, candidate.AffectedRecords);
            Assert.AreEqual(1, candidate.PayloadsCleared);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await rollback.RollbackAsync()).Outcome);
        }
        Assert.AreEqual(capacity, await RetainedBytesAsync(fixture));
        Assert.IsTrue((await ReadAsync(fixture, policyRemoved, finiteReceipt)).DeliveryExpiry!.HasPayload);

        MessageMaintenanceCounts committedCleanup = await MaintainCommittedAsync(fixture, policyRemoved);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 0), committedCleanup.DeliveryExpiry);
        Assert.AreEqual((long)legacy.Length, await RetainedBytesAsync(fixture));
        MessageInspectionRecord record = await ReadAsync(fixture, policyRemoved, finiteReceipt);
        Assert.AreEqual("outbox.expired", record.State);
        Assert.IsFalse(record.DeliveryExpiry!.HasPayload);
        Assert.IsNotNull(record.DeliveryExpiry.PayloadRemovedAtUtc);
        Assert.AreEqual(beforeCleanup.DeadlineUtc, record.DeliveryExpiry.DeadlineUtc);
        Assert.IsNull((await ReadAsync(fixture, policyRemoved, legacyReceipt)).DeliveryExpiry);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(0, 0, 0, 0), (await MaintainCommittedAsync(fixture, policyRemoved)).DeliveryExpiry);
        Assert.AreEqual((long)legacy.Length, await RetainedBytesAsync(fixture));
        await using ILocalTransaction observation = await fixture.Factory.BeginAsync("Messaging");
        MessageExpiryBacklogObservation backlog = (await policyRemoved.ObserveAsync(observation.Context,
            new(Application, Environment))).DeliveryExpiry!;
        Assert.AreEqual(0, backlog.Payload.DueCount);
        Assert.IsNotNull(backlog.LastSuccessfulMaintenanceAtUtc);
    }

    [TestMethod]
    public async Task LegacyPortsCannotExposeFiniteBodiesAndRepeatedUnknownAdmissionDoesNotAllocateAnotherAttempt()
    {
        TimeSpan window = TimeSpan.FromSeconds(5);
        TimeSpan metadata = TimeSpan.FromMilliseconds(300);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(window, metadata)]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        Assert.AreEqual(receipt.DeliveryExpiry!.DeadlineUtc + metadata, receipt.DeliveryExpiry.MetadataDeadlineUtc);

        await using (ILocalTransaction legacy = await fixture.Factory.BeginAsync("Messaging"))
        {
            Assert.IsEmpty(await fixture.Store.ReserveAsync(legacy.Context, new(Application, Environment, Guid.NewGuid())));
        }
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        Assert.AreEqual(receipt.RecordId, reservation.RecordId);
        Assert.AreEqual(receipt.DeliveryExpiry, reservation.DeliveryExpiry);
        Assert.IsTrue(reservation.ExpiresAtUtc <= receipt.DeliveryExpiry.DeadlineUtc);

        await using (ILocalTransaction read = await fixture.Factory.BeginAsync("Messaging"))
        {
            Assert.IsNull(await fixture.Store.ReadReservedMessageAsync(read.Context, reservation));
            MessagePublicationBodyRead body = await fixture.Store.ReadReservedPublicationAsync(read.Context, reservation);
            Assert.AreEqual(MessagePublicationBodyDisposition.Available, body.Disposition);
            Assert.AreEqual(reservation.Digest, body.Body!.Digest);
            Assert.IsFalse(await fixture.Store.RecordPublicationAsync(read.Context,
                new(reservation, new(MessagePublicationDisposition.Confirmed))));
        }

        MessagePublicationAdmission attempt;
        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationAdmissionResult staged = await fixture.Store.TryAdmitPublicationAsync(original.Context, reservation);
            Assert.AreEqual(MessagePublicationAdmissionDisposition.Prepared, staged.Disposition);
            attempt = staged.Admission!;
            int before = fixture.Boundary.ConfirmedNativeCommits;
            fixture.Boundary.FailAfterNextCommit();
            Assert.AreEqual(TransactionOutcome.Unknown, (await original.CommitAsync()).Outcome);
            Assert.AreEqual(before + 1, fixture.Boundary.ConfirmedNativeCommits, "Only the acknowledgement was simulated as lost.");
        }

        await using (ILocalTransaction repeat = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationAdmissionResult duplicate = await fixture.Store.TryAdmitPublicationAsync(repeat.Context, reservation);
            Assert.AreEqual(MessagePublicationAdmissionDisposition.AlreadyAdmitted, duplicate.Disposition);
            Assert.AreEqual(attempt, duplicate.Admission);
        }
        Assert.AreEqual(1L, (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.AdmissionSequence);

        await fixture.WaitForDatabaseTimeAsync(receipt.DeliveryExpiry.MetadataDeadlineUtc!.Value);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 1), (await MaintainCommittedAsync(fixture, fixture.Store)).DeliveryExpiry);
        await using ILocalTransaction late = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationOutcomeResult result = await fixture.Store.RecordPublicationOutcomeAsync(late.Context,
            new(attempt, new(MessagePublicationDisposition.Confirmed)));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.RecordUnavailable, result.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.EvidenceUnavailable, result.Evidence);
        Assert.AreEqual(MessageSubmissionObservation.NotFound, await fixture.Store.ReadSubmissionAsync(late.Context, receipt));
        Assert.AreEqual(0L, await fixture.CountAsync("outbox"));
    }

    [TestMethod]
    public async Task AdmissionWaitsOnNativeRowLockAndSamplesTimeOnlyAfterThatWait()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(3))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);

        await using ILocalTransaction blocker = await fixture.Factory.BeginAsync("Messaging");
        await blocker.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT record_id FROM {fixture.Table("outbox")} WHERE record_id=@id FOR UPDATE";
            DbParameter id = command.CreateParameter();
            id.ParameterName = "id";
            id.Value = receipt.RecordId;
            command.Parameters.Add(id);
            Assert.AreEqual(receipt.RecordId, (Guid)(await command.ExecuteScalarAsync(token))!);
        });

        await using ILocalTransaction contender = await fixture.Factory.BeginAsync("Messaging");
        int backend = await fixture.BackendAsync(contender.Context);
        Task<MessagePublicationAdmissionResult> pending = fixture.Store.TryAdmitPublicationAsync(contender.Context, reservation);
        try
        {
            await fixture.WaitForLockAsync(backend);
            Assert.IsFalse(pending.IsCompleted);
            await fixture.WaitForDatabaseTimeAsync(receipt.DeliveryExpiry!.DeadlineUtc);
        }
        finally
        {
            await blocker.RollbackAsync();
        }

        MessagePublicationAdmissionResult refused = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(MessagePublicationAdmissionDisposition.Expired, refused.Disposition);
        Assert.IsNull(refused.Admission);
        Assert.AreEqual(TransactionOutcome.Committed, (await contender.CommitAsync()).Outcome);
        Assert.AreEqual(0L, (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.AdmissionSequence);
    }

    [TestMethod]
    public async Task DisplacedAndLateEvidenceCannotChangeSchedulingOrRenewTheOriginalCutoff()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(5))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation original = await ReserveCommittedAsync(fixture, TimeSpan.FromMilliseconds(700));
        MessagePublicationAdmission first = await AdmitCommittedAsync(fixture, original);
        await fixture.WaitForDatabaseTimeAsync(original.ExpiresAtUtc);

        MessageReservation takeover = await ReserveCommittedAsync(fixture);
        Assert.AreEqual(original.RecordId, takeover.RecordId);
        Assert.AreEqual(original.Digest, takeover.Digest);
        Assert.AreEqual(original.DeliveryExpiry!.DeadlineUtc, takeover.DeliveryExpiry!.DeadlineUtc);
        MessagePublicationAdmission second = await AdmitCommittedAsync(fixture, takeover);
        Assert.AreEqual(first.Sequence + 1, second.Sequence);

        MessagePublicationOutcomeResult rejected = await RecordCommittedAsync(fixture, second,
            new(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Transient));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Updated, rejected.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.Recorded, rejected.Evidence);

        MessagePublicationOutcomeResult confirmed = await RecordCommittedAsync(fixture, first, new(MessagePublicationDisposition.Confirmed));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.StaleFence, confirmed.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.SummaryOnly, confirmed.Evidence);
        await using (ILocalTransaction noRetry = await fixture.Factory.BeginAsync("Messaging"))
        {
            Assert.IsEmpty(await fixture.Store.ReserveForPublicationAsync(noRetry.Context,
                new MessageReservationRequest(Application, Environment, Guid.NewGuid()) { StoreAlias = "Messaging" }));
        }

        await fixture.WaitForDatabaseTimeAsync(receipt.DeliveryExpiry!.DeadlineUtc);
        MessageMaintenanceCounts cleanup = await MaintainCommittedAsync(fixture, fixture.Store);
        Assert.AreEqual(1, cleanup.DeliveryExpiry!.PayloadsCleared);
        MessageDeliveryExpiryInspection retained = (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!;
        Assert.IsTrue(retained.ConfirmationObserved);
        Assert.IsTrue(retained.UncertaintyOrIncompleteObserved, "Takeover displaced an admitted attempt before its outcome was known.");
        Assert.AreEqual(MessagePublicationDisposition.Rejected, retained.LastPublication);
        Assert.IsFalse(retained.HasPayload);
        Assert.AreEqual(receipt.DeliveryExpiry.DeadlineUtc, retained.DeadlineUtc);
    }

    [TestMethod]
    public async Task MigrationKeepsLegacyIdentityPayloadAndTimestampAndFencesV2Store()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation before = (await fixture.ReserveCommittedAsync()).Single();
        Assert.IsNull(before.DeliveryExpiry);

        await using (ILocalTransaction migration = await fixture.Factory.BeginAsync("Messaging"))
        {
            await PostgreSqlMessagingSchema.MigrateDeliveryExpiryAsync(migration.Context, fixture.Schema);
            Assert.AreEqual(TransactionOutcome.Committed, (await migration.CommitAsync()).Outcome);
        }

        await using (ILocalTransaction oldWorker = await fixture.Factory.BeginAsync("Messaging"))
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.Store.ReadReservedMessageAsync(oldWorker.Context, before));
        }

        var upgraded = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion,
            DeliveryExpiryBindings = [Binding(TimeSpan.FromSeconds(1))]
        });
        await using ILocalTransaction read = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationBodyRead retained = await upgraded.ReadReservedPublicationAsync(read.Context, before);
        Assert.AreEqual(MessagePublicationBodyDisposition.Available, retained.Disposition);
        Assert.AreEqual(before.Digest, retained.Body!.Digest);
        Assert.AreEqual(MessageSubmissionObservation.Found, await upgraded.ReadSubmissionAsync(read.Context, receipt));
        Assert.IsNull((await upgraded.InspectAsync(read.Context, new(Application, Environment))).Single().DeliveryExpiry);

        await using NpgsqlConnection native = await fixture.Source.OpenConnectionAsync();
        await using var timestamp = new NpgsqlCommand($"SELECT created_at FROM {fixture.Table("outbox")} WHERE record_id=@id", native);
        timestamp.Parameters.AddWithValue("id", receipt.RecordId);
        Assert.AreEqual(before.CreatedAtUtc.UtcDateTime, (DateTime)(await timestamp.ExecuteScalarAsync())!);
    }

    [TestMethod]
    public async Task FiniteAndLegacyMaintenanceShareOnePhysicalBatchBound()
    {
        var legacyPolicy = new MessageRetentionPolicy(publishedPayloadRetention: TimeSpan.FromMilliseconds(1));
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(legacyPolicy, deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromTicks(10))]);
        await StageCommittedAsync(fixture, PostgresMessageFixture.Message(), "LegacyEvents");
        await fixture.PublishConfirmedAsync((await fixture.ReserveCommittedAsync()).Single());
        await using (ILocalTransaction rows = await fixture.Factory.BeginAsync("Messaging"))
        {
            for (int index = 0; index < 257; index++)
            {
                MessageStageReceipt receipt = await fixture.Store.StageAsync(rows.Context,
                    PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message(value: index)));
                Assert.IsNotNull(receipt.DeliveryExpiry);
            }
            Assert.AreEqual(TransactionOutcome.Committed, (await rows.CommitAsync()).Outcome);
        }

        MessageMaintenanceCounts first = await MaintainCommittedAsync(fixture, fixture.Store);
        MessageMaintenanceCounts second = await MaintainCommittedAsync(fixture, fixture.Store);
        Assert.AreEqual(256, first.PayloadsCleared + first.DeliveryExpiry!.AffectedRecords);
        Assert.AreEqual(2, second.PayloadsCleared + second.DeliveryExpiry!.AffectedRecords);
        Assert.AreEqual(1, first.PayloadsCleared + second.PayloadsCleared);
        Assert.AreEqual(257, first.DeliveryExpiry.PayloadsCleared + second.DeliveryExpiry.PayloadsCleared);
        Assert.AreEqual(258L, await fixture.CountAsync("outbox"), "Only payloads are removed under the two indefinite metadata choices.");
    }

    [TestMethod]
    public async Task StandaloneMaintenanceAuthorizesAndCleansTheSelectedStoreWithoutBrokerServices()
    {
        const string storeAlias = "ExpiryStore";
        LocalApplicationIdentity identity = LocalApplicationIdentity.Capture();
        var codec = new DispositionIntegrationCodec();
        var binding = new MessageDeliveryExpiryBinding(identity.Application, identity.Environment, storeAlias, Route,
            codec.Contract, new("event-window", 1, TimeSpan.FromTicks(10)), "fixture-deployment");
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [binding]);

        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageStageReceipt staged = await fixture.Store.StageAsync(original.Context, new(Guid.NewGuid(),
                identity.Application, identity.Environment, new(Route), PostgresMessageFixture.Message()));
            Assert.IsNotNull(staged.DeliveryExpiry);
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }

        var authority = new DispositionIntegrationAuthority();
        var services = new ServiceCollection();
        services.ConfigureCisMessaging(new MessagingOptions
        {
            StoreAlias = storeAlias,
            DeliveryExpiryBindings = [binding],
            DeliveryExpiryMaintenance = new(TimeSpan.FromSeconds(1), 1, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)),
            MaintenanceCapabilities = ["fixture.maintain"]
        });
        services.AddCisMessageRoute(new MessageRouteDefinition<int>(Route, MessageKind.Event, codec,
            allowNoSubscribers: true, allowsFiniteDeliveryExpiry: true));
        services.AddCisMessageStore(new(storeAlias, "Messaging"));
        services.AddSingleton<IMessagingStore>(fixture.Store);
        services.AddSingleton<ILocalTransactionFactory>(fixture.Factory);
        services.AddSingleton<ICallerContextAccessor>(authority);
        services.AddSingleton<ICapabilityAuthorizer>(authority);
        services.AddSingleton<ISecurityAuditSink>(authority);
        services.AddCisMessagingExpiryAdministration();
        Assert.IsFalse(services.Any(descriptor => descriptor.ServiceType == typeof(IMessageTransport)
            || descriptor.ServiceType == typeof(IMessagePublisher)));

        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IMessageAdministration administration = scope.ServiceProvider.GetRequiredService<IMessageAdministration>();
        MessageAdminMaintenanceResult result = await administration.MaintainAsync();
        Assert.AreEqual(MessageAdministrationDisposition.Executed, result.Disposition);
        Assert.AreEqual(TransactionOutcome.Committed, result.Completion!.Outcome);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 0), result.ConfirmedCounts!.DeliveryExpiry);
        Assert.AreEqual(new CapabilityTarget(identity.Application, identity.Environment, "messaging.store", storeAlias),
            authority.LastAudit!.Target);
        CollectionAssert.AreEqual(new[] { "fixture.maintain" }, authority.LastAudit.Capabilities.ToArray());
        Assert.AreEqual(SecurityOperationOutcome.Completed, authority.LastAudit.Outcome);
    }

    private static MessageDeliveryExpiryBinding Binding(TimeSpan window, TimeSpan? metadata = null)
        => new(Application, Environment, "Messaging", Route, new("country.updated", 1), new("country-window", 1, window, metadata), "deployment-v1");

    private static async Task<MessageStageReceipt> StageCommittedAsync(PostgresMessageFixture fixture, EncodedMessage message, string route = Route)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageStageReceipt receipt = await fixture.Store.StageAsync(owner.Context, PostgresMessageFixture.Outgoing(message, route));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return receipt;
    }

    private static async Task<MessageReservation> ReserveCommittedAsync(PostgresMessageFixture fixture, TimeSpan? lease = null)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageReservation receipt = (await fixture.Store.ReserveForPublicationAsync(owner.Context,
            new MessageReservationRequest(Application, Environment, Guid.NewGuid(), Duration: lease) { StoreAlias = "Messaging" })).Single();
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return receipt;
    }

    private static async Task<MessagePublicationAdmission> AdmitCommittedAsync(PostgresMessageFixture fixture, MessageReservation reservation)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationAdmissionResult result = await fixture.Store.TryAdmitPublicationAsync(owner.Context, reservation);
        Assert.AreEqual(MessagePublicationAdmissionDisposition.Prepared, result.Disposition);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return result.Admission!;
    }

    private static async Task<MessagePublicationOutcomeResult> RecordCommittedAsync(PostgresMessageFixture fixture,
        MessagePublicationAdmission admission, MessagePublicationResult nativeEvidence)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationOutcomeResult result = await fixture.Store.RecordPublicationOutcomeAsync(owner.Context, new(admission, nativeEvidence));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return result;
    }

    private static async Task<MessageInspectionRecord> ReadAsync(PostgresMessageFixture fixture, PostgreSqlMessagingStore store,
        MessageStageReceipt receipt)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        Assert.AreEqual(MessageSubmissionObservation.Found, await store.ReadSubmissionAsync(owner.Context, receipt));
        IReadOnlyList<MessageInspectionRecord> rows = await store.InspectAsync(owner.Context, new(Application, Environment));
        return rows.Single(row => row.RecordId == receipt.RecordId);
    }

    private static async Task<MessageMaintenanceCounts> MaintainCommittedAsync(PostgresMessageFixture fixture, PostgreSqlMessagingStore store)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageMaintenanceCounts counts = await store.MaintainAsync(owner.Context, new(Application, Environment, fixture.Policy));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return counts;
    }

    private static async Task<long> RetainedBytesAsync(PostgresMessageFixture fixture)
    {
        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"SELECT retained_bytes FROM {fixture.Table("storage_budget")} WHERE application=@app AND environment=@env",
            connection);
        command.Parameters.AddWithValue("app", Application);
        command.Parameters.AddWithValue("env", Environment);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
