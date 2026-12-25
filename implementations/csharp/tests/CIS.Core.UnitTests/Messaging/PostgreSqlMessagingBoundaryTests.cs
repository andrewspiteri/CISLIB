using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Operations;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

[TestClass]
[DoNotParallelize]
public sealed class PostgreSqlMessagingBoundaryTests
{
    private readonly PostgreSqlMessagingStore store = new();

    [TestMethod]
    public async Task OriginalClaimsRequireExactProducerReceiverAndHandoffEvidenceBeforeSql()
    {
        await using var fixture = new DispositionUnitFixture();
        fixture.Script(TransactionOutcome.NotCommitted);
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
        MessageProcessingAttempt original = fixture.Failure().Attempt!;
        MessageProcessingKey key = original.Key;
        MessageProcessingAttempt retry = fixture.Failure(ordinal: 2).Attempt!;
        foreach (MessageProcessingAttempt invalid in new[]
        {
            original with { Key = new(key.Application, key.Environment, key.Subscription, Guid.NewGuid()) },
            original with { Purpose = MessageRecordPurpose.Reply },
            original with { DeliveryOrdinal = 2 },
            original with { Generation = 1 },
            original with { HandoffRecordId = Guid.NewGuid() },
            retry with { HandoffRecordId = null },
            retry with { HandoffRecordId = Guid.Empty },
            original with { Provenance = Producer("foreign", "test") },
            original with { Provenance = Producer("producer", "foreign") },
            original with { OperationBinding = Binding(key.Application + "x", key.Environment) },
            original with { OperationBinding = Binding(key.Application, key.Environment + "x") }
        })
        {
            Assert.ThrowsExactly<ArgumentException>(() => store.ClaimProcessingAsync(owner.Context, invalid));
        }
        Assert.IsFalse(owner.Context.IsRollbackOnly);
        Assert.IsNull(owner.Completion);
    }

    [TestMethod]
    public async Task RetryDispositionCannotChangeTheProcessingIdentityOrSkipAnOrdinal()
    {
        await using var fixture = new DispositionUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.NotCommitted);
        await fixture.Coordinator.HandleAsync(fixture.Failure());
        MessageDispositionRequest request = fixture.Store.Disposition!;
        MessageOutgoingRecord row = request.Handoff;
        MessageProcessingKey key = request.Attempt.Key;
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
        foreach (MessageDispositionRequest invalid in new[]
        {
            request with { Disposition = MessageProcessingDisposition.Ready },
            request with { Disposition = MessageProcessingDisposition.Terminal },
            request with { Handoff = row with { ProcessingKey = new(key.Application, key.Environment, "foreign", key.MessageId), TargetSubscription = "foreign" } },
            request with { Handoff = row with { Message = DifferentContent(fixture) } },
            request with { Handoff = row with { OriginalProvenance = Producer("foreign", "test") } },
            request with { Handoff = row with { Generation = 1 } },
            request with { Handoff = row with { DeliveryOrdinal = 3 } }
        })
        {
            var error = Assert.ThrowsExactly<ArgumentException>(() => store.SecureDispositionAsync(owner.Context, invalid));
            Assert.AreEqual("request", error.ParamName);
        }
        Assert.IsFalse(owner.Context.IsRollbackOnly);
    }

    [TestMethod]
    public async Task InconsistentOutgoingRecordsPoisonOnlyTheParticipatingOwner()
    {
        await using var fixture = new DispositionUnitFixture();
        fixture.Script(TransactionOutcome.Committed);
        await fixture.Coordinator.HandleAsync(fixture.Failure());
        MessageOutgoingRecord row = fixture.Store.Disposition!.Handoff;
        var reply = row with
        {
            Purpose = MessageRecordPurpose.Reply,
            ProcessingKey = null,
            Destination = new("events", new(row.Application, row.Environment, Guid.NewGuid()))
        };
        foreach (MessageOutgoingRecord invalid in new[]
        {
            row with { TargetSubscription = "other" },
            row with { Application = row.Application + "x" },
            row with { Environment = row.Environment + "x" },
            row with { ProcessingKey = new(row.Application, row.Environment, row.TargetSubscription!, Guid.NewGuid()) },
            row with { ProcessingKey = null },
            row with { OriginalProvenance = null },
            row with { RejectionId = Guid.NewGuid() },
            row with { Purpose = MessageRecordPurpose.Rejection },
            row with { Purpose = MessageRecordPurpose.Rejection, ProcessingKey = null, TargetSubscription = null },
            reply,
            reply with { RejectionId = Guid.NewGuid() },
            reply with { ProcessingKey = row.ProcessingKey }
        })
        {
            fixture.Script(TransactionOutcome.NotCommitted);
            await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
            var error = await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.StageAsync(owner.Context, invalid));
            Assert.AreEqual("record", error.ParamName);
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.StageAsync(owner.Context, row));
            Assert.IsNull(owner.Completion);
        }
    }

    [TestMethod]
    public async Task RejectionAndQuarantineMustIdentifyTheSameRecipientAndContent()
    {
        await using var fixture = new DispositionUnitFixture();
        fixture.Script(TransactionOutcome.NotCommitted);
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
        MessageProcessingKey key = fixture.Failure().Attempt!.Key;
        var row = new MessageOutgoingRecord(Guid.NewGuid(), key.Application, key.Environment, new("events"),
            fixture.Message, MessageRecordPurpose.Rejection, TargetSubscription: key.Subscription);
        var rejection = new MessageRejection(Guid.NewGuid(), key.Application, key.Environment, key.Subscription,
            fixture.Message, "messaging.denied", row);
        foreach (MessageOutgoingRecord invalid in new[]
        {
            row with { Purpose = MessageRecordPurpose.Application },
            row with { Application = row.Application + "x" },
            row with { Environment = row.Environment + "x" },
            row with { TargetSubscription = "other" },
            row with { Message = DifferentContent(fixture) }
        })
        {
            var error = Assert.ThrowsExactly<ArgumentException>(() =>
                store.RecordRejectionAsync(owner.Context, rejection with
                {
                    Quarantine = invalid
                }));
            Assert.AreEqual("rejection", error.ParamName);
        }
        Assert.IsFalse(owner.Context.IsRollbackOnly);
    }

    private static MessageProvenance Producer(string application, string environment)
        => new("Broker", "fixture", new("rabbit:Broker/fixture", "producer"), "producer", application, environment);

    private static MessageOperationBinding Binding(string application, string environment)
        => new(new OperationIdentity(application, environment, "country:MT", "Lookup", "key"),
            new(application, environment, "country", "MT"));

    private static EncodedMessage DifferentContent(DispositionUnitFixture fixture)
        => MessageWire.Encode(new(fixture.Message.Envelope.MessageId, MessageKind.Event, fixture.Codec.Contract, "producer", "test",
            DateTimeOffset.UnixEpoch, "2"u8.ToArray()));
}
