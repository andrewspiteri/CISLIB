using CIS.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

[TestClass]
public sealed class MessagingOptionsTests
{
    [TestMethod]
    public void DefaultsCaptureFiniteEntryWaitWorkAndByteBoundsWithoutStartingAnything()
    {
        MessagingSettings settings = new MessagingOptions().Capture();
        Assert.AreEqual(262_144, settings.Limits.MaximumPayloadBytes);
        Assert.AreEqual(32, settings.PublisherBatchSize);
        Assert.AreEqual(4, settings.PublisherConcurrency);
        Assert.AreEqual(32, settings.MaximumConcurrentDeliveries);
        Assert.AreEqual(33_554_432L, settings.MaximumEncodedBufferBytes);
        Assert.AreEqual(256, settings.MaximumOutstandingRequests);
        Assert.AreEqual(TimeSpan.FromSeconds(30), settings.DefaultRequestTimeout);
        Assert.AreEqual(TimeSpan.FromMinutes(5), settings.MaximumRequestTimeout);
        Assert.AreEqual(TimeSpan.FromMinutes(10), settings.ReplyEndpointLifetime);
        Assert.IsFalse(settings.LogCalls);
        Assert.IsNull(settings.Retention.InboxProtectionRetention);
        Assert.IsNull(settings.Retention.PublishedPayloadRetention);
    }

    [TestMethod]
    public void CoupledResourceLimitsRejectUnsafeLeasesDeadlineEndpointsAndCopyCapacity()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessagingOptions { MaximumPayloadBytes = 1_048_577 }.Capture());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessagingLimits(1, 33));
        Assert.ThrowsExactly<ArgumentException>(() => new MessagingOptions { ReservationDuration = TimeSpan.FromSeconds(10) }.Capture());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessagingOptions { DefaultRequestTimeout = TimeSpan.FromMinutes(6) }.Capture());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessagingOptions { MaximumRequestTimeout = TimeSpan.FromMinutes(6) }.Capture());
        Assert.ThrowsExactly<ArgumentException>(() => new MessagingOptions { ReplyEndpointLifetime = TimeSpan.FromMinutes(5) }.Capture());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessagingOptions { PublisherBatchSize = 33 }.Capture());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessagingOptions { MaximumEncodedBufferBytes = 4L * (262_144 + 16_384) - 1 }.Capture());
        Assert.AreEqual(4L * (262_144 + 16_384),
            new MessagingOptions { MaximumEncodedBufferBytes = 4L * (262_144 + 16_384) }.Capture().MaximumEncodedBufferBytes);
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(-10L)]
    [DataRow(1L)]
    [DataRow(15L)]
    [DataRow(long.MaxValue)]
    public void SourceExpiryRequiresPositiveIntegralDatabaseMicrosecondsWithinTheRetentionCeiling(long ticks)
    {
        TimeSpan invalid = TimeSpan.FromTicks(ticks);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessageDeliveryExpiryPolicy("source", 1, invalid));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessageDeliveryExpiryPolicy(
            "source", 1, TimeSpan.FromMicroseconds(1), invalid));
    }

    [TestMethod]
    public void SourceExpiryRequiresExactOrdinaryEventAndAnExplicitMaintenanceOwner()
    {
        var codec = new PublicationNumberCodec();
        var policy = new MessageDeliveryExpiryPolicy("source", 1, TimeSpan.FromMicroseconds(1));
        var binding = new MessageDeliveryExpiryBinding("app", "test", "Messaging", "events", codec.Contract, policy, "config-1");
        Assert.ThrowsExactly<ArgumentException>(() => new MessageDeliveryExpiryBinding(
            "app", "test", "Messaging", "audit", new("cis.audit.record", 1), policy, "config-1"));

        var options = new MessagingOptions { DeliveryExpiryBindings = [binding] };
        Assert.ThrowsExactly<ArgumentException>(() => options.Capture());
        options.MaintenanceCapabilities = ["messaging.maintain"];
        options.DeliveryExpiryMaintenance = new(TimeSpan.FromSeconds(2), 16, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));

        var undesignated = new MessagingSnapshot(options,
            [new MessageRouteDefinition<int>("events", MessageKind.Event, codec)], [new("Messaging", "Ledger")]);
        Assert.ThrowsExactly<InvalidOperationException>(() => undesignated.Validate());
        var eligible = new MessagingSnapshot(options,
            [new MessageRouteDefinition<int>("events", MessageKind.Event, codec, false, true)], [new("Messaging", "Ledger")]);
        eligible.Validate();
        Assert.AreEqual(binding, eligible.Settings.DeliveryExpiryBindings.Single());

        var sameRevisionDifferentValues = new MessageDeliveryExpiryBinding("app", "test", "Messaging", "other",
            codec.Contract, new("source", 1, TimeSpan.FromMicroseconds(2)), "config-1");
        options.DeliveryExpiryBindings = [binding, sameRevisionDifferentValues];
        Assert.ThrowsExactly<ArgumentException>(() => options.Capture());
    }

    [TestMethod]
    public void OnlyTheReservedProducerControlPrefixIsRejectedForFiniteSelection()
    {
        var ordinary = new Dictionary<string, string> { ["ttl"] = "100", ["expiry"] = "2027-03-16" };
        MessageDeliveryExpiryBinding.ValidateHeaders(ordinary);
        ordinary["Cis-Delivery-Expiry-PoliCY"] = "forged";
        Assert.ThrowsExactly<ArgumentException>(() => MessageDeliveryExpiryBinding.ValidateHeaders(ordinary));
    }

    [TestMethod]
    public void FiniteProtectionMustCoverExplicitDeliveryAndAdministrativeReplayHorizons()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new MessageRetentionPolicy(inboxProtectionRetention: TimeSpan.FromDays(7)));
        Assert.ThrowsExactly<ArgumentException>(() => new MessageRetentionPolicy(inboxProtectionRetention: TimeSpan.FromDays(1),
            supportedRedriveHorizon: TimeSpan.FromDays(2), maximumDeliveryAge: TimeSpan.FromHours(1)));
        Assert.ThrowsExactly<ArgumentException>(() => new MessageRetentionPolicy(terminalRetention: TimeSpan.FromHours(1),
            supportedRedriveHorizon: TimeSpan.FromDays(2)));
        var policy = new MessageRetentionPolicy(TimeSpan.FromHours(1), TimeSpan.FromDays(7), TimeSpan.FromDays(4),
            TimeSpan.FromDays(3), TimeSpan.FromDays(7));
        Assert.AreEqual(TimeSpan.FromDays(7), policy.InboxProtectionRetention);
        Assert.AreEqual(TimeSpan.FromHours(1), policy.PublishedPayloadRetention);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessageRetentionPolicy(TimeSpan.Zero));
    }
}
