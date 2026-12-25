using CIS.Operations.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Operations;

[TestClass]
public sealed class PostgreSqlAtomicContractTests
{
    private static readonly Guid Generation = new("00000000-0000-0000-0000-000000000033");

    private static PostgreSqlAtomicContract Contract(string operation = "Debit", string? route = "Posted",
        string participant = "post", int limit = 1_048_576)
        => new(operation, "Ledger", "ledger_db", "journal", "delivery", "domain", participant, "runtime", Generation, route, limit);

    [TestMethod]
    public void RuntimeBoundsAndDeployedIdentifierFitPostgreSqlExactly()
    {
        var minimum = Contract(route: null, participant: new string('p', 50), limit: 1);
        Assert.IsNull(minimum.EventRoute);
        Assert.AreEqual(1, minimum.MaximumMutationBytes);
        Assert.AreEqual(20_971_520, Contract(limit: 20_971_520).MaximumMutationBytes);
        Assert.AreEqual(1_048_576, new PostgreSqlAtomicContract("Debit", "Ledger", "db", "o", "m", "d", "f",
            "runtime", Generation).MaximumMutationBytes);
        Assert.ThrowsExactly<ArgumentException>(() => Contract(participant: new string('p', 51)));
        Assert.ThrowsExactly<ArgumentException>(() => Contract(limit: 0));
        Assert.ThrowsExactly<ArgumentException>(() => Contract(limit: 20_971_521));
        Assert.ThrowsExactly<ArgumentException>(() => Contract(route: "bad/alias"));
        Assert.ThrowsExactly<ArgumentException>(() => Contract(participant: "other.function"));
        var missing = Assert.ThrowsExactly<ArgumentException>(() =>
            new PostgreSqlAtomicContract("Debit", "Ledger", "db", "o", "m", "d", "f", "runtime", Guid.Empty));
        StringAssert.Contains(missing.Message, "generation");
    }

    [TestMethod]
    public void InstallerBindsAllNativeNamesAndEveryDeploymentLimit()
    {
        var binding = Contract(limit: 96);
        string script = binding.GetInstallationSql();
        Assert.AreEqual(Generation, binding.Generation);
        Assert.AreEqual("Posted", binding.EventRoute);
        Assert.AreEqual(script, binding.GetInstallationSql());
        foreach (string value in new[]
        {
            "\"domain\".\"cis_apply_v1_post\"", "\"domain\".\"post\"", "\"journal\".operation_journal",
            "\"delivery\".outbox", "'journal'", "'runtime'", "'ledger_db'", "'Ledger'", "'Debit'",
            "'Posted'", $"'{Generation:D}'", "octet_length(p_mutation) > 96"
        })
        {
            StringAssert.Contains(script, value);
        }

        Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(script, "__[A-Z]+__"));
        string noEvent = Contract(route: null, participant: "f__LOGIN__").GetInstallationSql();
        StringAssert.Contains(noEvent, "\"domain\".\"f__LOGIN__\"");
        StringAssert.Contains(noEvent, "OR '' = ''");
    }

    [TestMethod]
    public async Task KeyedRegistrationIsUniquePerOperationAndKeepsServicesScoped()
    {
        var services = new ServiceCollection();
        var binding = Contract();
        var other = Contract("Credit");
        static byte[] Encode(int value) => BitConverter.GetBytes(value);
        services.AddKeyedSingleton("Debit", new object());
        services.AddCisPostgreSqlAtomicOperation<string, int, int, int>(binding, Encode);
        services.AddCisPostgreSqlAtomicOperation<string, int, int, int>(other, Encode);

        var duplicate = Assert.ThrowsExactly<ArgumentException>(() =>
            services.AddCisPostgreSqlAtomicOperation<int, int, int, int>(Contract(), Encode));
        StringAssert.Contains(duplicate.Message, "participant");
        var noContract = Assert.ThrowsExactly<ArgumentNullException>(() =>
            services.AddCisPostgreSqlAtomicOperation<int, int, int, int>(null!, Encode));
        var noEncoder = Assert.ThrowsExactly<ArgumentNullException>(() =>
            services.AddCisPostgreSqlAtomicOperation<int, int, int, int>(Contract("AnOperation"), null!));
        var noServices = Assert.ThrowsExactly<ArgumentNullException>(() =>
            PostgreSqlAtomicRegistration.AddCisPostgreSqlAtomicOperation<int, int, int, int>(null!, other, Encode));
        Assert.AreEqual("contract", noContract.ParamName);
        Assert.AreEqual("encodeMutation", noEncoder.ParamName);
        Assert.AreEqual("services", noServices.ParamName);

        await using var container = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var first = container.CreateAsyncScope();
        await using var second = container.CreateAsyncScope();
        Assert.AreSame(binding, first.ServiceProvider.GetRequiredKeyedService<PostgreSqlAtomicContract>("Debit"));
        Assert.AreSame(other, second.ServiceProvider.GetRequiredKeyedService<PostgreSqlAtomicContract>("Credit"));
        static object Resolve(IServiceProvider provider)
            => provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<string, int, int, int>>("Debit");
        Assert.AreSame(Resolve(first.ServiceProvider), Resolve(first.ServiceProvider));
        Assert.AreNotSame(Resolve(first.ServiceProvider), Resolve(second.ServiceProvider));
    }

    [TestMethod]
    [DataRow("CA001", PostgreSqlAtomicFailure.Stale)]
    [DataRow("CA002", PostgreSqlAtomicFailure.Protection)]
    [DataRow("CA003", PostgreSqlAtomicFailure.Capacity)]
    [DataRow("CA004", PostgreSqlAtomicFailure.Incompatible)]
    [DataRow("42883", PostgreSqlAtomicFailure.Incompatible)]
    [DataRow("42501", PostgreSqlAtomicFailure.Denied)]
    [DataRow("ca001", PostgreSqlAtomicFailure.None)]
    [DataRow("40P01", PostgreSqlAtomicFailure.None)]
    [DataRow("40001", PostgreSqlAtomicFailure.None)]
    [DataRow("55P03", PostgreSqlAtomicFailure.None)]
    [DataRow("P0001", PostgreSqlAtomicFailure.None)]
    [DataRow("", PostgreSqlAtomicFailure.None)]
    public void OnlyExactProviderRefusalsHaveAnAtomicFailure(string state, PostgreSqlAtomicFailure expected)
    {
        Assert.AreEqual(expected != PostgreSqlAtomicFailure.None,
            PostgreSqlAtomicContract.TryClassifyRefusal(state, out var actual));
        Assert.AreEqual(expected, actual);
    }
}
