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
