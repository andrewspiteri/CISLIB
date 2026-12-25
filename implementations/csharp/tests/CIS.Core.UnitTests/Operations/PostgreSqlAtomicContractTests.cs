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
    public void LegacyInstallerPreservesDirectTransitionsWithoutPhaseStatements()
    {
        string script = Contract().GetInstallationSql();
        string statements = System.Text.RegularExpressions.Regex.Replace(script, "--[^\\r\\n]*", "");
        statements = System.Text.RegularExpressions.Regex.Replace(statements, @"\s+", " ");
        StringAssert.Contains(statements, "runtime grants first'; END IF; END $verify$;");
        StringAssert.Contains(statements, "'Incompatible atomic operation deployment' USING ERRCODE = 'CA004'; END IF; IF p_prepared THEN");
        StringAssert.Contains(statements, "'Missing terminal closure' USING ERRCODE = 'CA002'; END IF; END IF; observed := clock_timestamp(); RETURN NEXT;");
    }

    [TestMethod]
    public void PhasedInstallerEnforcesTheWholeEnvelopeAndNativeOrder()
    {
        static PostgreSqlAtomicContract Binding(int limit, PostgreSqlAtomicPhases phases) =>
            new("Debit", "Ledger", "ledger_db", "journal", "delivery", "domain", "post", "runtime",
                Generation, "Posted", limit, phases);

        var names = new PostgreSqlAtomicPhases("lock_group", "seal_posting");
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlAtomicPhases("bad.name", "valid"));
        Assert.ThrowsExactly<ArgumentException>(() => new PostgreSqlAtomicPhases("valid", "bad.name"));
        Assert.ThrowsExactly<ArgumentException>(() => Binding(0, names));
        Assert.ThrowsExactly<ArgumentException>(() => Binding(25_165_825, names));
        Assert.AreEqual(1, Binding(1, names).MaximumMutationBytes);
        var binding = Binding(25_165_824, names);
        Assert.AreSame(names, binding.Phases);
        Assert.IsNull(Contract().Phases);
        Assert.AreEqual(25_165_824, binding.MaximumMutationBytes);
        string script = binding.GetInstallationSql();
        Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(script, "__[A-Z]+__"));
        int previous = -1;
        foreach (string step in new[]
        {
            "\"domain\".\"lock_group\"(text,text,text,text,text,text,text,bytea)", "\"domain\".\"seal_posting\"(text",
            "CREATE OR REPLACE FUNCTION \"domain\".\"cis_apply_v2_post\"", "octet_length(p_mutation) > 25165824",
            "accepted := \"domain\".\"lock_group\"", "pg_advisory_xact_lock_shared", "INSERT INTO \"journal\".operation_journal",
            "accepted := \"domain\".\"post\"", "INSERT INTO \"delivery\".outbox", "SET finalized=true",
            "INSERT INTO \"journal\".operation_protection_membership", "SET closed_recorded_at=clock_timestamp()",
            "accepted := \"domain\".\"seal_posting\"", "staged_id,staged_message,staged_digest",
            "recorded,result_until,duplicate_until,created,deadline,metadata_until,members,generations,closures",
            "Missing final proof", "Stale final proof", "RETURN NEXT"
        })
        {
            int found = script.IndexOf(step, previous + 1, StringComparison.Ordinal);
            Assert.IsGreaterThan(previous, found, step);
            previous = found;
        }

        string escaped = Binding(12, new("g__LOGIN__", "p__DOMAIN__")).GetInstallationSql();
        StringAssert.Contains(escaped, "\"domain\".\"g__LOGIN__\"");
        StringAssert.Contains(escaped, "\"domain\".\"p__DOMAIN__\"");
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
