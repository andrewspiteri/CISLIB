using System.Text.Json;
using CIS.CommonTesting;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

[TestClass]
[DoNotParallelize]
public sealed class MessageOutboxTests
{
    [TestMethod]
    public async Task ExplicitStagingUsesTheOriginalContextAndNeverCompletesOrPublishesForItsCaller()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed);
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
        MessageStageResult result = await fixture.Outbox.SendAsync(owner.Context, "commands", 7);
        Assert.AreEqual(MessageStageDisposition.Staged, result.Disposition);
        Assert.AreSame(owner.Context, fixture.Store.StageContext);
        Assert.AreEqual(LocalTransactionStatus.Active, owner.Status);
        Assert.IsNull(owner.Completion);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.AreEqual(fixture.Store.Staged!.Message.Envelope.MessageId, result.Receipt!.MessageId);
        Assert.AreEqual(fixture.Store.Staged.Message.Digest, result.Receipt.Digest);
        Assert.AreEqual(0, fixture.Store.ReadCalls);
    }

    [TestMethod]
    [DataRow("codec")]
    [DataRow("store")]
    [DataRow("unreadable")]
    [DataRow("receipt")]
    public async Task StagingFaultsPreserveOriginalExceptionsAndPreventApparentlySuccessfulAtomicCommit(string boundary)
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed);
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
        var original = new InvalidOperationException("application.programming_fault");
        if (boundary == "codec")
        {
            fixture.Codec.Fault = original;
        }
        else if (boundary == "store")
        {
            fixture.Store.StageFault = original;
        }
        else if (boundary == "unreadable")
        {
            fixture.Codec.Readable = false;
        }
        else
        {
            fixture.Store.WrongReceipt = true;
        }
        InvalidOperationException observed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => fixture.Outbox.SendAsync(owner.Context, "commands", 7));
        if (boundary is "codec" or "store")
        {
            Assert.AreSame(original, observed);
        }
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
        Assert.AreEqual(0, fixture.Broker.Calls);
    }

    [TestMethod]
    public async Task MemoryAndStorageRefusalsPoisonExplicitStagingAndRejectConvenienceWorkBeforeUnboundedBegin()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed);
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
        using IDisposable allBytes = await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity);
        MessageStageResult refused = await fixture.Outbox.SendAsync(owner.Context, "commands", 7);
        Assert.AreEqual(MessageStageDisposition.Overloaded, refused.Disposition);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        MessageSubmission notAccepted = await fixture.Client.SendAsync("commands", 7);
        Assert.AreEqual(MessageSubmissionOutcome.NotSubmitted, notAccepted.Outcome);
        Assert.IsNull(notAccepted.Receipt);
        Assert.AreEqual(1, fixture.Transactions.CreatedTransactions.Count);
        allBytes.Dispose();
        fixture.Store.StageFault = new MessageStorageCapacityException();
        await using ILocalTransaction quotaOwner = await fixture.Transactions.BeginAsync("Ledger");
        Assert.AreEqual(MessageStageDisposition.Overloaded,
            (await fixture.Outbox.SendAsync(quotaOwner.Context, "commands", 7)).Disposition);
        Assert.IsTrue(quotaOwner.Context.IsRollbackOnly);
        MessageSubmission quota = await fixture.Client.SendAsync("commands", 7);
        Assert.AreEqual(MessageSubmissionOutcome.NotSubmitted, quota.Outcome);
        Assert.AreEqual(TransactionOutcome.NotCommitted, quota.Completion!.Outcome);
        Assert.AreEqual("messaging.storage_capacity", quota.Error!.Code);
    }

    [TestMethod]
    [DataRow(TransactionOutcome.Committed)]
    [DataRow(TransactionOutcome.NotCommitted)]
    [DataRow(TransactionOutcome.Unknown)]
    public async Task ConvenienceSubmissionReturnsActualPersistenceAndStableIdsWithoutInventingBrokerSuccess(TransactionOutcome outcome)
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(outcome);
        MessageSubmission result = await fixture.Client.PublishAsync("events", 42);
        MessageSubmissionOutcome expected = outcome switch
        {
            TransactionOutcome.Committed => MessageSubmissionOutcome.OutboxCommitted,
            TransactionOutcome.NotCommitted => MessageSubmissionOutcome.NotSubmitted,
            _ => MessageSubmissionOutcome.Unknown
        };
        Assert.AreEqual(expected, result.Outcome);
        Assert.AreEqual(outcome, result.Completion!.Outcome);
        Assert.AreEqual(fixture.Store.Staged!.RecordId, result.Receipt!.RecordId);
        Assert.AreEqual(fixture.Store.Staged.Message.Envelope.MessageId, result.Receipt.MessageId);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.AreEqual(outcome == TransactionOutcome.Committed ? 1 : 0, fixture.Wakes);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.Single().DisposeRequested);
    }

    [TestMethod]
    public async Task StopClosesNewStagingAndJoinsTheAcceptedStoreCallWithoutTakingTheCallersTransaction()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed);
        await using ILocalTransaction first = await fixture.Transactions.BeginAsync("Ledger");
        await using ILocalTransaction second = await fixture.Transactions.BeginAsync("Ledger");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Store.StageHold = async () =>
        {
            entered.TrySetResult();
            await release.Task;
        };
        Task<MessageStageResult> accepted = fixture.Outbox.SendAsync(first.Context, "commands", 7);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task stopping = fixture.Outbox.StopAsync();
        try
        {
            Assert.IsFalse(stopping.IsCompleted);
            Assert.AreEqual(MessageStageDisposition.Unavailable,
                (await fixture.Outbox.SendAsync(second.Context, "commands", 8)).Disposition);
            Assert.AreEqual(LocalTransactionStatus.Active, first.Status);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.AreEqual(MessageStageDisposition.Staged, (await accepted).Disposition);
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(LocalTransactionStatus.Active, first.Status);
    }

    [TestMethod]
    public async Task UnselectedTypedRequestsReturnDefinedUnavailableWithoutSubmittingAnything()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed);
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("Ledger");
        var request = new MessageRequest<int>("lookup", 7);
        Assert.AreEqual(MessageStageDisposition.Unavailable,
            (await fixture.Outbox.StageRequestAsync<int, int>(owner.Context, request)).Disposition);
        MessageRequestResult<int> result = await fixture.Client.RequestAsync<int, int>(request);
        Assert.AreEqual(MessageExchangeOutcome.Unavailable, result.Outcome);
        Assert.AreEqual(MessageSubmissionOutcome.NotSubmitted, result.Submission.Outcome);
        Assert.AreEqual(0, fixture.Store.StageCalls);
        Assert.AreEqual(1, fixture.Transactions.CreatedTransactions.Count);
    }
}

// Ordinary bounded unit substitutes. They prove orchestration, never SQL or broker durability.
internal sealed class PublicationUnitFixture : IAsyncDisposable
{
    internal const int ByteCapacity = 1_000_000;
    internal readonly PublicationNumberCodec Codec = new();
    internal readonly PublicationStore Store;
    internal readonly PublicationBroker Broker = new();
    internal readonly ScriptedLocalTransactionFactory Transactions = new(32, 32);
    internal readonly ManualTimeProvider Clock = new(DateTimeOffset.UnixEpoch);
    internal readonly LocalApplicationIdentity Identity = LocalApplicationIdentity.Capture();
    internal readonly MessagingSnapshot Snapshot;
    internal readonly MessagingResourceBudget Resources;
    internal readonly MessageOutbox Outbox;
    internal readonly MessageSubmissionClient Client;
    internal readonly MessageOutboxPublisher Publisher;
    internal int Wakes;

    internal PublicationUnitFixture(bool finite = false, Action<MessagingOptions>? configure = null, PublicationStore? store = null)
    {
        Store = store ?? new PublicationStore();

        var options = new MessagingOptions
        {
            MaximumPayloadBytes = 16,
            MaximumEncodedBufferBytes = ByteCapacity,
            PublisherConcurrency = 2,
            MaximumConcurrentDeliveries = 2,
            MaximumOutstandingRequests = 4
        };
        configure?.Invoke(options);
        if (finite)
        {
            var policy = new MessageDeliveryExpiryPolicy("source", 1, TimeSpan.FromSeconds(5));
            options.DeliveryExpiryBindings = [new(Identity.Application, Identity.Environment, "Messaging", "events", Codec.Contract, policy, "test-1")];
            options.MaintenanceCapabilities = ["messaging.maintain"];
            options.DeliveryExpiryMaintenance = new(TimeSpan.FromSeconds(1), 16, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1));
            Store.SupportsDeliveryExpiry = true;
            Store.DeliveryExpiryBindings = options.DeliveryExpiryBindings;
        }

        Snapshot = new MessagingSnapshot(options, [new MessageRouteDefinition<int>("commands", MessageKind.Command, Codec),
            new MessageRouteDefinition<int>("events", MessageKind.Event, Codec, allowNoSubscribers: false, allowsFiniteDeliveryExpiry: finite)],
            [new("Messaging", "Ledger")]);
        Resources = new(Snapshot.Settings);
        Outbox = new(Snapshot, Store, Resources, Identity, Clock);
        Client = new(Outbox, Transactions, () => Wakes++);
        Publisher = new(Snapshot, Store, Transactions, Broker, Resources, Identity, Clock);
        Store.Body = MessageWire.Encode(new(Guid.NewGuid(), finite ? MessageKind.Event : MessageKind.Command, Codec.Contract,
            Identity.Application, Identity.Environment, DateTimeOffset.UnixEpoch, "7"u8.ToArray()));
        MessageDeliveryExpiry? expiry = Store.DeliveryExpiryBindings.SingleOrDefault() is { } binding
            ? PublicationStore.Expiry(binding) : null;
        Store.Rows = [new MessageReservation(Guid.NewGuid(), Store.Body.Envelope.MessageId, Identity.Application, Identity.Environment,
            new(finite ? "events" : "commands"), MessageRecordPurpose.Application, 1, 0, null, Store.Body.Digest, Store.Body.Length,
            Guid.NewGuid(), 1, expiry?.DeadlineUtc ?? DateTimeOffset.UnixEpoch.AddMinutes(1), DateTimeOffset.UnixEpoch, 1)
            { DeliveryExpiry = expiry }];
    }

    internal void Script(params TransactionOutcome[] outcomes)
    {
        foreach (TransactionOutcome outcome in outcomes)
        {
            Transactions.Enqueue(new(outcome, TransactionEndReason.CommitRequested,
                outcome != TransactionOutcome.NotCommitted, outcome != TransactionOutcome.Committed,
                outcome == TransactionOutcome.NotCommitted));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Outbox.StopAsync();
        await Publisher.DisposeAsync();
        await Resources.DisposeAsync();
    }
}

internal sealed class PublicationNumberCodec : IMessageCodec<int>
{
    internal Exception? Fault;
    internal bool Readable = true;
    public MessageContract Contract { get; } = new("sample.number", 1);
    public byte[] Encode(int value)
    {
        if (Fault is not null)
        {
            throw Fault;
        }
        return JsonSerializer.SerializeToUtf8Bytes(value);
    }
    public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out int value)
    {
        value = JsonSerializer.Deserialize<int>(json.Span);
        return Readable && contract == Contract;
    }
}

internal sealed class PublicationBroker : IMessageDeliveryExpiryPublisher, IMessageTransport
{
    internal Func<MessagePublication, CancellationToken, Task<MessagePublicationResult>>? OnPublish;
    internal MessagePublication? Last;
    internal int Calls;
    public MessageReplyRoute? ReplyEndpoint => null;
    public bool IsReady => true;
    public Task StartAsync(Func<IMessageDelivery, CancellationToken, Task> dispatch, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
    public Task StopConsumersAsync() => Task.CompletedTask;
    public Task StopAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public Task<MessagePublicationResult> PublishAsync(MessagePublication publication, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Calls);
        Last = publication;
        return OnPublish?.Invoke(publication, cancellationToken) ?? Task.FromResult(new MessagePublicationResult(MessagePublicationDisposition.Confirmed));
    }
}

internal class PublicationStore : IMessagingStore, IMessageDeliveryExpiryStore
{
    public Task<bool> AttachReplyAsync(ILocalTransactionContext context, MessageReplyAttachment attachment,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No reply attachment is expected in this publication unit substitute.");

    internal MessageOutgoingRecord? Staged;
    internal ILocalTransactionContext? StageContext;
    internal Exception? StageFault;
    internal Func<Task>? StageHold;
    internal bool WrongReceipt;
    internal int StageCalls;
    internal IReadOnlyList<MessageReservation> Rows = [];
    internal EncodedMessage Body = null!;
    internal bool MissingBody;
    internal bool UpdateResult = true;
    internal int ReadCalls;
    internal MessagePublicationUpdate? LastUpdate;
    internal CancellationToken SettlementToken;
    internal MessagePublicationAdmissionResult? AdmissionResult;
    internal int AdmissionCalls;
    internal Action? BeforeAdmissionReturn;
    internal MessagePublicationBodyDisposition FiniteBodyDisposition = MessagePublicationBodyDisposition.Available;
    internal MessagePublicationAdmissionDisposition AdmissionDisposition = MessagePublicationAdmissionDisposition.Prepared;
    internal MessagePublicationSchedulingDisposition FiniteScheduling = MessagePublicationSchedulingDisposition.Updated;
    internal MessagePublicationOutcomeUpdate? LastFiniteUpdate;
    internal Exception? FiniteSettlementFault;
    internal Func<MessagePublicationOutcomeUpdate, CancellationToken, Task<MessagePublicationOutcomeResult>>? OnFiniteSettlement;
    internal Func<MessageReservationRequest, IReadOnlyList<MessageReservation>>? OnReserve;
    internal Task<IReadOnlyList<MessageReservation>>? PendingReservation;
    internal Func<MessageObservationRequest, CancellationToken, Task<MessageStoreObservation>>? OnObserve;

    public bool SupportsDeliveryExpiry
    {
        get; set;
    }
    public IReadOnlyList<MessageDeliveryExpiryBinding> DeliveryExpiryBindings { get; set; } = [];

    public async Task<MessageStageReceipt> StageAsync(ILocalTransactionContext context, MessageOutgoingRecord record, CancellationToken cancellationToken = default)
    {
        StageCalls++;
        StageContext = context;
        Staged = record;
        if (StageFault is not null)
        {
            throw StageFault;
        }
        if (StageHold is not null)
        {
            await StageHold();
        }
        return new MessageStageReceipt(WrongReceipt ? Guid.NewGuid() : record.RecordId, record.Message.Envelope.MessageId,
            context.DatabaseName, record.Application, record.Environment, record.Message.Digest)
        {
            DeliveryExpiry = DeliveryExpiryBindings.SingleOrDefault(binding => binding.RouteAlias == record.Destination.RouteAlias) is { } binding
                ? Expiry(binding) : null
        };
    }
    public Task<IReadOnlyList<MessageReservation>> ReserveAsync(ILocalTransactionContext context, MessageReservationRequest request, CancellationToken cancellationToken = default)
        => PendingReservation ?? Task.FromResult<IReadOnlyList<MessageReservation>>(
            (OnReserve?.Invoke(request) ?? Rows).Select(row => row with { Owner = request.Owner }).ToArray());
    public Task<EncodedMessage?> ReadReservedMessageAsync(ILocalTransactionContext context, MessageReservation reservation, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref ReadCalls);
        return Task.FromResult(MissingBody ? null : Body);
    }
    public Task<bool> RecordPublicationAsync(ILocalTransactionContext context, MessagePublicationUpdate update, CancellationToken cancellationToken = default)
    {
        LastUpdate = update;
        SettlementToken = cancellationToken;
        return Task.FromResult(UpdateResult);
    }
    public Task<IReadOnlyList<MessageReservation>> ReserveForPublicationAsync(ILocalTransactionContext context,
        MessageReservationRequest request, CancellationToken cancellationToken = default)
    {
        Assert.AreEqual("Messaging", request.StoreAlias);
        return ReserveAsync(context, request, cancellationToken);
    }

    public Task<MessagePublicationBodyRead> ReadReservedPublicationAsync(ILocalTransactionContext context,
        MessageReservation reservation, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref ReadCalls);
        return Task.FromResult(new MessagePublicationBodyRead(FiniteBodyDisposition,
            FiniteBodyDisposition == MessagePublicationBodyDisposition.Available ? Body : null));
    }

    public Task<MessagePublicationAdmissionResult> TryAdmitPublicationAsync(ILocalTransactionContext context,
        MessageReservation reservation, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref AdmissionCalls);
        BeforeAdmissionReturn?.Invoke();
        return Task.FromResult(AdmissionResult ?? new MessagePublicationAdmissionResult(AdmissionDisposition,
            AdmissionDisposition is MessagePublicationAdmissionDisposition.Prepared or MessagePublicationAdmissionDisposition.AlreadyAdmitted
                ? new(reservation, 1, DateTimeOffset.UnixEpoch) : null));
    }

    public Task<MessagePublicationOutcomeResult> RecordPublicationOutcomeAsync(ILocalTransactionContext context,
        MessagePublicationOutcomeUpdate update, CancellationToken cancellationToken = default)
    {
        LastFiniteUpdate = update;
        SettlementToken = cancellationToken;
        return FiniteSettlementFault is { } fault
            ? Task.FromException<MessagePublicationOutcomeResult>(fault)
            : OnFiniteSettlement?.Invoke(update, cancellationToken) ?? Task.FromResult(new MessagePublicationOutcomeResult(FiniteScheduling, MessagePublicationEvidenceDisposition.Recorded));
    }

    internal static MessageDeliveryExpiry Expiry(MessageDeliveryExpiryBinding binding)
    {
        DateTimeOffset deadline = DateTimeOffset.UnixEpoch + binding.Policy.Window;
        return new(binding.Policy.PolicyId, binding.Policy.PolicyVersion, binding.Policy.Fingerprint, binding.ConfigurationRevision,
            binding.Policy.Window, binding.Policy.ExpiryMetadataRetention, DateTimeOffset.UnixEpoch, deadline,
            binding.Policy.ExpiryMetadataRetention is { } retention ? deadline + retention : null)
        {
            Contract = binding.Contract,
            StoreAlias = binding.StoreAlias
        };
    }

    public Task<MessageSubmissionObservation> ReadSubmissionAsync(ILocalTransactionContext context, MessageStageReceipt receipt, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No submission read is expected in this publication unit substitute.");
    public Task<MessageProcessingRecord?> ReadProcessingAsync(ILocalTransactionContext context, MessageProcessingKey key, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No consumer work is expected in this publication unit substitute.");
    public Task<MessageProcessingClaim> ClaimProcessingAsync(ILocalTransactionContext context, MessageProcessingAttempt attempt, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No consumer work is expected in this publication unit substitute.");
    public Task<bool> CompleteProcessingAsync(ILocalTransactionContext context, MessageProcessingCompletion completion, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No consumer work is expected in this publication unit substitute.");
    public Task<MessageDispositionResult> SecureDispositionAsync(ILocalTransactionContext context, MessageDispositionRequest request, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No consumer work is expected in this publication unit substitute.");
    public Task RecordRejectionAsync(ILocalTransactionContext context, MessageRejection rejection, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No consumer work is expected in this publication unit substitute.");
    public Task<MessageRedriveResult> RedriveAsync(ILocalTransactionContext context, MessageRedriveTransition transition, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No administration is expected in this publication unit substitute.");
    public Task<IReadOnlyList<MessageInspectionRecord>> InspectAsync(ILocalTransactionContext context, MessageInspectionRequest request, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No administration is expected in this publication unit substitute.");
    public Task<MessageMaintenanceCounts> MaintainAsync(ILocalTransactionContext context, MessageMaintenanceRequest request, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("No administration is expected in this publication unit substitute.");
    public Task<MessageStoreObservation> ObserveAsync(ILocalTransactionContext context, MessageObservationRequest request, CancellationToken cancellationToken = default)
        => OnObserve?.Invoke(request, cancellationToken) ?? throw new InvalidOperationException("No observation is expected in this publication unit substitute.");
}
