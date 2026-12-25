using CIS.Audit.Hosting;
using CIS.Coordination.Hosting;
using CIS.Heartbeat.Hosting;
using CIS.Messaging.Hosting;
using CIS.RestClient.Hosting;
using CIS.Startup;
using CIS.Startup.Hosting;
using CIS.Workflows.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

[TestClass]
public sealed class MessagingHostingOrderTests
{
    [TestMethod]
    public void OnlyTheCooperatingParticipantsCanFollowMessaging()
    {
        var services = new ServiceCollection();
        var order = new MessagingHostingOrder(services);
        Assert.IsFalse(order.IsValid());
        services.AddSingleton<IHostedService, MessagingHostedService>();
        Assert.IsFalse(order.IsValid());
        services.AddSingleton<IStartable, Business>();
        Assert.IsFalse(order.IsValid());
        services.AddSingleton<IStartable, MessagingStartable>();
        Assert.IsTrue(order.IsValid());
        services.AddKeyedSingleton<IStartable, Business>("separate");
        services.AddKeyedSingleton<IHostedService, Business>("separate");
        Assert.IsTrue(order.IsValid());

        services.AddSingleton<IStartable, CoordinationStartable>();
        Assert.IsTrue(order.IsValid());
        services.AddSingleton<IStartable, AuditStartable>();
        Assert.IsFalse(order.IsValid());
        services.AddSingleton<IStartable, CoordinationStartable>();
        Assert.IsFalse(order.IsValid(), "Audit must be immediately preceded by messaging.");
        services.AddSingleton<IStartable, Business>();
        Assert.IsFalse(order.IsValid());
    }

    [TestMethod]
    public void AuditThenCoordinationDrainsBeforeMessagingAndOrdinaryDependencies()
    {
        var services = new ServiceCollection();
        var messages = new MessagingHostingOrder(services);
        var audit = new AuditHostingOrder(services);
        var coordination = new CoordinationHostingOrder(services);
        services.AddSingleton<IHostedService, Business>();
        services.AddSingleton<IHostedService, MessagingHostedService>();
        services.AddSingleton<IStartable, MessagingStartable>();
        services.AddSingleton<IHostedService, AuditHostedService>();
        Assert.IsFalse(audit.IsValid());
        services.AddSingleton<IStartable, AuditStartable>();
        Assert.IsTrue(messages.IsValid());
        Assert.IsTrue(audit.IsValid());
        Assert.IsFalse(messages.HasStartup);
        services.AddSingleton<IStartable, CoordinationStartable>();
        services.AddSingleton<IHostedService, PipelineHostedService>();
        services.AddSingleton<IHostedService, RestHostedService>();
        services.AddSingleton<IHostedService, CoordinationHostedService>();
        services.AddSingleton<IHostedService, HeartbeatHostedService>();
        services.AddSingleton<IHostedService, StartupHostedService>();
        Assert.IsTrue(messages.HasStartup);
        Assert.IsTrue(messages.IsValid());
        Assert.IsTrue(audit.IsValid());
        Assert.IsTrue(coordination.IsValid());
        Assert.IsTrue(new PipelineHostingOrder(services).IsValid());
        Assert.IsTrue(new RestHostingOrder(services).IsValid());

        services.AddSingleton<IHostedService, Business>();
        Assert.IsFalse(messages.IsValid());
        Assert.IsFalse(audit.IsValid());
        Assert.IsFalse(coordination.IsValid());
        Assert.IsFalse(new PipelineHostingOrder(services).IsValid());
        Assert.IsFalse(new RestHostingOrder(services).IsValid());
    }

    [TestMethod]
    public void DuplicateBridgesAndMissingOrMisorderedStartParticipantsAreInvalid()
    {
        var services = new ServiceCollection();
        var messages = new MessagingHostingOrder(services);
        var audit = new AuditHostingOrder(services);
        var coordination = new CoordinationHostingOrder(services);
        services.AddSingleton<IHostedService, MessagingHostedService>();
        services.AddSingleton<IHostedService, AuditHostedService>();
        services.AddSingleton<IHostedService, CoordinationHostedService>();
        Assert.IsFalse(coordination.IsValid());
        services.AddSingleton<IStartable, Business>();
        services.AddSingleton<IStartable, AuditStartable>();
        Assert.IsFalse(audit.IsValid());
        Assert.IsFalse(coordination.IsValid());
        services.AddSingleton<IStartable, MessagingStartable>();
        services.AddSingleton<IStartable, Business>();
        services.AddSingleton<IStartable, CoordinationStartable>();
        Assert.IsFalse(messages.IsValid());
        Assert.IsTrue(coordination.IsValid());
        services.AddSingleton<IHostedService, CoordinationHostedService>();
        Assert.IsFalse(coordination.IsValid());
        services.AddSingleton<IStartable, MessagingStartable>();
        Assert.IsTrue(messages.IsValid());
        services.AddSingleton<IHostedService, MessagingHostedService>();
        Assert.IsFalse(messages.IsValid());
    }

    private sealed class Business : IHostedService, IStartable
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
