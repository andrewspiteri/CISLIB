using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    /// <summary>Each publishing transaction must establish its own access to the activated owner.</summary>
    /// <example>An expanded v2 store and an adopted v3 store both accept the enforcing login.
    /// A different login holding the exact reservation cannot retrieve its bytes or obtain admission.</example>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task ActivatedOwnerProtectsEachFinitePublicationAndInboxTurn(bool offlineExpiry, bool explicitExpiryVersion)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: offlineExpiry);
        await using MigrationLogin legacy = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin other = await MigrationLogin.CreateAsync(fixture);
        await legacy.RetireAsync();

        var activation = new PostgreSqlMessagingExpiryActivation(Application, Environment, runtime.Name, [legacy.Name]);
        var plan = new PostgreSqlMigrationPlan("messaging-finite-publication",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, activation: activation)]);
        PostgreSqlMigrationResult activated = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(activated.Succeeded, activated.Detail);
        Assert.AreEqual(offlineExpiry ? 3 : 2, await VersionAsync(fixture));

        var store = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            SchemaVersion = explicitExpiryVersion ? PostgreSqlMessagingSchema.DeliveryExpiryVersion : PostgreSqlMessagingSchema.Version,
            EnforceDeliveryExpiry = true,
            DeliveryExpiryBindings = [new(Application, Environment, "Messaging", Route, new("country.updated", 1),
                new("retention", 1, TimeSpan.FromMinutes(2)), "revision-one")]
        });
        MessageStageReceipt receipt = await StageAsync(runtime, store, Application);
        Assert.IsNotNull(receipt.DeliveryExpiry);

        MessageReservation reservation;
        await using (ILocalTransaction reserve = await runtime.Factory.BeginAsync("Messaging"))
        {
            reservation = (await store.ReserveForPublicationAsync(reserve.Context,
                new MessageReservationRequest(Application, Environment, Guid.NewGuid(), Duration: TimeSpan.FromMinutes(1))
                {
                    StoreAlias = "Messaging"
                })).Single();
            Assert.AreEqual(receipt.RecordId, reservation.RecordId);
            Assert.IsNotNull(reservation.DeliveryExpiry);
            Assert.AreEqual(TransactionOutcome.Committed, (await reserve.CommitAsync()).Outcome);
        }

        await using (ILocalTransaction denied = await other.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationBodyRead hidden = await store.ReadReservedPublicationAsync(denied.Context, reservation);
            Assert.AreEqual(MessagePublicationBodyDisposition.ContentUnavailable, hidden.Disposition);
            Assert.IsNull(hidden.Body);
            MessagePublicationAdmissionResult refused = await store.TryAdmitPublicationAsync(denied.Context, reservation);
            Assert.AreEqual(MessagePublicationAdmissionDisposition.ContentUnavailable, refused.Disposition);
            Assert.IsNull(refused.Admission);
        }

        await using (ILocalTransaction read = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationBodyRead body = await store.ReadReservedPublicationAsync(read.Context, reservation);
            Assert.AreEqual(MessagePublicationBodyDisposition.Available, body.Disposition);
            Assert.AreEqual(receipt.Digest, body.Body!.Digest);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await read.RollbackAsync()).Outcome);
        }

        MessagePublicationAdmission admission;
        await using (ILocalTransaction admit = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationAdmissionResult result = await store.TryAdmitPublicationAsync(admit.Context, reservation);
            Assert.AreEqual(MessagePublicationAdmissionDisposition.Prepared, result.Disposition);
            admission = result.Admission!;
            Assert.AreEqual(1L, admission.Sequence);
            Assert.AreEqual(TransactionOutcome.Committed, (await admit.CommitAsync()).Outcome);
        }

        await using (ILocalTransaction settle = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationOutcomeResult result = await store.RecordPublicationOutcomeAsync(settle.Context,
                new(admission, new(MessagePublicationDisposition.Confirmed)));
            Assert.AreEqual(MessagePublicationSchedulingDisposition.Updated, result.Scheduling);
            Assert.AreEqual(MessagePublicationEvidenceDisposition.Recorded, result.Evidence);
            Assert.AreEqual(TransactionOutcome.Committed, (await settle.CommitAsync()).Outcome);
        }

        await using (ILocalTransaction verify = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessageInspectionRecord record = (await store.InspectAsync(verify.Context, new(Application, Environment)))
                .Single(row => row.RecordId == receipt.RecordId);
            Assert.IsTrue(record.DeliveryExpiry!.ConfirmationObserved);
        }

        await AssertInboxTurnAsync(runtime, store);
    }

    /// <summary>The prepared ordinary contract supports both recognized physical layouts without enabling expiry.</summary>
    /// <example>An ordinary consumer claims a new message on an adopted offline v3 store and recognizes redelivery.</example>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreparedOrdinaryOwnerClaimsAndCompletesInboxAcrossLayouts(bool offlineExpiry)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: offlineExpiry);
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        await PreparePhysicalExpiryAsync(fixture, runtime);
        Assert.AreEqual(offlineExpiry ? 3 : 2, await VersionAsync(fixture));

        var store = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            UsePreparedContract = true
        });
        Assert.IsFalse(store.SupportsDeliveryExpiry);
        await AssertInboxTurnAsync(runtime, store);
    }

    /// <summary>Claim and completion share an owner. A fresh transaction sees the durable handled decision.</summary>
    private static async Task AssertInboxTurnAsync(MigrationLogin runtime, PostgreSqlMessagingStore store)
    {
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using (ILocalTransaction owner = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessageProcessingClaim claim = await store.ClaimProcessingAsync(owner.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            Assert.IsTrue(await store.CompleteProcessingAsync(owner.Context,
                new(attempt.Key, claim.Record!.Version, attempt.DeliveryOrdinal)));
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }

        await using ILocalTransaction repeated = await runtime.Factory.BeginAsync("Messaging");
        MessageProcessingClaim duplicate = await store.ClaimProcessingAsync(repeated.Context, attempt);
        Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, duplicate.Disposition);
        Assert.AreEqual(attempt.Message.Digest, duplicate.Record!.Digest);
    }
}
