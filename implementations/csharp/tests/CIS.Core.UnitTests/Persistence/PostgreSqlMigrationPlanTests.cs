using CIS.Persistence.PostgreSql;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Persistence;

[TestClass]
public sealed class PostgreSqlMigrationPlanTests
{
    private static Task Unexpected(PostgreSqlMigrationContext context, CancellationToken token)
        => throw new AssertFailedException("Planning may not perform database work.");

    private static readonly PostgreSqlMigrationStep Install = new("install.v1", "CREATE SCHEMA ledger", Unexpected);

    private static readonly PostgreSqlMigrationModule Module = new("ledger", "ledger", "schema.v1", Install,
        (_, _) => throw new AssertFailedException("Recognition must wait for an owner."), Unexpected, []);

    [TestMethod]
    public void MigrationBudgetsBoundWaitingBatchSizeAndOverallTraversal()
    {
        var minimum = TimeSpan.FromMilliseconds(1);
        var maximum = TimeSpan.FromHours(1);
        var smallest = new PostgreSqlMigrationOptions
        {
            LockTimeout = minimum,
            StatementTimeout = minimum,
            BatchTimeout = minimum,
            BatchSize = 1,
            MaxBatches = 1
        };
        var largest = new PostgreSqlMigrationOptions
        {
            LockTimeout = TimeSpan.FromMinutes(2),
            StatementTimeout = maximum,
            BatchTimeout = maximum,
            BatchSize = 10000,
            MaxBatches = 100000
        };
        Assert.IsNotNull(new PostgreSqlMigrationPlan("production", [Module], smallest));
        Assert.IsNotNull(new PostgreSqlMigrationPlan(new string('t', 160), [Module], largest));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PostgreSqlMigrationPlan(new string('t', 161), [Module]));
        foreach (var invalid in new[]
        {
            smallest with { LockTimeout = minimum - TimeSpan.FromTicks(1) },
            largest with { LockTimeout = largest.LockTimeout + TimeSpan.FromTicks(1) },
            largest with { StatementTimeout = maximum + TimeSpan.FromTicks(1) },
            smallest with { LockTimeout = minimum + TimeSpan.FromTicks(1) },
            smallest with { BatchTimeout = minimum - TimeSpan.FromTicks(1) },
            smallest with { BatchTimeout = minimum + TimeSpan.FromTicks(1) },
            smallest with { BatchSize = 0 }, largest with { BatchSize = 10001 },
            smallest with { MaxBatches = 0 }, largest with { MaxBatches = 100001 }
        })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PostgreSqlMigrationPlan("production", [Module], invalid));
        }
    }

    [TestMethod]
    public void DependenciesAreFiniteAndUniqueWithNoMissingPredecessorsOrCycles()
    {
        var modules = Enumerable.Range(1, 32).Select(index => Module with { Name = $"orders-{index}" }).ToArray();
        Assert.IsNotNull(new PostgreSqlMigrationPlan("production", modules));
        var steps = Enumerable.Range(1, 256).Select(index => Install with { Id = $"prepare-{index}" }).ToArray();
        Assert.IsNotNull(new PostgreSqlMigrationPlan("production", [Module with { Steps = steps }]));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production", []));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production", [.. modules, Module]));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production", [Module, Module]));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production",
            [Module with { Steps = [.. steps, Install with { Id = "extra" }] }]));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production", [Module with { Steps = [Install] }]));
        var client = Module with
        {
            Name = "client",
            DependsOn = [Module.Name]
        };
        Assert.IsNotNull(new PostgreSqlMigrationPlan("production", [client, Module]));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production", [client]));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production", [client, Module with { DependsOn = ["client"] }]));
    }

    [TestMethod]
    public void NativeInstallationBatchAdoptionAndActivationRequireTheCorrectVerificationBoundaries()
    {
        var separate = Install with
        {
            Id = "separate",
            Transactional = false,
            Verify = Unexpected
        };
        var batch = Install with
        {
            Id = "batch",
            Batch = (_, _) => throw new AssertFailedException("Batch ran during planning.")
        };
        var adopted = Install with
        {
            Id = "adopt",
            AdoptFrom = ["prior-v1"],
            Verify = Unexpected
        };
        Assert.IsNotNull(new PostgreSqlMigrationPlan("production",
            [Module with { Steps = [separate, batch, adopted], Activate = Unexpected, VerifyActivation = Unexpected }]));
        foreach (var invalid in new[]
        {
            Module with { Installation = separate },
            Module with { Installation = batch },
            Module with { Steps = [batch with { Transactional = false, Verify = Unexpected }] },
            Module with { Steps = [separate with { Verify = null }] },
            Module with { Steps = [adopted with { Verify = null }] },
            Module with { Steps = [adopted with { AdoptFrom = ["invalid baseline"] }] },
            Module with { Activate = Unexpected }
        })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("production", [invalid]));
        }
    }

    [TestMethod]
    public void CatalogTokensAndPostgreSqlIdentifiersHaveDifferentLengthAndCharacterRules()
    {
        string maximum = "_" + new string('A', 60) + "z9";
        Assert.AreEqual($"\"{maximum}\"", PostgreSqlMigrationContext.QuoteIdentifier(maximum));
        Assert.IsNotNull(new PostgreSqlMigrationPlan("target", [Module with { Name = "0-a_Z." + new string('9', 122) }]));
        foreach (string identifier in new[] { "", maximum + "z", "0invalid", "a.b", "a-b", "b\n", "aé", "a\"", "a\0" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlMigrationContext.QuoteIdentifier(identifier));
        }
        foreach (string token in new[] { "", new string('x', 129), "path/step", "a b", "a\n", "aé", "a\0" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlMigrationPlan("target", [Module with { Contract = token }]));
        }
    }
}
