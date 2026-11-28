using System.Net;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeParticipationRetainsExplicitVersionsAndSeparatesTrustedAgreementPresenceFreshnessAndAuthority()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy, policy.Grants.Concat(AdmissionGrants())
            .Append(Grant("operator-a", SchedulerAuthority.DefinitionsRead, "management.application"))
            .Append(Grant("operator-a", "management.applications.read", "management.application")).ToArray()));
        HttpClient reader = fixture.Client("operator-a", 2);
        string definitionDigest = (await HistoryStoreStrings(fixture,
            $"SELECT encode(digest,'hex') FROM {AdmissionLimitTable(fixture, "scheduler_definition")} WHERE key_text='{PostgreSqlManagementStore.SchedulerDefinitionPosition(JobKey).Replace("'", "''", StringComparison.Ordinal)}'")).Single();
        long definitionsBefore = await Rows(fixture, "scheduler_definition");
        string matched = await ParticipationRegister(fixture, "workload-a", "exact-version-matched");
        string conflict = await ParticipationRegister(fixture, "workload-a", "exact-version-conflict");
        string unknown = await ParticipationRegister(fixture, "workload-a", "exact-version-unknown");
        string unregistered = await ParticipationRegister(fixture, "workload-a", "different-version");
        string legacy = await ParticipationRegister(fixture, "workload-a", "legacy-name-without-version");
        using (HttpResponseMessage report = await ParticipationInventory(fixture.Client("workload-a"), legacy,
            new("1", Timestamp(), [], [new(JobKey.ExecutionScope, "legacy", "Legacy category")],
                [new(JobKey.ExecutionScope, JobKey.DefinitionId, "legacy", "An equal name supplies no version", ["scheduled"])])))
        {
            Assert.AreEqual(HttpStatusCode.OK, report.StatusCode, await report.Content.ReadAsStringAsync());
        }
        var build = new ManagementWorkerBuildReference("1.0.0", "reported-registered-build", "reported-registered-handler");
        await ParticipationPublish(fixture.Client("workload-a"), matched,
            [new(JobKey, "available", build: build, definitionDigest: definitionDigest)]);
        await ParticipationPublish(fixture.Client("workload-a"), conflict,
            [new(JobKey, "unavailable", draining: true, build: build, definitionDigest: new('a', 64))]);
        await ParticipationPublish(fixture.Client("workload-a"), unknown, [new(JobKey, "futureAvailability")]);
        var otherVersion = new ManagementCapabilityKey(JobKey.OwnerApplication, JobKey.Kind, JobKey.ExecutionScope, JobKey.DefinitionId, "2");
        await ParticipationPublish(fixture.Client("workload-a"), unregistered, [new(otherVersion, "available", build: build)]);
        // Age only the inventory receipt. Fresh registration presence is a separate fact.
        await HistoryStoreSql(fixture, $"UPDATE {AdmissionLimitTable(fixture, "management_registration")} SET inventory_received_at=clock_timestamp()-interval '5 minutes' WHERE registration_id='{unknown}'::uuid");
        string query = "applications/" + fixture.ApplicationA + "/capability-participation?kind=job&executionScope=" + JobKey.ExecutionScope
            + "&definitionId=" + JobKey.DefinitionId + "&definitionVersion=1&pageSize=1";
        var observations = new List<ManagementCapabilityParticipation>();
        string? cursor = null;
        do
        {
            ManagementPage<ManagementCapabilityParticipation> page = await HistoryGet<ManagementPage<ManagementCapabilityParticipation>>(reader,
                query + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            observations.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.HasCount(3, observations);
        Assert.IsFalse(observations.Any(item => item.RegistrationId == legacy), "Legacy Job names cannot invent a five-part reported key.");
        Assert.IsTrue(observations.All(item => item.Key == JobKey));
        Assert.AreEqual("matched", observations.Single(item => item.RegistrationId == matched).DefinitionState);
        Assert.AreEqual(build, observations.Single(item => item.RegistrationId == matched).Build);
        ManagementCapabilityParticipation conflicting = observations.Single(item => item.RegistrationId == conflict);
        Assert.AreEqual("conflict", conflicting.DefinitionState);
        Assert.IsTrue(conflicting.Draining);
        Assert.AreEqual(new string('a', 64), conflicting.ReportedDefinitionDigest);
        ManagementCapabilityParticipation legacyUnknown = observations.Single(item => item.RegistrationId == unknown);
        Assert.AreEqual("unknown", legacyUnknown.DefinitionState);
        Assert.AreEqual("active", legacyUnknown.Presence);
        Assert.AreEqual("stale", legacyUnknown.ObservationState);
        Assert.AreEqual("futureAvailability", legacyUnknown.Availability);
        Assert.IsFalse(legacyUnknown.KnownAvailability.IsKnown);
        Assert.IsNull(legacyUnknown.ReportedDefinitionDigest);
        ManagementPage<ManagementCapabilityParticipation> version2 = await HistoryGet<ManagementPage<ManagementCapabilityParticipation>>(reader,
            query.Replace("definitionVersion=1", "definitionVersion=2", StringComparison.Ordinal));
        Assert.HasCount(1, version2.Items);
        Assert.AreEqual(otherVersion, version2.Items[0].Key);
        Assert.AreEqual("unregistered", version2.Items[0].DefinitionState);
        Assert.AreEqual(definitionsBefore, await Rows(fixture, "scheduler_definition"), "Reports cannot install or alter trusted definitions.");
        ManagementPage<ManagementCapabilityParticipation> absent = await HistoryGet<ManagementPage<ManagementCapabilityParticipation>>(reader,
            query.Replace("definitionVersion=1", "definitionVersion=3", StringComparison.Ordinal));
        Assert.IsEmpty(absent.Items);
        Assert.IsNull(absent.NextCursor);
        string originalInventory = (await HistoryStoreStrings(fixture,
            $"SELECT encode(inventory_body,'hex') FROM {AdmissionLimitTable(fixture, "management_registration")} WHERE registration_id='{matched}'::uuid")).Single();
        using (HttpResponseMessage rejected = await ParticipationInventory(fixture.Client("workload-a"), matched,
            new("2", Timestamp(), [], [], [])
            {
                Capabilities = [new(ProviderKey, "available")]
            }))
        {
            Assert.IsFalse(rejected.IsSuccessStatusCode);
        }
        Assert.AreEqual(originalInventory, (await HistoryStoreStrings(fixture,
            $"SELECT encode(inventory_body,'hex') FROM {AdmissionLimitTable(fixture, "management_registration")} WHERE registration_id='{matched}'::uuid")).Single());
        using (HttpResponseMessage denied = await fixture.Client("operator-b").GetAsync(query))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.IsFalse((await denied.Content.ReadAsStringAsync()).Contains(matched, StringComparison.Ordinal));
        }
        ManagementPage<ManagementCapabilityParticipation> first = await HistoryGet<ManagementPage<ManagementCapabilityParticipation>>(reader, query);
        Assert.IsNotNull(first.NextCursor);
        using HttpResponseMessage crossed = await reader.GetAsync(query.Replace("definitionVersion=1", "definitionVersion=2", StringComparison.Ordinal)
            + "&cursor=" + Uri.EscapeDataString(first.NextCursor));
        Assert.AreEqual(HttpStatusCode.BadRequest, crossed.StatusCode);
    }

    private static async Task<string> ParticipationRegister(ManagementHostFixture fixture, string subject, string label)
    {
        string id = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(HttpMethod.Put, "registrations/" + id)
        {
            Content = new ByteArrayContent(ManagementWire.EncodeRequest(ManagementHostFixture.Request(label)))
        };
        request.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage response = await fixture.Client(subject).SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return id;
    }

    private static async Task ParticipationPublish(HttpClient client, string registration, IReadOnlyList<ManagementCapabilityInventory> capabilities)
    {
        using HttpResponseMessage response = await ParticipationInventory(client, registration,
            new("1", Timestamp(), [], [], [])
            {
                Capabilities = capabilities
            });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> ParticipationInventory(HttpClient client, string registration, ManagementInventorySnapshot inventory)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registration + "/inventory")
        {
            Content = new ByteArrayContent(ManagementWire.EncodeRequest(inventory))
        };
        request.Content.Headers.ContentType = new("application/json");
        return await client.SendAsync(request);
    }
}
