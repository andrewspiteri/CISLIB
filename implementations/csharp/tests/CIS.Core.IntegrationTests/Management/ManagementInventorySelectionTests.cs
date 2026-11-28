using System.Net;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Wire;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed class ManagementInventorySelectionTests
{
    [TestMethod]
    public async Task ExactInstanceInventoryReadReturnsTheCompleteSelectedReportAcrossReplicasAndRetainsOrdinaryPaging()
    {
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync();
        const string firstId = "00000000-0000-4000-8000-000000000001";
        const string selectedId = "ffffffff-ffff-4fff-8fff-ffffffffffff";
        HttpClient workload = fixture.Client("workload-a");
        await Register(workload, firstId, "first-reported-instance", "1.0.0");
        await Register(workload, selectedId, "selected-reported-instance", "2.4.2");
        ManagementInventorySnapshot first = ManagementPersistenceTests.Inventory("1", 1);
        ManagementInventorySnapshot complete = ManagementPersistenceTests.Inventory("7", 500);
        await Upload(workload, firstId, first);
        ManagementReportReceipt original = await Upload(workload, selectedId, complete);
        string path = "applications/" + fixture.ApplicationA + "/inventory";
        HttpClient reader = fixture.Client("reader", replica: 1);

        using HttpResponseMessage ordinary = await reader.GetAsync(path + "?pageSize=1");
        Assert.AreEqual(HttpStatusCode.OK, ordinary.StatusCode);
        ManagementPage<ManagementInventoryEntry> page = await ManagementServiceTests.Decode<ManagementPage<ManagementInventoryEntry>>(ordinary);
        Assert.AreEqual(firstId, page.Items.Single().RegistrationId);
        Assert.IsNotNull(page.NextCursor);

        using HttpResponseMessage exact = await reader.GetAsync(path + "?registrationId=" + selectedId);
        Assert.AreEqual(HttpStatusCode.OK, exact.StatusCode);
        Assert.IsTrue(exact.Headers.CacheControl?.NoStore == true);
        ManagementPage<ManagementInventoryEntry> selected = await ManagementServiceTests.Decode<ManagementPage<ManagementInventoryEntry>>(exact);
        Assert.IsNull(selected.NextCursor);
        ManagementInventoryEntry item = selected.Items.Single();
        Assert.AreEqual(selectedId, item.RegistrationId);
        Assert.AreEqual("2.4.2", item.ApplicationVersion);
        Assert.AreEqual(original.ReceivedAtUtc, item.ReceivedAtUtc);
        Assert.AreEqual(500, item.Inventory.Jobs.Count);
        CollectionAssert.AreEqual(ManagementWire.EncodeRequest(complete), ManagementWire.EncodeRequest(item.Inventory),
            "Selecting an instance returns its complete original report, never a truncated or first-page substitute.");

        using HttpResponseMessage continued = await reader.GetAsync(path + "?pageSize=1&cursor=" + Uri.EscapeDataString(page.NextCursor));
        Assert.AreEqual(HttpStatusCode.OK, continued.StatusCode);
        ManagementPage<ManagementInventoryEntry> next = await ManagementServiceTests.Decode<ManagementPage<ManagementInventoryEntry>>(continued);
        Assert.AreEqual(selectedId, next.Items.Single().RegistrationId);
        Assert.IsNull(next.NextCursor);

        using HttpResponseMessage closed = await workload.DeleteAsync("registrations/" + selectedId);
        Assert.AreEqual(HttpStatusCode.OK, closed.StatusCode);
        using HttpResponseMessage retained = await reader.GetAsync(path + "?registrationId=" + selectedId);
        Assert.AreEqual(HttpStatusCode.OK, retained.StatusCode);
        ManagementInventoryEntry historical = (await ManagementServiceTests.Decode<ManagementPage<ManagementInventoryEntry>>(retained)).Items.Single();
        Assert.AreEqual(item.RegistrationId, historical.RegistrationId);
        Assert.AreEqual(item.ReceivedAtUtc, historical.ReceivedAtUtc);
        CollectionAssert.AreEqual(ManagementWire.EncodeRequest(item.Inventory), ManagementWire.EncodeRequest(historical.Inventory));
    }

    [TestMethod]
    public async Task ExactInstanceInventoryReadEnforcesNativeApplicationAuthorityClosedQueriesAndWholeReportByteAdmission()
    {
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1);
        string selectedId = Guid.NewGuid().ToString("D");
        HttpClient workload = fixture.Client("workload-a");
        await Register(workload, selectedId, "selected-native-instance", "1.0.0");
        await Upload(workload, selectedId, ManagementPersistenceTests.Inventory("1", 3));
        await Upload(fixture.Client("workload-b"), fixture.RegistrationB, ManagementPersistenceTests.Inventory("1", 2));
        string path = "applications/" + fixture.ApplicationA + "/inventory";
        HttpClient reader = fixture.Client("reader");

        foreach (string registration in new[] { fixture.RegistrationB, fixture.RegistrationA, Guid.NewGuid().ToString("D") })
        {
            using HttpResponseMessage absent = await reader.GetAsync(path + "?registrationId=" + registration);
            Assert.AreEqual(HttpStatusCode.NotFound, absent.StatusCode);
            Assert.AreEqual("management.not_found", (await ManagementServiceTests.Decode<ManagementProblem>(absent)).Code);
        }
        using (HttpResponseMessage hidden = await reader.GetAsync("applications/" + fixture.ApplicationB + "/inventory?registrationId=" + fixture.RegistrationB))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, hidden.StatusCode);
        }
        using (HttpResponseMessage unauthenticated = await fixture.Client(subject: null).GetAsync(path + "?registrationId=" + selectedId))
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        }
        foreach (string query in new[]
        {
            "registrationId=invalid", "registrationId=00000000-0000-0000-0000-000000000000", "registrationId=",
            "registrationId=" + selectedId + "&registrationId=" + selectedId,
            "registrationId=" + selectedId + "&%72egistrationId=" + selectedId,
            "registrationId=" + selectedId + "&cursor=opaque", "registrationId=" + selectedId + "&pageSize=1",
            "registrationId=" + selectedId + "&unknown=value", "RegistrationId=" + selectedId, "registrationId=%C0%AF"
        })
        {
            using HttpResponseMessage invalid = await reader.GetAsync(path + "?" + query);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode, query);
        }

        ManagementStoreResult<IReadOnlyList<ManagementInventoryEntry>> bounded = await fixture.CreateSetupStore()
            .ReadInventoryAsync(fixture.ApplicationA, selectedId, 1);
        Assert.AreEqual("management.response_too_large", bounded.Code);
        Assert.IsNull(bounded.Value, "Byte refusal returns no partial report.");
        ManagementStoreResult<IReadOnlyList<ManagementInventoryEntry>> complete = await fixture.CreateSetupStore()
            .ReadInventoryAsync(fixture.ApplicationA, selectedId, fixture.Options.Persistence.WireLimits.MaximumInventoryResponseBytes);
        Assert.IsTrue(complete.IsKnownCommitted, complete.Code);
        Assert.AreEqual(selectedId, complete.Value!.Single().RegistrationId);
        Assert.IsFalse(complete.HasMore);
    }

    private static async Task Register(HttpClient workload, string registrationId, string label, string applicationVersion)
    {
        using HttpResponseMessage response = await ManagementServiceTests.Put(workload, "registrations/" + registrationId,
            ManagementHostFixture.Request(label) with
            {
                ApplicationVersion = applicationVersion
            });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<ManagementReportReceipt> Upload(HttpClient workload, string registrationId, ManagementInventorySnapshot report)
    {
        using HttpResponseMessage response = await ManagementServiceTests.Put(workload, "registrations/" + registrationId + "/inventory", report);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        return await ManagementServiceTests.Decode<ManagementReportReceipt>(response);
    }
}
