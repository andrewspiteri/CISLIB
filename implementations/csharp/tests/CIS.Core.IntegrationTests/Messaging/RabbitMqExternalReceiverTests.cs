using System.Collections.Concurrent;
using CIS.Messaging;
using CIS.Messaging.RabbitMQ;
using CIS.Security;
using CIS.Security.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Checks finite publisher credit against a separate receiver's actual TLS quorum queue.</summary>
/// <remarks>The publisher has no subscription. The original fixture owns provisioning, receipt and cleanup.</remarks>
/// <example>With four slots, one reserved slot and two ready messages, only one new claim is available.</example>
[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("RabbitMq")]
[DoNotParallelize]
public sealed class RabbitMqExternalReceiverTests
{
    /// <summary>Checks the high-water boundary and full credit restoration after independent consumption.</summary>
    [TestMethod]
    public async Task PublisherObservesReceiverMarginWithoutConsumingItsMessages()
    {
        await using var receiver = await RabbitMqMessageFixture.CreateAsync(maximumQueueMessages: 4);
        await using var provider = CreatePublisher(receiver);
        var publisher = provider.GetRequiredService<RabbitMqTransport>();
        await publisher.StartAsync(UnexpectedDelivery);
        var probe = (IMessagePublicationCapacity)publisher;
        Assert.AreEqual(3, await probe.GetFiniteCapacityAsync(default));

        EncodedMessage[] messages = [receiver.Message(1), receiver.Message(2), receiver.Message(3)];
        for (int index = 0; index < messages.Length; index++)
        {
            MessagePublicationResult result = await publisher.PublishAsync(receiver.Publication(messages[index]));
            Assert.AreEqual(MessagePublicationDisposition.Confirmed, result.Disposition);
            int expected = messages.Length - index - 1;
            await RabbitMqMessageFixture.UntilAsync(async () => await probe.GetFiniteCapacityAsync(default) == expected);
        }

        await using IConnection connection = await receiver.ConnectAsync();
        await using IChannel channel = await connection.CreateChannelAsync();
        QueueDeclareOk queue = await channel.QueueDeclarePassiveAsync(receiver.Queue);
        Assert.AreEqual(3u, queue.MessageCount);
        Assert.AreEqual(0u, queue.ConsumerCount);

        var received = new ConcurrentDictionary<Guid, byte[]>();
        await receiver.Transport.StartAsync(async (delivery, token) =>
        {
            var evidence = await delivery.GetNativeEvidenceAsync(token);
            Assert.IsNotNull(evidence);
            Assert.AreEqual(receiver.ServiceUser, evidence.Provenance.UserId);
            Assert.IsTrue(MessageWire.TryDecode(delivery.Body, out var decoded, out _));
            Assert.IsNotNull(decoded);
            byte[] body = delivery.Body.ToArray();
            await delivery.AcknowledgeAsync(token);
            Assert.IsTrue(received.TryAdd(decoded.Envelope.MessageId, body));
        });
        await RabbitMqMessageFixture.UntilAsync(async () =>
            received.Count == messages.Length && await probe.GetFiniteCapacityAsync(default) == 3);
        await receiver.Transport.StopConsumersAsync();
        Assert.AreEqual(messages.Length, received.Count);
        foreach (var message in messages)
        {
            Assert.IsTrue(received.TryGetValue(message.Envelope.MessageId, out var body));
            CollectionAssert.AreEqual(message.CopyBytes(), body);
        }
    }

    /// <summary>Only the receiver's explicit reinstall can restore credit after a passive channel loses the queue.</summary>
    [TestMethod]
    public async Task AbsentQueueWithholdsCreditUntilReinstalledWithoutPublisherRestart()
    {
        await using var receiver = await RabbitMqMessageFixture.CreateAsync(maximumQueueMessages: 4);
        await using var provider = CreatePublisher(receiver);
        var publisher = provider.GetRequiredService<RabbitMqTransport>();
        await publisher.StartAsync(UnexpectedDelivery);
        var probe = (IMessagePublicationCapacity)publisher;
        Assert.AreEqual(3, await probe.GetFiniteCapacityAsync(default));

        // Quorum queues reject conditional delete flags. Remove only the fresh, empty fixture queue.
        await using IConnection connection = await receiver.ConnectAsync();
        await using IChannel channel = await connection.CreateChannelAsync();
        QueueDeclareOk queue = await channel.QueueDeclarePassiveAsync(receiver.Queue);
        Assert.AreEqual(0u, queue.MessageCount);
        Assert.AreEqual(0u, queue.ConsumerCount);
        await channel.QueueDeleteAsync(receiver.Queue, ifUnused: false, ifEmpty: false);
        Assert.AreEqual(0, await probe.GetFiniteCapacityAsync(default));
        Assert.AreEqual(0, await probe.GetFiniteCapacityAsync(default));
        Assert.IsTrue(publisher.IsReady);

        await RabbitMqTopology.InstallAsync(receiver.SetupOptions, receiver.Snapshot);
        await RabbitMqMessageFixture.UntilAsync(async () => await probe.GetFiniteCapacityAsync(default) == 3);
        MessagePublicationResult result = await publisher.PublishAsync(receiver.Publication());
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, result.Disposition);
        await RabbitMqMessageFixture.UntilAsync(async () => await probe.GetFiniteCapacityAsync(default) == 2);
        Assert.AreEqual(1u, await channel.MessageCountAsync(receiver.Queue));
    }

    /// <summary>Neither the writer's topology installation nor its startup can provision a missing receiver.</summary>
    [TestMethod]
    public async Task PublisherRequiresAnAlreadyInstalledExternalQueue()
    {
        await using var receiver = await RabbitMqMessageFixture.CreateAsync(installTopology: false);
        await using var provider = CreatePublisher(receiver);
        var setup = receiver.SetupOptions;
        setup.ExternalReceiver = provider.GetRequiredService<RabbitMqSettings>().ExternalReceiver;
        await RabbitMqTopology.InstallAsync(setup, provider.GetRequiredService<MessagingSnapshot>());

        var publisher = provider.GetRequiredService<RabbitMqTransport>();
        var startup = await Assert.ThrowsAsync<OperationInterruptedException>(() => publisher.StartAsync(UnexpectedDelivery));
        Assert.AreEqual<ushort?>(404, startup.ShutdownReason?.ReplyCode);
        Assert.IsFalse(publisher.IsReady);
        await using IConnection connection = await receiver.ConnectAsync();
        await using IChannel channel = await connection.CreateChannelAsync();
        var absent = await Assert.ThrowsAsync<OperationInterruptedException>(() => channel.QueueDeclarePassiveAsync(receiver.Queue));
        Assert.AreEqual<ushort?>(404, absent.ShutdownReason?.ReplyCode);
    }

    /// <summary>Captures a second DI root using only the service identity and the fixture's exact finite event route.</summary>
    private static ServiceProvider CreatePublisher(RabbitMqMessageFixture receiver)
    {
        var local = receiver.Local;
        var route = (MessageRouteDefinition<int>)receiver.Snapshot.GetRoute("events");
        var options = new MessagingOptions
        {
            DeliveryExpiryBindings = [new(local.Application, local.Environment, "Messaging", route.Alias,
                route.Contract, new("event-window", 1, TimeSpan.FromSeconds(5)), "fixture")],
            DeliveryExpiryMaintenance = new(TimeSpan.FromSeconds(1), 256, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)),
            MaintenanceCapabilities = ["fixture.maintain"]
        };
        var snapshot = new MessagingSnapshot(options,
            [new MessageRouteDefinition<int>(route.Alias, MessageKind.Event, route.Codec,
                allowNoSubscribers: false, allowsFiniteDeliveryExpiry: true)], receiver.Snapshot.Stores);
        var broker = receiver.Options;
        RabbitMqSettings settings = broker.Capture();
        var security = new SecurityOptions { PolicyVersion = "external-receiver" };
        security.Profiles.Add(new(settings.SecurityProfile, SecurityProfileKind.Native, SecurityProfileRoles.Inbound,
            authenticationScheme: "cis-rabbitmq", identityMappings:
            [
                new(new(settings.SubjectIssuer, receiver.ServiceUser), local.Application, local.Environment)
            ]));
        security.Capabilities.Add("fixture.maintain");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCisSecurity(security);
        services.AddSingleton(snapshot);
        var subscription = receiver.Snapshot.Subscriptions.Single();
        broker.ExternalReceiver = new(route.Alias, local.Application, local.Environment,
            subscription.Alias, subscription.Settings.Prefetch);
        try
        {
            services.AddCisRabbitMqMessaging(broker);
        }
        finally
        {
            broker.ExternalReceiver = null;
        }
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>Fails a test if the publisher accidentally starts a local consumer.</summary>
    private static Task UnexpectedDelivery(IMessageDelivery delivery, CancellationToken token)
        => throw new AssertFailedException("A publisher-only transport received an external delivery.");
}
