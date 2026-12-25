using CIS.Messaging.PostgreSql;
using CIS.Operations.PostgreSql;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Operations;

[TestClass]
public sealed class PostgreSqlStoreSettingsTests
{
    [TestMethod]
    public void TheTwoOwnersPreserveQuotedSchemaIdentityAndCaptureTheSelectedTimeout()
    {
        foreach (string schema in new[] { "_", "_A0_z9", "ABC", "z", "A" + new string('9', 62) })
        {
            foreach (int timeout in new[] { 1, 300 })
            {
                var operations = new PostgreSqlOperationOptions { Schema = schema, CommandTimeoutSeconds = timeout };
                var messaging = new PostgreSqlMessagingOptions { Schema = schema, CommandTimeoutSeconds = timeout };
                var journal = new PostgreSqlOperationSettings(operations);
                var outbox = new PostgreSqlMessagingSettings(messaging);
                operations.Schema = "replaced";
                messaging.Schema = "replaced";
                operations.CommandTimeoutSeconds = 120;
                messaging.CommandTimeoutSeconds = 120;

                Assert.AreEqual(timeout, journal.CommandTimeoutSeconds);
                Assert.AreEqual(timeout, outbox.CommandTimeoutSeconds);
                Assert.AreEqual($"\"{schema}\".\"operation_journal\"", journal.Journal);
                Assert.AreEqual($"\"{schema}\".\"operation_protection\"", journal.Protection);
                Assert.AreEqual($"\"{schema}\".\"operation_protection_membership\"", journal.Membership);
                Assert.AreEqual($"\"{schema}\".\"outbox\"", outbox.Table("outbox"));
            }
        }
        Assert.AreEqual("cis_operations", new PostgreSqlOperationSettings(null).Schema);
        Assert.AreEqual("cis_messaging", new PostgreSqlMessagingSettings(null).Schema);
    }

    [TestMethod]
    public void NeitherStoreAcceptsQualifiedOrAmbiguousSchemaNames()
    {
        foreach (string invalid in new[] { "", "0a", ".schema", " ", "A B", "a.b", "a-b", "a\0", "é", "xé",
            "@a", "[x", "`a", "{z", "a/", "a:", "a@", "a[", "a`", "a{", "a\"", new string('a', 64) })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlOperationSettings(new() { Schema = invalid }), invalid);
            Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMessagingSettings(new() { Schema = invalid }), invalid);
        }
        Assert.ThrowsExactly<ArgumentNullException>(() => PostgreSqlOperationSettings.SchemaName(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => PostgreSqlMessagingSettings.SchemaName(null!));
    }

    [TestMethod]
    public void UnsupportedVersionsAndUnboundedTimeoutsAreRejectedAtCapture()
    {
        foreach (int invalid in new[] { 0, 301 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PostgreSqlOperationSettings(new() { CommandTimeoutSeconds = invalid }));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PostgreSqlMessagingSettings(new() { CommandTimeoutSeconds = invalid }));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PostgreSqlOperationSettings(new() { SchemaVersion = invalid }));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PostgreSqlMessagingSettings(new() { SchemaVersion = invalid }));
        }
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PostgreSqlMessagingSettings(new() { MaximumRetainedEnvelopeBytes = 0 }));
        Assert.ThrowsExactly<ArgumentNullException>(() => new PostgreSqlMessagingSettings(new() { Retention = null! }));
        Assert.AreEqual(1L, new PostgreSqlMessagingSettings(new()
        {
            MaximumRetainedEnvelopeBytes = 1
        }).MaximumRetainedEnvelopeBytes);
    }
}
