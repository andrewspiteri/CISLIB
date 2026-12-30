using System.Reflection;
using CIS.Messaging;
using CIS.Messaging.RabbitMQ;
using CIS.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RabbitMQ.Client;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class RabbitMqOrderingBoundaryTests
{
    /// <summary>Receiver names are logical aliases and must name an explicitly permitted recipient.</summary>
    [TestMethod]
    [DataRow("", "posting", "bounded ASCII resource alias")]
    [DataRow(".events", "posting", "start with an ASCII letter or digit")]
    [DataRow("events", "_posting", "start with an ASCII letter or digit")]
    [DataRow("events", "posting/finance", "bounded ASCII resource alias")]
    [DataRow("events", "", "bounded ASCII resource alias")]
    [DataRow("events", MessagingSystemSubscriptions.Replies, "reply callback")]
    public void ExternalReceiverRejectsInvalidLogicalAliases(string route, string receiver, string diagnostic)
    {
        var failed = Assert.ThrowsExactly<ArgumentException>(() =>
            new RabbitMqExternalReceiver(route, "balances", "Testing", receiver, 1));
        Assert.Contains(diagnostic, failed.Message);
    }

    /// <summary>Registration remains passive. Changing the option cannot retarget the captured receiver.</summary>
    [TestMethod]
    public void ExternalReceiverIsExplicitBoundedAndImmutable()
    {
        var options = Options();
        Assert.IsNull(options.Capture().ExternalReceiver);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RabbitMqExternalReceiver("events", "balances", "Testing", "posting", 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RabbitMqExternalReceiver("events", "balances", "Testing", "posting", 257));
        Assert.ThrowsExactly<ArgumentException>(() => new RabbitMqExternalReceiver("events", "balances", "Testing", new string('a', 65), 1));
        options.ExternalReceiver = new("events", "balances", "Testing", "posting", 256);
        var denied = Assert.ThrowsExactly<ArgumentException>(() => options.Capture());
        Assert.Contains("endpoint namespace", denied.Message);
        options.EndpointNamespaces = [.. options.EndpointNamespaces, new("balances", "Other", "foreign")];
        Assert.ThrowsExactly<ArgumentException>(() => options.Capture());

        options.EndpointNamespaces = [.. options.EndpointNamespaces, new("balances", "Testing", "receiver")];
        RabbitMqSettings settings = options.Capture();
        options.ExternalReceiver = null;
        var receiver = settings.ExternalReceiver;
        Assert.IsNotNull(receiver);
        Assert.AreEqual("events", receiver.RouteAlias);
        Assert.AreEqual("balances", receiver.Application);
        Assert.AreEqual("Testing", receiver.Environment);
        Assert.AreEqual("posting", receiver.SubscriptionAlias);
        Assert.AreEqual(256, receiver.Prefetch);
        Assert.AreEqual(receiver, receiver with
        {
        });
    }

    /// <summary>Two dotted alias splits must not silently observe another receiver's physical queue.</summary>
    [TestMethod]
    [DataRow("a", "b.c", "a.b")]
    [DataRow("a.b", "c", "a")]
    [DataRow("a", "b.0", "a.b")]
    [DataRow("a.b.c", "d", "a.b")]
    public void ExternalReceiverRejectsAmbiguousQueueNames(string selected, string subscription, string other)
    {
        var options = DottedOptions(selected, subscription, other);
        var failed = Assert.ThrowsExactly<ArgumentException>(() => options.Capture());
        Assert.Contains("ambiguous", failed.Message);

        options.ExternalReceiver = null;
        var settings = options.Capture();
        Assert.IsNull(settings.ExternalReceiver);
    }

    /// <summary>A dotted prefix without a valid second subscription remains safe for this selection.</summary>
    [TestMethod]
    [DataRow("a", "b.c", "a.B")]
    [DataRow("a", "b.c", "a.b.c")]
    [DataRow("a", "b.", "a.b")]
    [DataRow("a", "b._suffix", "a.b")]
    [DataRow("a", "b.MessagingReplies", "a.b")]
    [DataRow("a", "bb.c", "a.b")]
    [DataRow("ab.c", "d", "a")]
    public void ExternalReceiverAllowsUnambiguousDottedNames(string selected, string subscription, string other)
    {
        var options = DottedOptions(selected, subscription, other);
        Assert.AreSame(options.ExternalReceiver, options.Capture().ExternalReceiver);
    }

    /// <summary>The longest alternate subscription is valid at 64 characters and invalid at 65.</summary>
    [TestMethod]
    public void ExternalReceiverChecksTheWholeAlternateSubscriptionLength()
    {
        var ambiguous = DottedOptions("a.b", new string('c', 62), "a");
        Assert.ThrowsExactly<ArgumentException>(() => ambiguous.Capture());

        var distinct = DottedOptions("a.b", new string('c', 63), "a");
        Assert.AreSame(distinct.ExternalReceiver, distinct.Capture().ExternalReceiver);
    }

    private static RabbitMqOptions DottedOptions(string selected, string subscription, string other)
    {
        var options = Options();
        options.EndpointNamespaces = [.. options.EndpointNamespaces,
            new("balances", "Testing", selected), new("balances", "Other", other)];
        options.ExternalReceiver = new("events", "balances", "Testing", subscription, 1);
        return options;
    }

    /// <summary>Fail before broker I/O when another local subscription or route could share this observation.</summary>
    [TestMethod]
    [DataRow("single")]
    [DataRow("two-routes")]
    [DataRow("wrong-route")]
    [DataRow("other-application")]
    [DataRow("other-environment")]
    [DataRow("no-expiry")]
    [DataRow("optional")]
    public async Task ExternalReceiverRequiresOneMatchingMandatoryFiniteSource(string profile)
    {
        var options = ExternalOptions(1, profile == "wrong-route" ? "Events" : "events");
        var snapshot = QueueProbe.Snapshot(1, profile, publisherOnly: profile != "single");
        snapshot.Validate();
        await using var services = CreateProvider("account", null, snapshot, broker: options);
        var failed = Assert.ThrowsExactly<ArgumentException>(() => services.GetRequiredService<RabbitMqTransport>());
        Assert.Contains("External receiver capacity", failed.Message);
    }

    /// <summary>Setup must reject an ambiguous local subscription before loading a trust root or contacting a broker.</summary>
    [TestMethod]
    public async Task ExternalReceiverSetupRejectsAmbiguousPublisherBeforeBrokerAccess()
    {
        var options = ExternalOptions(1);
        // A non-certificate sends any accidental continuation down a local failure path, before I/O.
        options.TrustedRootCertificatePem = "-----BEGIN CERTIFICATE-----\n-----END CERTIFICATE-----";
        var snapshot = QueueProbe.Snapshot(1, "single");
        snapshot.Validate();

        var failed = await Assert.ThrowsExactlyAsync<ArgumentException>(() => RabbitMqTopology.InstallAsync(options, snapshot));
        Assert.Contains("External receiver capacity", failed.Message);
    }

    /// <summary>Startup awaits the passive check without retaining the caller context, even with active checks disabled.</summary>
    [TestMethod]
    public async Task ExternalReceiverStartupSurfacesTheOriginalPassiveFailure()
    {
        var options = ExternalOptions(1);
        options.ValidateTopologyEquivalence = false;
        var settings = options.Capture();
        var snapshot = QueueProbe.Snapshot(1, "no-subscriber");
        using var caller = new CancellationTokenSource();
        var failure = new IOException("missing receiver queue");
        var response = new TaskCompletionSource<QueueDeclareOk>(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = Client.Create<IChannel>((method, args) =>
        {
            Assert.AreEqual(nameof(IChannel.QueueDeclarePassiveAsync), method);
            Assert.AreEqual("cis.messaging.sub.receiver.posting", args[0]);
            Assert.AreEqual(caller.Token, args[1]);
            return response.Task;
        });

        var validate = typeof(RabbitMqTopology).GetMethod("ValidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var context = new TrackingContext();
        Task pending = context.Run(() =>
            (Task)validate.Invoke(null, [channel, settings, snapshot, settings.EndpointNamespaces[0], caller.Token])!);
        Assert.IsFalse(pending.IsCompleted);
        response.SetException(failure);
        var actual = await Assert.ThrowsExactlyAsync<IOException>(() => pending.WaitAsync(Limit));
        Assert.AreSame(failure, actual);
        Assert.AreEqual(0, context.Posts);
    }

    /// <summary>A publisher-only root may address the same logical owner as a separately hosted receiver.</summary>
    [TestMethod]
    public async Task ExternalReceiverKeepsTheLastQueueSlotForTheSameLogicalOwner()
    {
        var options = Options();
        var local = LocalApplicationIdentity.Capture();
        options.ExternalReceiver = new("events", local.Application, local.Environment, "posting", 1);
        await using var probe = new QueueProbe(64, 1, "no-subscriber", options, "cis.messaging.sub.fixture.posting");
        probe.Depth = 63;
        Assert.AreEqual(0, await probe.ReadAsync());
        probe.Depth = 62;
        Assert.AreEqual(1, await probe.ReadAsync());
        probe.Depth = 0;
        Assert.AreEqual(32, await probe.ReadAsync());
        Assert.AreEqual(1, probe.Created);
        Assert.AreEqual(3, probe.Reads);
    }

    /// <summary>Only the configured external queue supplies headroom. It shares the existing finite margin.</summary>
    [TestMethod]
    [DataRow(8, 48L, 8)]
    [DataRow(8, 56L, 0)]
    [DataRow(8, 4294967295L, 0)]
    [DataRow(256, 47L, 1)]
    public async Task ExternalReceiverUsesTheExactNamespaceAndPrefetch(int prefetch, long depth, int expected)
    {
        await using var probe = ExternalProbe(prefetch);
        probe.Depth = (uint)depth;
        Assert.AreEqual(expected, await probe.ReadAsync());
        Assert.AreEqual(1, probe.Reads);
        await probe.Transport.StopAsync().WaitAsync(Limit);
        Assert.AreEqual(0, await probe.ReadAsync());
        Assert.AreEqual(1, probe.Reads);
        Assert.AreEqual(1, probe.Disposed);
    }

    /// <summary>Depth failure withholds finite credit. A fresh channel observation restores it after recovery.</summary>
    [TestMethod]
    public async Task ExternalReceiverDoesNotConvertFailureOrCancellationToCredit()
    {
        await using var probe = ExternalProbe(1);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => probe.ReadAsync(cancelled.Token));
        Assert.AreEqual(0, probe.Created);
        probe.Read = _ => throw new IOException("lost probe");
        Assert.AreEqual(0, await probe.ReadAsync());
        probe.ChannelOpen = false;
        probe.Read = null;
        probe.Depth = 60;
        Assert.AreEqual(3, await probe.ReadAsync());
        Assert.AreEqual(2, probe.Created);
        Assert.AreEqual(1, probe.Disposed);

        using var interrupt = new CancellationTokenSource();
        probe.Read = token =>
        {
            interrupt.Cancel();
            return Task.FromCanceled<uint>(token);
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => probe.ReadAsync(interrupt.Token));
        Assert.IsTrue(probe.Transport.IsReady);
    }

    /// <summary>Shutdown cancels an outstanding sample and joins it before disposing its channel and connection.</summary>
    [TestMethod]
    public async Task ExternalReceiverStopWaitsForAnInFlightSample()
    {
        await using var probe = ExternalProbe(1);
        var entered = Signal();
        var cancelled = Signal();
        var release = Signal();
        probe.Read = async token =>
        {
            using var registration = token.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await release.Task.WaitAsync(Limit);
            token.ThrowIfCancellationRequested();
            return 0;
        };
        Task<int> sampling = probe.ReadAsync();
        await entered.Task.WaitAsync(Limit);
        Task stop = probe.Transport.StopAsync();
        try
        {
            await cancelled.Task.WaitAsync(Limit);
            Assert.IsFalse(stop.IsCompleted);
            Assert.AreEqual(0, probe.Disposed);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.AreEqual(0, await sampling.WaitAsync(Limit));
        await stop.WaitAsync(Limit);
        Assert.AreEqual(1, probe.Disposed);
        Assert.AreEqual(1, probe.ConnectionsClosed);
    }

    private static RabbitMqOptions ExternalOptions(int prefetch, string route = "events")
    {
        var options = Options();
        options.EndpointNamespaces = [.. options.EndpointNamespaces, new("balances", "Testing", "receiver")];
        options.ExternalReceiver = new(route, "balances", "Testing", "posting", prefetch);
        return options;
    }

    private static QueueProbe ExternalProbe(int prefetch) =>
        new(64, prefetch, "no-subscriber", ExternalOptions(prefetch), "cis.messaging.sub.receiver.posting");
}
