using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

/// <summary>Exercises the optional native handoff at the boundary between admitted decoding and authenticated processing.</summary>
[TestClass]
[DoNotParallelize]
public sealed class OrderedMessageDispatchTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>A parked group holds its budgets but opens no database transaction. The native body can be reused after handoff.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HandoffWaitsForBothBudgetsAndKeepsTheOriginalEventUntilCommitted(bool saturateBytes)
    {
        await using var fixture = new DispatchUnitFixture();
        await using var peer = new MessagingResourceBudget(fixture.Snapshot.Settings);
        using var held = saturateBytes ? await peer.AcquireAsync(DispatchUnitFixture.ByteCapacity) : await peer.AcquireDeliveryAsync();
        fixture.Transactions.Enqueue();
        var message = fixture.Message();
        byte[] buffer = message.CopyBytes();
        using var body = new ObservedMessageMemory(buffer);
        var native = fixture.Delivery(body.Memory);
        var delivery = new OrderedDelivery(native);
        Task<MessageDispatchResult> dispatch = fixture.Dispatcher.DispatchAsync(delivery);
        try
        {
            Assert.IsFalse(delivery.Entered.Task.IsCompleted);
            Assert.AreEqual(0, body.SpanReads);
            held.Dispose();
            var owned = await delivery.Entered.Task.WaitAsync(Timeout);
            Array.Clear(buffer);
            Assert.AreEqual(message.Envelope.MessageId, owned.MessageId);
            CollectionAssert.AreEqual(message.Envelope.CopyPayload(), owned.CopyPayload());
            Assert.IsFalse(peer.TryAcquireDelivery(out _));
            Assert.IsFalse(peer.TryAcquireBytes(DispatchUnitFixture.ByteCapacity, out _));
            Assert.IsFalse(dispatch.IsCompleted);
            Assert.AreEqual(0, fixture.Scopes.Count);
            Assert.AreEqual(0, fixture.Transactions.CreatedTransactions.Count);
            Assert.AreEqual(0, native.Acknowledgements);
            native.OnAcknowledge = () => Assert.AreEqual(TransactionOutcome.Committed,
                fixture.Transactions.CreatedTransactions.Single().Completion!.Outcome);
        }
        finally
        {
            delivery.Ready.TrySetResult(true);
        }

        Assert.AreEqual(MessageDispatchOutcome.Handled, (await dispatch.WaitAsync(Timeout)).Outcome);
        Assert.AreEqual(1, fixture.HandlerCalls);
        Assert.AreEqual(1, native.Acknowledgements);
    }

    /// <summary>Stopping waits for an assigned native turn and never treats an unstarted turn as handled or requeued.</summary>
    [TestMethod]
    public async Task ClosedTurnDrainsWithoutCallerContextOrAcknowledgement()
    {
        await using var fixture = new DispatchUnitFixture();
        var native = fixture.Delivery(fixture.Message().CopyBytes());
        var delivery = new OrderedDelivery(native);
        var context = new ObservedContext();
        var original = SynchronizationContext.Current;
        Task<MessageDispatchResult> dispatch;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            dispatch = fixture.Dispatcher.DispatchAsync(delivery);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }

        Task stop;
        try
        {
            await delivery.Entered.Task.WaitAsync(Timeout);
            stop = fixture.Dispatcher.StopAsync();
            Assert.IsFalse(stop.IsCompleted);
        }
        finally
        {
            delivery.Ready.TrySetResult(false);
        }

        MessageDispatchResult result = await dispatch.WaitAsync(Timeout);
        await stop.WaitAsync(Timeout);
        Assert.AreEqual(0, context.Posts, "A waiting subscriber cannot require the caller's synchronization context to drain.");
        Assert.AreEqual(MessageDispatchOutcome.Cancelled, result.Outcome);
        Assert.AreEqual("messaging.stopping", result.SafeCode);
        Assert.IsNull(result.Completion);
        Assert.AreEqual(0, fixture.Scopes.Count);
        Assert.AreEqual(0, fixture.Store.Claims);
        Assert.AreEqual(0, fixture.HandlerCalls);
        Assert.AreEqual(0, native.Acknowledgements);
        Assert.AreEqual(0, native.Requeues);
        Assert.AreEqual(0, fixture.Dispositions.Calls);
    }

    /// <summary>A lost connection before the turn starts is a native failure and cannot consume a delivery attempt.</summary>
    [TestMethod]
    public async Task FailedTurnReleasesAdmissionWithoutCreatingBusinessResponsibility()
    {
        await using var fixture = new DispatchUnitFixture();
        var native = fixture.Delivery(fixture.Message().CopyBytes());
        var delivery = new OrderedDelivery(native);
        var lost = new IOException("Controlled connection generation loss.");
        delivery.Ready.SetException(lost);
        var observed = await Assert.ThrowsExactlyAsync<IOException>(() => fixture.Dispatcher.DispatchAsync(delivery));
        Assert.AreSame(lost, observed);
        Assert.AreEqual(0, native.Acknowledgements);
        Assert.AreEqual(0, fixture.Store.Claims);
        Assert.AreEqual(0, fixture.Dispositions.Calls);

        fixture.Transactions.Enqueue();
        var next = fixture.Delivery(fixture.Message().CopyBytes());
        Assert.AreEqual(MessageDispatchOutcome.Handled, (await fixture.Dispatcher.DispatchAsync(next).WaitAsync(Timeout)).Outcome);
        Assert.AreEqual(1, next.Acknowledgements);
    }

    /// <summary>Malformed wire data takes the normal quarantine path without acquiring an ordering key.</summary>
    [TestMethod]
    public async Task MalformedEnvelopeNeverReachesTheOrderingHook()
    {
        await using var fixture = new DispatchUnitFixture();
        var native = fixture.Delivery("{"u8.ToArray());
        var delivery = new OrderedDelivery(native);
        delivery.Ready.SetResult(true);
        var result = await fixture.Dispatcher.DispatchAsync(delivery);
        Assert.AreEqual(MessageDispatchOutcome.Terminal, result.Outcome);
        Assert.AreEqual("messaging.envelope_invalid", result.SafeCode);
        Assert.IsFalse(delivery.Entered.Task.IsCompleted);
        Assert.AreEqual(0, fixture.Store.Claims);
        Assert.AreEqual(0, native.Acknowledgements);
    }

    private sealed class OrderedDelivery(DispatchDelivery native) : IOrderedMessageDelivery
    {
        internal TaskCompletionSource<MessageEnvelope> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ReadOnlyMemory<byte> Body => native.Body;
        public string SubscriptionAlias => native.SubscriptionAlias;
        public MessageDeliveryMetadata Metadata => native.Metadata;

        public ValueTask<bool> EnterTurnAsync(MessageEnvelope envelope)
        {
            Entered.SetResult(envelope);
            return new(Ready.Task);
        }

        public ValueTask<MessageNativeEvidence?> GetNativeEvidenceAsync(CancellationToken cancellationToken) =>
            native.GetNativeEvidenceAsync(cancellationToken);
        public Task AcknowledgeAsync(CancellationToken cancellationToken) => native.AcknowledgeAsync(cancellationToken);
        public Task RequeueAsync(CancellationToken cancellationToken) => native.RequeueAsync(cancellationToken);
        public Task<bool> QuarantineMalformedAsync(string safeCode, CancellationToken cancellationToken) =>
            native.QuarantineMalformedAsync(safeCode, cancellationToken);
        public void RequestConsumerStop(string safeCode) => native.RequestConsumerStop(safeCode);
        public ValueTask DisposeAsync() => native.DisposeAsync();
    }

    private sealed class ObservedContext : SynchronizationContext
    {
        private int posts;
        internal int Posts => Volatile.Read(ref posts);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref posts);
            base.Post(d, state);
        }
    }
}
