using CIS.Management;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Transactions;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed class ManagementSchedulerPersistenceTests
{
    [TestMethod]
    public async Task ExplicitCatalogProvisioningRetainsFivePartDefinitionsAndReconstructionDoesNotReapplyThem()
    {
        await using ManagementDatabaseFixture database = await ManagementDatabaseFixture.CreateAsync();
        var definitions = new[]
        {
            Definition("managed-a", "maintenance", "reconcile"),
            Definition("managed-a", "billing", "reconcile"),
            Definition("managed-b", "maintenance", "reconcile")
        };
        ManagementSchedulerOptions selected = Deployment(definitions);
        ManagementSchedulerCatalogState empty = (await database.Store.ReadSchedulerCatalogAsync(selected, CancellationToken.None)).Value!;
        Assert.IsNotNull(empty);
        Assert.IsFalse(empty.Ready);
        Assert.IsNull(empty.ManifestDigest);
        Assert.IsNull(empty.QuotaBytes);
        Assert.AreEqual(0L, empty.UsedBytes);

        ManagementSchedulerCatalogState installed = await Apply(database, database.Store, selected);
        Assert.IsTrue(installed.Ready);
        Assert.AreEqual(empty.CatalogId, installed.CatalogId);
        Assert.IsGreaterThan(empty.Revision, installed.Revision);
        Assert.AreEqual(selected.ManifestDigest, installed.ManifestDigest);
        Assert.AreEqual(selected.QuotaBytes, installed.QuotaBytes);
        Assert.IsGreaterThan(0L, installed.UsedBytes);
        Assert.AreEqual(installed, await Apply(database, database.Replica, selected), "Identical explicit provisioning must not mint another catalog revision.");

        string a = (await database.Store.RegisterAsync(Owner("managed-a", "workload-a"), Id(), ManagementHostFixture.Request("catalog-a"))).Value!.ApplicationId;
        string b = (await database.Store.RegisterAsync(Owner("managed-b", "workload-b"), Id(), ManagementHostFixture.Request("catalog-b"))).Value!.ApplicationId;
        var reconstructed = new PostgreSqlManagementStore(database.Factory, database.Options);
        ManagementCapabilityDefinition[] aDefinitions = (await reconstructed.ReadSchedulerDefinitionsAsync(a, null, null, 10, CancellationToken.None)).Value!.ToArray();
        Assert.HasCount(2, aDefinitions);
        Assert.IsTrue(aDefinitions.All(definition => definition.Key.OwnerApplication == "managed-a"));
        CollectionAssert.AreEquivalent(new[] { "maintenance", "billing" }, aDefinitions.Select(definition => definition.Key.ExecutionScope).ToArray());
        Assert.HasCount(1, (await database.Replica.ReadSchedulerDefinitionsAsync(b, null, null, 10, CancellationToken.None)).Value!);
        Assert.IsNull((await reconstructed.ReadSchedulerDefinitionAsync(b, definitions[0].Key, CancellationToken.None)).Value,
            "A shared identifier/category must not cross an application's exact definition owner.");
        Assert.AreEqual(installed, (await reconstructed.ReadSchedulerCatalogAsync(selected, CancellationToken.None)).Value);
        Assert.AreEqual(3L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_definition")}"));
    }

    [TestMethod]
    public async Task ImmutableConflictAndWholeQuotaRefusalPreserveThePreviouslyAvailableCatalog()
    {
        await using ManagementDatabaseFixture database = await ManagementDatabaseFixture.CreateAsync();
        ManagementCapabilityDefinition first = Definition("managed-a", "maintenance", "reconcile");
        ManagementCapabilityDefinition retained = Definition("managed-b", "maintenance", "reconcile");
        ManagementSchedulerOptions original = Deployment([first, retained]);
        ManagementSchedulerCatalogState before = await Apply(database, database.Store, original);
        var conflicting = Deployment([Definition("managed-a", "maintenance", "reconcile", "Changed immutable meaning"),
            Definition("managed-a", "maintenance", "new-definition")]);

        ManagementBackendException conflict;
        await using (ILocalTransaction owner = await database.Factory.BeginAsync("management"))
        {
            conflict = await Assert.ThrowsExactlyAsync<ManagementBackendException>(() =>
                database.Replica.ApplySchedulerCatalogAsync(owner.Context, conflicting, CancellationToken.None));
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }
        Assert.AreEqual("management.scheduler.definition_immutable", conflict.Code);
        Assert.AreEqual(before, (await database.Store.ReadSchedulerCatalogAsync(original, CancellationToken.None)).Value);
        Assert.AreEqual(2L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_definition")} WHERE available"));

        ManagementSchedulerOptions full = Deployment([first, retained, Definition("managed-a", "maintenance", "new-definition")], before.UsedBytes);
        await using (ILocalTransaction owner = await database.Factory.BeginAsync("management"))
        {
            ManagementBackendException quota = await Assert.ThrowsExactlyAsync<ManagementBackendException>(() =>
                database.Store.ApplySchedulerCatalogAsync(owner.Context, full, CancellationToken.None));
            Assert.AreEqual("management.scheduler.capacity_exceeded", quota.Code);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }
        Assert.AreEqual(before, (await database.Replica.ReadSchedulerCatalogAsync(original, CancellationToken.None)).Value);
        Assert.AreEqual(2L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_definition")}"));
        Assert.AreEqual(2L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_definition")} WHERE available"));
    }

    [TestMethod]
    public async Task ConcurrentTrustedDefinitionsSerializeToOneImmutableWinner()
    {
        await using ManagementDatabaseFixture database = await ManagementDatabaseFixture.CreateAsync();
        ManagementSchedulerOptions first = Deployment([Definition("managed-a", "maintenance", "reconcile", "First meaning")]);
        ManagementSchedulerOptions second = Deployment([Definition("managed-a", "maintenance", "reconcile", "Second meaning")]);
        string[] results = await Task.WhenAll(TryApply(database.Store, first), TryApply(database.Replica, second));
        CollectionAssert.AreEquivalent(new[] { "committed", "management.scheduler.definition_immutable" }, results);
        ManagementSchedulerOptions winner = results[0] == "committed" ? first : second;
        ManagementSchedulerCatalogState state = (await database.Store.ReadSchedulerCatalogAsync(winner, CancellationToken.None)).Value!;
        Assert.AreEqual(winner.ManifestDigest, state.ManifestDigest);
        Assert.AreEqual(1L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_definition")} WHERE available"));

        async Task<string> TryApply(PostgreSqlManagementStore store, ManagementSchedulerOptions selected)
        {
            await using ILocalTransaction owner = await database.Factory.BeginAsync("management");
            try
            {
                await store.ApplySchedulerCatalogAsync(owner.Context, selected, CancellationToken.None);
                Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
                return "committed";
            }
            catch (ManagementBackendException error)
            {
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
                return error.Code;
            }
        }
    }

    [TestMethod]
    public async Task TrustedInspectOnlySourceDoesNotAuthorizeConfiguredTriggerCreation()
    {
        await using ManagementDatabaseFixture database = await ManagementDatabaseFixture.CreateAsync();
        var provider = new ManagementCapabilityDefinition(new("managed-a", "triggerProvider", "maintenance", "fixed-source", "1"),
            "Inspect-only installed source", ["inspect"], eventContract: new("fixed.event", 1), eventShape: new("object", false, []));
        ManagementSchedulerOptions selected = Deployment([provider]);
        ManagementSchedulerCatalogState before = await Apply(database, database.Store, selected);
        string application = (await database.Store.RegisterAsync(Owner("managed-a", "workload-a"), Id(), ManagementHostFixture.Request("fixed-source"))).Value!.ApplicationId;
        await using ILocalTransaction owner = await database.Factory.BeginAsync("management");
        SchedulerEffect refused = await database.Store.DecideSchedulerTriggerAsync(owner.Context,
            new(application, "*", true, new(1, Id(), new("Attempted configured source", provider.Key), "Inspect is not create authority")),
            new("user", "native-test", "operator"), selected, CancellationToken.None);
        Assert.AreEqual("management.scheduler.provider_unavailable", refused.RejectionCode);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        Assert.AreEqual(0L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_trigger")}"));
        Assert.AreEqual(before, (await database.Store.ReadSchedulerCatalogAsync(selected, CancellationToken.None)).Value);
    }

    [TestMethod]
    public async Task NativeDefinitionPagesApplyAWholeItemByteLimitBeforeTheCountLimitAndRetainProgress()
    {
        await using ManagementDatabaseFixture database = await ManagementDatabaseFixture.CreateAsync();
        ManagementConfigurationMember[] members = Enumerable.Range(0, 24)
            .Select(index => new ManagementConfigurationMember("F" + index.ToString("D2"), false, new("string", false))).ToArray();
        ManagementFormFieldHint[] fields = members.Select(member => new ManagementFormFieldHint("/" + member.Name,
            "text", member.Name, new string('x', 1600))).ToArray();
        ManagementCapabilityDefinition[] definitions = Enumerable.Range(0, 30).Select(index =>
            new ManagementCapabilityDefinition(new("managed-a", "job", "maintenance", "large-" + index.ToString("D2"), "1"),
                "Large passive definition", ["inspect"], configurationContract: new("large.settings", "1", new("object", false, members)),
                form: new(fields))).ToArray();
        ManagementSchedulerOptions selected = Deployment(definitions, 4L * 1024 * 1024);
        await Apply(database, database.Store, selected);
        string application = (await database.Store.RegisterAsync(Owner("managed-a", "workload-a"), Id(), ManagementHostFixture.Request("large-catalog"))).Value!.ApplicationId;
        ManagementStoreResult<IReadOnlyList<ManagementCapabilityDefinition>> first = await database.Store.ReadSchedulerDefinitionsAsync(application, null, null, 500, CancellationToken.None);
        Assert.IsTrue(first.IsKnownCommitted, first.Code);
        Assert.IsTrue(first.HasMore);
        Assert.IsGreaterThan(0, first.Value!.Count);
        Assert.IsLessThan(definitions.Length, first.Value.Count);
        string after = PostgreSqlManagementStore.SchedulerDefinitionPosition(first.Value[^1].Key);
        ManagementStoreResult<IReadOnlyList<ManagementCapabilityDefinition>> second = await database.Replica.ReadSchedulerDefinitionsAsync(application, null, after, 500, CancellationToken.None);
        Assert.IsTrue(second.IsKnownCommitted, second.Code);
        Assert.IsFalse(second.HasMore);
        CollectionAssert.AreEquivalent(definitions.Select(definition => definition.Key).ToArray(), first.Value.Concat(second.Value!).Select(definition => definition.Key).ToArray());
        Assert.IsTrue(first.Value.All(definition => definition.EncodedLength <= ManagementCapabilityLimits.MaximumDefinitionBytes));
        Assert.IsTrue(second.Value!.All(definition => definition.EncodedLength <= ManagementCapabilityLimits.MaximumDefinitionBytes));
    }

    internal static ManagementSchedulerOptions Deployment(IReadOnlyList<ManagementCapabilityDefinition> definitions, long quota = 1024 * 1024)
        => new(definitions, quota,
        [
            new("managed-a", "Development", new("managed-a", "Development", ManagementHostFixture.Issuer, "workload-a", "scheduler-fixture-a", "app-default")),
            new("managed-b", "Development", new("managed-b", "Development", ManagementHostFixture.Issuer, "workload-b", "scheduler-fixture-b", "app-default"))
        ]);

    internal static ManagementCapabilityDefinition Definition(string application, string scope, string id, string display = "Reconcile customers")
        => new(new(application, "job", scope, id, "1"), display, ["inspect"], categoryId: "maintenance");

    internal static async Task<ManagementSchedulerCatalogState> Apply(ManagementDatabaseFixture database,
        PostgreSqlManagementStore store, ManagementSchedulerOptions selected)
    {
        await using ILocalTransaction owner = await database.Factory.BeginAsync("management");
        ManagementSchedulerCatalogState state = await store.ApplySchedulerCatalogAsync(owner.Context, selected, CancellationToken.None);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return state;
    }

    private static ManagementRegistrationOwner Owner(string application, string subject)
        => new(application, "Development", ManagementHostFixture.Issuer, subject, new("notProvided"));

    private static string Id() => Guid.NewGuid().ToString("D");
}
