using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Operations;

[TestClass]
public sealed class PostgreSqlProtectionBindingTests
{
    private readonly PostgreSqlOperationJournal journal = new(new()
    {
        SchemaVersion = PostgreSqlOperationSchema.LifecycleVersion
    });
    private static readonly CapabilityTarget Account = new("payments", "test", "account", "123");

    [TestMethod]
    public async Task LegacySchemaAndOutOfBoundsBatchesNeverOpenTheNativeParticipant()
    {
        var legacy = new PostgreSqlOperationJournal(new()
        {
            SchemaVersion = 1
        });
        var context = new RuntimeContext();
        var binding = Binding(ProtectionOperationSource.ExistingLocked);
        var attach = Change();
        Assert.ThrowsExactly<ArgumentException>(() => journal.ApplyAsync(context, [], binding, default));
        Assert.ThrowsExactly<ArgumentException>(() => journal.ApplyAsync(context, Enumerable.Repeat(attach, 17).ToArray(), binding, default));
        Assert.AreEqual(OperationProtectionChangeDisposition.Disabled, await legacy.LockTargetAsync(context, binding, default));
        var result = await legacy.ApplyAsync(context, [attach, Change()], binding, default);
        Assert.IsFalse(result.RequestedGuaranteeSatisfied);
        Assert.AreEqual(OperationProtectionChangeDisposition.Disabled, result.Changes[0].Disposition);
        Assert.AreEqual(OperationProtectionChangeDisposition.NotApplied, result.Changes[1].Disposition);
    }

    [TestMethod]
    public async Task LockRefusesForeignOrIncompleteResourcesAndNonLockingSources()
    {
        var context = new RuntimeContext();
        var binding = Binding(ProtectionOperationSource.ExistingLocked);
        foreach (var invalid in new[]
        {
            binding with { DatabaseName = "Other" },
            binding with { Resource = new("payments", "test") },
            binding with { Resource = new("other", "test", "account", "123") },
            binding with { Resource = new("payments", "other", "account", "123") },
            binding with { Source = (ProtectionOperationSource)99 },
            binding with { Source = ProtectionOperationSource.OwnPrepared },
            binding with { Source = ProtectionOperationSource.ReplayedConfirmation }
        })
        {
            Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, await journal.LockTargetAsync(context, invalid, default));
        }
    }

    [TestMethod]
    public async Task EveryAttachmentNeedsTheSameDatabaseScopeResourceAndAllowedOperation()
    {
        var context = new RuntimeContext();
        var binding = Binding(ProtectionOperationSource.OwnPrepared);
        foreach (var invalid in new[]
        {
            Change(database: "Other"), Change(scope: "other"),
            Change(resource: new("payments", "test", "account", "456")),
            Change() with { AllowedOperationNames = ["Credit"] }
        })
        {
            var result = await journal.ApplyAsync(context, [Change(), invalid], binding, default);
            Assert.IsFalse(result.RequestedGuaranteeSatisfied);
            Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, result.Changes[0].Disposition);
            Assert.AreEqual(OperationProtectionChangeDisposition.NotApplied, result.Changes[1].Disposition);
        }
    }

    [TestMethod]
    public async Task MissingForeignAndUnacquiredOperationBindingsCannotAuthorizeAnAttachment()
    {
        var context = new RuntimeContext();
        var binding = Binding(ProtectionOperationSource.OwnPrepared);
        foreach (var invalid in new ProtectionOperationBinding?[]
        {
            null, binding with { DatabaseName = "Other" }, binding with { Source = ProtectionOperationSource.ExistingLocked }
        })
        {
            var result = await journal.ApplyAsync(context, [Change()], invalid, default);
            Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, result.Changes.Single().Disposition);
        }
        context.Isolation = TransactionIsolation.Serializable;
        var isolation = await journal.ApplyAsync(context, [Change()], binding, default);
        Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, isolation.Changes.Single().Disposition);
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => journal.LockTargetAsync(context, binding, default));
    }

    private static BoundProtectionChange Change(string database = "Ledger", string scope = "account:123", CapabilityTarget? resource = null)
        => new(OperationProtectionChangeKind.CreateAndAttach,
            new(database, scope, resource ?? Account, "Reservation", "reservation", Guid.NewGuid()), ["Debit"], null, null);

    private static ProtectionOperationBinding Binding(ProtectionOperationSource source)
        => new(new(new("payments", "test", "account:123", "Debit", "key"), Guid.NewGuid()),
            "Ledger", Account, source, null, [new("result", 1)], 1024, _ => true);
}
