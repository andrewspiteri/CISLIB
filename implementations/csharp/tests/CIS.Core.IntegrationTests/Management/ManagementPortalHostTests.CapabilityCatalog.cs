using System.Data.Common;
using System.Net;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementPortalHostTests
{
    [TestMethod]
    public async Task ActualTrustedCatalogInspectionUsesIndependentExactVersionReportsAndExistingProtectedFeaturePanels()
        => await RunFixtureAsync(browser: true, capabilityCatalog: true);

    private sealed record PortalCapabilitySeed(string JobName, ManagementCapabilityKey Key, string ProviderName,
        IReadOnlyList<string> ParticipationLabels, int ParticipationCount);

    private static ManagementSchedulerOptions PortalCapabilityDeployment()
    {
        var shape = new ManagementConfigurationShape("object", false, [new("InvoiceId", true, new("string", false))]);
        return new(
        [
            new(new("managed-a", "job", "billing", "invoice.reconcile", "1"), "Invoice reconciliation", ["inspect"],
                description: "Trusted immutable invoice reconciliation description.", inputContract: new("invoice.input", 1), inputShape: shape),
            new(new("managed-a", "triggerProvider", "billing", "invoice.published", "1"), "Published invoice events", ["inspect"],
                description: "Trusted immutable invoice source description.", eventContract: new("invoice.event", 1), eventShape: shape)
        ], 8L * 1024 * 1024, []);
    }

    private static async Task<PortalCapabilitySeed> SeedPortalCapabilitiesAsync(ManagementHostFixture fixture)
    {
        ManagementSchedulerOptions selected = fixture.Options.Scheduler!;
        ManagementCapabilityDefinition job = selected.Definitions.Single(item => item.Key.Kind == "job");
        ManagementCapabilityDefinition provider = selected.Definitions.Single(item => item.Key.Kind == "triggerProvider");
        string definitionDigest;
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            await fixture.CreateSetupStore().ApplySchedulerCatalogAsync(owner.Context, selected, CancellationToken.None);
            definitionDigest = await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using DbCommand read = ManagementSql.Command(connection, transaction,
                    $"SELECT digest FROM {ManagementSql.Table(fixture.Options.Persistence.Schema, "scheduler_definition")} WHERE key_text=@key",
                    ("key", PostgreSqlManagementStore.SchedulerDefinitionPosition(job.Key)));
                return Convert.ToHexStringLower((byte[])(await read.ExecuteScalarAsync(token))!);
            }, CancellationToken.None);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        HttpClient workload = fixture.Client("workload-a");
        // These controlled native reports exercise the real projection/portal. They make
        // no handler/build/worker-entry claim; actual installed binding capture is WORK-162.
        for (int index = 0; index < 26; index++)
        {
            string registration = Guid.NewGuid().ToString("D");
            using (HttpResponseMessage accepted = await ManagementServiceTests.Put(workload, "registrations/" + registration,
                ManagementHostFixture.Request("catalog-observation-" + index)))
            {
                Assert.AreEqual(HttpStatusCode.OK, accepted.StatusCode);
            }
            string? digest = index == 0 ? new string('a', 64) : index == 1 ? null : definitionDigest;
            var inventory = new ManagementInventorySnapshot("1", DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                System.Globalization.CultureInfo.InvariantCulture), [], [], [])
            {
                Capabilities = [new(job.Key, index == 2 ? "unknown" : "available", definitionDigest: digest)]
            };
            using HttpResponseMessage reported = await ManagementServiceTests.Put(workload, "registrations/" + registration + "/inventory", inventory);
            Assert.AreEqual(HttpStatusCode.OK, reported.StatusCode, await reported.Content.ReadAsStringAsync());
        }
        return new(job.DisplayName, job.Key, provider.DisplayName, [], 26);
    }
}
