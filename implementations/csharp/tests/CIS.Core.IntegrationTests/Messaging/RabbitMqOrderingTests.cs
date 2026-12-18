using System.Collections.Concurrent;
using System.Text.Json;
using CIS.Messaging;
using CIS.Messaging.RabbitMQ;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Exercises the native handoff and acknowledgement lifetime against a real, isolated TLS queue.</summary>
[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("RabbitMq")]
[DoNotParallelize]
public sealed class RabbitMqOrderingTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>Ten and eleven share a key. Other keys must fill the second worker in arrival order.</summary>
    [TestMethod]
    public async Task BusyGroupCannotClaimTwoWorkersOrBlockOtherReadyGroups()
    {
        var states = new ConcurrentQueue<int>();
        var indexed = Signal();
        var second = Signal();
        var releaseFirst = Signal();
        var releaseSecond = Signal();
        var third = Signal();
        var fourth = Signal();
        var done = Signal();
        await using var fixture = await RabbitMqMessageFixture.CreateAsync(orderBy: envelope =>
        {
            int value = Read(envelope);
            if (value == 40)
            {
                indexed.TrySetResult();
            }
            return value < 20 ? "A" : value == 20 ? "a" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
        fixture.Options.OrderedSubscriptions.Clear();
        await fixture.Transport.StartAsync(async (delivery, token) =>
        {
            int value = await EnterAsync(delivery);
            states.Enqueue(value);
            Assert.IsNotNull(await delivery.GetNativeEvidenceAsync(token));
            if (value == 10)
            {
                await releaseFirst.Task.WaitAsync(token);
            }
            if (value == 20)
            {
                second.TrySetResult();
                await releaseSecond.Task.WaitAsync(token);
            }

            await delivery.AcknowledgeAsync(token);
            if (value == 30)
            {
                third.TrySetResult();
            }
            if (value == 40)
            {
                fourth.TrySetResult();
            }
            if (value == 11)
            {
                done.TrySetResult();
            }
        });

        try
        {
            foreach (int value in new[] { 10, 11, 20, 30, 40 })
            {
                await PublishAsync(fixture, value);
            }
            await Task.WhenAll(indexed.Task, second.Task).WaitAsync(Limit);
            CollectionAssert.AreEqual(new[] { 10, 20 }, states.ToArray());

            releaseSecond.SetResult();
            await Task.WhenAll(third.Task, fourth.Task).WaitAsync(Limit);
            CollectionAssert.AreEqual(new[] { 10, 20, 30, 40 }, states.ToArray());
            releaseFirst.SetResult();
            await done.Task.WaitAsync(Limit);
            CollectionAssert.AreEqual(new[] { 10, 20, 30, 40, 11 }, states.ToArray());
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
        }
    }

    /// <summary>Normal drain joins the running handler. It leaves any queued successor on the broker.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StopOrRequeueCannotAdvanceTheBufferedSuccessor(bool requeue)
    {
        var release = Signal();
        var entered = Signal();
        var queued = Signal();
        var settled = Signal();
        int applied = 0;
        await using var fixture = await RabbitMqMessageFixture.CreateAsync(orderBy: envelope =>
        {
            if (Read(envelope) == 2)
            {
                queued.TrySetResult();
            }
            return "owner";
        });

        await fixture.Transport.StartAsync(async (delivery, token) =>
        {
            var ordered = Assert.IsInstanceOfType<IOrderedMessageDelivery>(delivery);
            Assert.IsTrue(MessageWire.TryDecode(delivery.Body, out var message, out _));
            if (!await ordered.EnterTurnAsync(message!.Envelope))
            {
                return;
            }

            Interlocked.Increment(ref applied);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            if (requeue)
            {
                await delivery.RequeueAsync(token);
            }
            else
            {
                await delivery.AcknowledgeAsync(token);
            }
            settled.TrySetResult();
        });
        try
        {
            await PublishAsync(fixture, 1);
            await entered.Task.WaitAsync(Limit);
            await PublishAsync(fixture, 2);
            await queued.Task.WaitAsync(Limit);
            if (!requeue)
            {
                Task stop = fixture.Transport.StopConsumersAsync();
                Assert.IsFalse(stop.IsCompleted);
                Assert.IsFalse(fixture.Transport.IsReady);
            }
            release.TrySetResult();
            await settled.Task.WaitAsync(Limit);
            if (requeue)
            {
                Assert.AreEqual("messaging.ordered.requeued", fixture.Transport.FailureCode);
            }
            await fixture.Transport.StopConsumersAsync().WaitAsync(Limit);
            Assert.AreEqual(1, Volatile.Read(ref applied));

            await using var connection = await fixture.ConnectAsync();
            await using var channel = await connection.CreateChannelAsync();
            await RabbitMqMessageFixture.UntilAsync(async () =>
                await channel.MessageCountAsync(fixture.Queue) == (requeue ? 2U : 1U), Limit);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static int Read(MessageEnvelope envelope) => JsonSerializer.Deserialize<int>(envelope.CopyPayload());

    private static async Task<int> EnterAsync(IMessageDelivery delivery)
    {
        var ordered = Assert.IsInstanceOfType<IOrderedMessageDelivery>(delivery);
        Assert.IsTrue(MessageWire.TryDecode(delivery.Body, out var message, out _));
        Assert.IsTrue(await ordered.EnterTurnAsync(message!.Envelope));
        Assert.IsTrue(delivery.Body.IsEmpty);
        return Read(message.Envelope);
    }

    private static async Task PublishAsync(RabbitMqMessageFixture fixture, int value)
    {
        var result = await fixture.Transport.PublishAsync(fixture.Publication(fixture.Message(value)));
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, result.Disposition);
    }
}
