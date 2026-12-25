using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

[TestClass]
public sealed class MessageExpiryBindingTests
{
    private static readonly MessageDeliveryExpiryPolicy Standard = new("expiry", 1, TimeSpan.FromMinutes(30));

    private static MessageDeliveryExpiryBinding Route(string route, string application = "orders",
        string environment = "production", string store = "Ledger", MessageDeliveryExpiryPolicy? policy = null)
        => new(application, environment, store, route, new("orders.placed", 1), policy ?? Standard, "rev.1");

    [TestMethod]
    public void ExpiryPolicyKeepsDatabasePrecisionAndExactMetadataDuration()
    {
        var minimum = TimeSpan.FromMicroseconds(1);
        var maximum = TimeSpan.FromDays(36_500);
        var policy = new MessageDeliveryExpiryPolicy("expiry", 1, minimum, maximum);
        Assert.AreEqual(1L, policy.WindowMicroseconds);
        Assert.AreEqual(maximum.Ticks / 10, policy.MetadataMicroseconds);
        Assert.IsNull(Standard.MetadataMicroseconds);
        Assert.AreNotEqual(Standard.Fingerprint, policy.Fingerprint);
        foreach (var invalid in new[] { TimeSpan.Zero, TimeSpan.FromTicks(11), maximum + minimum })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessageDeliveryExpiryPolicy("expiry", 1, invalid));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessageDeliveryExpiryPolicy("expiry", 1, minimum, invalid));
        }
    }

    [TestMethod]
    public void AFiniteRouteSetIsOrderedDetachedAndBoundToOneOwnerAndPolicyRevision()
    {
        var source = Enumerable.Range(0, 16).Select(index => Route($"event{15 - index:00}")).ToArray();
        var captured = MessageDeliveryExpiryBinding.Capture(source);
        source[0] = Route("changed");
        Assert.AreEqual(16, captured.Count);
        Assert.AreEqual("event00", captured[0].RouteAlias);
        Assert.AreEqual("event15", captured[^1].RouteAlias);
        Assert.ThrowsExactly<ArgumentException>(() => MessageDeliveryExpiryBinding.Capture([.. source, Route("extra")]));
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageDeliveryExpiryBinding.Capture([null!]));

        foreach (var conflict in new[]
        {
            Route("sale"), Route("other", store: "Second"), Route("other", application: "second"),
            Route("other", environment: "test"), Route("other", policy: new("expiry", 1, TimeSpan.FromHours(1)))
        })
        {
            Assert.ThrowsExactly<ArgumentException>(() => MessageDeliveryExpiryBinding.Capture([Route("sale"), conflict]));
        }
        var changed = Route("other", policy: new("expiry", 2, TimeSpan.FromHours(1)));
        Assert.AreEqual(2, MessageDeliveryExpiryBinding.Capture([Route("sale"), changed]).Count);
    }

    [TestMethod]
    public void OnlyTheConfiguredOriginalEventCanReceiveTheFinitePolicy()
    {
        var route = Route("sale");
        var id = Guid.NewGuid();
        EncodedMessage Encode(MessageKind kind, MessageContract contract) => MessageWire.Encode(
            new MessageEnvelope(id, kind, contract, "orders", "production", DateTimeOffset.UnixEpoch, "{}"u8.ToArray()));

        var accepted = new MessageOutgoingRecord(Guid.NewGuid(), "orders", "production", new("sale"),
            Encode(MessageKind.Event, route.Contract));
        MessageDeliveryExpiryBinding.ValidateSelectedRecord(accepted, route);

        var producer = new MessageProvenance("Broker", "fixture", new("rabbit:Broker/fixture", "producer"),
            "producer", "orders", "production");
        foreach (MessageOutgoingRecord other in new[]
        {
            accepted with { Application = "other" },
            accepted with { Environment = "test" },
            accepted with { Destination = new("return") },
            accepted with { Message = Encode(MessageKind.Event, new("orders.placed", 2)) },
            accepted with { Message = Encode(MessageKind.Command, route.Contract) },
            accepted with { Purpose = MessageRecordPurpose.Retry },
            accepted with { DeliveryOrdinal = 2 },
            accepted with { Generation = 1 },
            accepted with { ProcessingKey = new("orders", "production", "warehouse", id) },
            accepted with { TargetSubscription = "warehouse" },
            accepted with { OriginalProvenance = producer },
            accepted with { RejectionId = Guid.NewGuid() },
            accepted with { Destination = new("sale", new("orders", "production", Guid.NewGuid())) }
        })
        {
            var refusal = Assert.ThrowsExactly<ArgumentException>(() =>
                MessageDeliveryExpiryBinding.ValidateSelectedRecord(other, route));
            Assert.AreEqual("record", refusal.ParamName);
        }
    }

    [TestMethod]
    public void PersistedExpiryBindsThePolicyRevisionContractAndExactDatabaseClock()
    {
        var retention = TimeSpan.FromDays(2);
        var policy = new MessageDeliveryExpiryPolicy("expiry", 1, Standard.Window, retention);
        var route = Route("sale", policy: policy);
        var observed = DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(2));
        var end = observed + policy.Window;
        var cleanup = end + retention;

        MessageDeliveryExpiry Restore(DateTimeOffset anchor, DateTimeOffset deadline, DateTimeOffset? metadata,
            MessageDigest? fingerprint = null, string revision = "rev.1") =>
            new("expiry", 1, fingerprint ?? policy.Fingerprint, revision, policy.Window, retention, anchor, deadline, metadata)
            {
                StoreAlias = route.StoreAlias,
                Contract = route.Contract
            };

        var expiry = Restore(observed, end, cleanup);
        Assert.AreEqual(TimeSpan.Zero, expiry.DatabaseRecordedAtUtc.Offset);
        Assert.AreEqual(TimeSpan.Zero, expiry.DeadlineUtc.Offset);
        Assert.AreEqual(TimeSpan.Zero, expiry.MetadataDeadlineUtc!.Value.Offset);
        Assert.IsTrue(expiry.Matches(route));
        Assert.IsFalse((expiry with
        {
            StoreAlias = "Second"
        }).Matches(route));
        Assert.IsFalse((expiry with
        {
            Contract = new("orders.placed", 2)
        }).Matches(route));
        Assert.IsFalse(expiry.Matches(Route("sale", policy: new("other", 1, policy.Window, retention))));
        Assert.IsFalse(expiry.Matches(Route("sale", policy: new("expiry", 2, policy.Window, retention))));
        Assert.IsFalse(expiry.Matches(Route("sale")));
        Assert.IsFalse(Restore(observed, end, cleanup, revision: "rev.2").Matches(route));

        Assert.ThrowsExactly<ArgumentException>(() => Restore(observed, end, cleanup, Standard.Fingerprint));
        Assert.ThrowsExactly<ArgumentException>(() => Restore(observed.AddTicks(1), end.AddTicks(1), cleanup.AddTicks(1)));
        Assert.ThrowsExactly<ArgumentException>(() => Restore(observed, end.AddMicroseconds(1), cleanup.AddMicroseconds(1)));
        Assert.ThrowsExactly<ArgumentException>(() => Restore(observed, end, null));
        Assert.ThrowsExactly<ArgumentException>(() => Restore(observed, end, cleanup.AddMicroseconds(-1)));
    }

    [TestMethod]
    public void SelectedRoutesRequireStoreEnforcementAndExcludeModuleOwnedEventsAndProducerOverrides()
    {
        var options = new PostgreSqlMessagingOptions { DeliveryExpiryBindings = [Route("sale")] };
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMessagingSettings(options));
        options.EnforceDeliveryExpiry = true;
        Assert.IsTrue(new PostgreSqlMessagingSettings(options).EnforceDeliveryExpiry);
        options.EnforceDeliveryExpiry = false;
        options.SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion;
        Assert.IsTrue(new PostgreSqlMessagingSettings(options).EnforceDeliveryExpiry);

        Assert.ThrowsExactly<ArgumentException>(() => new MessageDeliveryExpiryBinding("orders", "production", "Ledger",
            "sale", new("cis.audit.record", 1), Standard, "rev.1"));
        MessageDeliveryExpiryBinding.ValidateHeaders(null);
        MessageDeliveryExpiryBinding.ValidateHeaders(new Dictionary<string, string> { ["app-delivery-expiry"] = "ordinary" });
        Assert.ThrowsExactly<ArgumentException>(() => MessageDeliveryExpiryBinding.ValidateHeaders(
            new Dictionary<string, string> { ["CiS-DeLiVeRy-ExPiRy-Window"] = "controlled" }));
    }
}
