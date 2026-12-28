using System.Net;
using System.Text;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeAvailableSourcesUseExactCrossApplicationGrantsWithoutPublisherApplicationVisibilityAndRetainFanout()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask first = await AddTask(fixture, setup);
        ManagementSchedulerTask second = await AddTask(fixture, setup);
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                HistoryGrant("operator-b", SchedulerAuthority.DefinitionsRead, "management.application", fixture.ApplicationA),
                HistoryGrant("operator-b", SchedulerAuthority.Preview, "management.application", fixture.ApplicationA),
                HistoryGrant("operator-b", SchedulerAuthority.TriggerRead, SchedulerAuthority.TriggerResource,
                    SchedulerAuthority.Resource(fixture.ApplicationB, setup.TriggerId))
            }).ToArray()));
        HttpClient reader = fixture.Client("operator-b", 2);
        using (HttpResponseMessage hidden = await reader.GetAsync("applications/" + fixture.ApplicationB))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, hidden.StatusCode, "Source-read permission does not disclose the publisher application record.");
        }
        string consumer = "applications/" + fixture.ApplicationA + "/scheduler/";
        ManagementPage<ManagementSchedulerTrigger> sources = await HistoryGet<ManagementPage<ManagementSchedulerTrigger>>(reader,
            consumer + "available-triggers");
        Assert.HasCount(1, sources.Items);
        Assert.AreEqual(fixture.ApplicationB, sources.Items[0].ApplicationId);
        Assert.AreEqual(setup.TriggerId, sources.Items[0].TriggerId);
        Assert.IsNull(sources.NextCursor);
        Assert.IsTrue(sources.Items[0].Actions!.All(action => !action.Allowed), "Discovery grants no publisher edit/recovery authority.");
        ManagementPage<ManagementSchedulerTriggerProviderChoice> noProviderGrant =
            await HistoryGet<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(reader, consumer + "available-trigger-providers");
        Assert.IsEmpty(noProviderGrant.Items, "A source grant does not imply publisher definition-read permission.");
        using (HttpResponseMessage previewResponse = await SchedulerAdminRequest(reader, HttpMethod.Post,
            consumer + "tasks/preview", new ManagementSchedulerTaskPreviewCommand(1, first.Definition)))
        {
            Assert.IsTrue((await HistoryDecode<ManagementSchedulerTaskPreview>(previewResponse)).Valid,
                "The discovered cross-application reference must pass actual native association checks.");
        }
        using (HttpResponseMessage accepted = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"published cross-application event\"}")))
        {
            await Receipt(accepted);
        }
        ManagementSchedulerRunCapsule[] captured = await Capsules(fixture);
        CollectionAssert.AreEquivalent(new[] { first.TaskId, second.TaskId }, captured.Select(item => item.TaskId).ToArray());
        Assert.IsTrue(captured.All(item => item.Producer.Subject == "workload-b" && item.ExecutionIdentity.Subject == "workload-a"));
        Assert.AreEqual(2L, await Rows(fixture, "scheduler_run"));

        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                HistoryGrant("operator-b", SchedulerAuthority.DefinitionsRead, "management.application", fixture.ApplicationA),
                HistoryGrant("operator-b", SchedulerAuthority.Preview, "management.application", fixture.ApplicationA)
            }).ToArray()));
        HttpClient withoutSource = fixture.Client("operator-b", 3);
        Assert.IsEmpty((await HistoryGet<ManagementPage<ManagementSchedulerTrigger>>(withoutSource,
            consumer + "available-triggers")).Items);
        foreach (string suffix in new[] { "available-triggers", "available-trigger-providers" })
        {
            using HttpResponseMessage noConsumer = await withoutSource.GetAsync("applications/" + fixture.ApplicationB + "/scheduler/" + suffix);
            Assert.AreEqual(HttpStatusCode.NotFound, noConsumer.StatusCode);
        }
        using (HttpResponseMessage deniedPreview = await SchedulerAdminRequest(withoutSource, HttpMethod.Post,
            consumer + "tasks/preview", new ManagementSchedulerTaskPreviewCommand(1, first.Definition)))
        {
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, deniedPreview.StatusCode, "Discovery is not an association authorization bypass.");
            StringAssert.Contains(await deniedPreview.Content.ReadAsStringAsync(), "management.scheduler.association_denied");
        }
        Assert.AreEqual(2L, await Rows(fixture, "scheduler_run"), "Discovery and refused previews create no additional business work.");
    }

    [TestMethod]
    public async Task NativeAvailablePagesRetainDuplicateTriggerIdsAcrossPublishersAndBindConsumerActorEnvironmentAndPageSize()
    {
        ManagementSchedulerOptions original = Deployment();
        ManagementCapabilityDefinition source = original.Definitions.Single(item => item.Key == ProviderKey);
        var providerA = new ManagementCapabilityDefinition(new("managed-a", ProviderKey.Kind, ProviderKey.ExecutionScope,
            ProviderKey.DefinitionId, ProviderKey.DefinitionVersion), "Second real publisher",
            source.SupportedOperations, configurationContract: source.ConfigurationContract, eventContract: source.EventContract, eventShape: source.EventShape);
        ManagementSchedulerOptions selected = ManagementSchedulerPersistenceTests.Deployment([.. original.Definitions, providerA], 16L * 1024 * 1024);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await Effect(fixture, context => setup.Store.DecideSchedulerTriggerAsync(context,
            new(fixture.ApplicationA, "*", true, new(1, setup.TriggerId,
                new("Distinct publisher, same trigger UUID", providerA.Key, setup.JobSettings), "Keep publisher identity")),
            Editor, selected, CancellationToken.None));
        string hiddenId = Guid.NewGuid().ToString("D");
        await Effect(fixture, context => setup.Store.DecideSchedulerTriggerAsync(context,
            new(fixture.ApplicationB, "*", true, new(1, hiddenId,
                new("Hidden ungranted source", ProviderKey, setup.TriggerSettings), "Retain exact source authority")),
            Editor, selected, CancellationToken.None));
        string foreign = Guid.NewGuid().ToString("D");
        await using (var insert = fixture.Source.CreateCommand($"""
            INSERT INTO "{fixture.Options.Persistence.Schema}".management_application(application_id,application,environment,display_name)
                VALUES(@id,'managed-b','Other environment','Same publisher in a different environment')
            """))
        {
            insert.Parameters.AddWithValue("id", Guid.Parse(foreign));
            await insert.ExecuteNonQueryAsync();
        }
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Concat(new[] { fixture.ApplicationA, fixture.ApplicationB, foreign }
                .Select(app => HistoryGrant("operator-b", SchedulerAuthority.DefinitionsRead, "management.application", app)))
                .Concat(new[] { fixture.ApplicationA, fixture.ApplicationB }.Select(app => HistoryGrant("operator-b", SchedulerAuthority.TriggerRead,
                    SchedulerAuthority.TriggerResource, SchedulerAuthority.Resource(app, setup.TriggerId)))).ToArray()));
        HttpClient reader = fixture.Client("operator-b", 2);
        string prefix = "applications/" + fixture.ApplicationA + "/scheduler/";
        string path = prefix + "available-triggers?pageSize=1";
        ManagementPage<ManagementSchedulerTrigger> first = await HistoryGet<ManagementPage<ManagementSchedulerTrigger>>(reader, path);
        Assert.HasCount(1, first.Items);
        Assert.IsNotNull(first.NextCursor);
        string raw = first.NextCursor.Split('.')[0].Replace('-', '+').Replace('_', '/');
        string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(raw.PadRight((raw.Length + 3) / 4 * 4, '=')));
        Assert.IsFalse(decoded.Contains(hiddenId, StringComparison.Ordinal), "Only a disclosed source tuple may become the public continuation position.");
        ManagementPage<ManagementSchedulerTrigger> second = await HistoryGet<ManagementPage<ManagementSchedulerTrigger>>(reader,
            path + "&cursor=" + Uri.EscapeDataString(first.NextCursor));
        Assert.HasCount(1, second.Items);
        Assert.IsNull(second.NextCursor);
        CollectionAssert.AreEquivalent(new[] { fixture.ApplicationA, fixture.ApplicationB },
            first.Items.Concat(second.Items).Select(item => item.ApplicationId).ToArray());
        Assert.IsTrue(first.Items.Concat(second.Items).All(item => item.TriggerId == setup.TriggerId));
        Assert.IsTrue(first.Items.Concat(second.Items).Any(item => item.State == "disabled"), "Discovery preserves truthful owner-list states.");
        string cursor = "&cursor=" + Uri.EscapeDataString(first.NextCursor);
        foreach (string invalid in new[]
        {
            path.Replace("pageSize=1", "pageSize=2", StringComparison.Ordinal) + cursor,
            path.Replace(fixture.ApplicationA, fixture.ApplicationB, StringComparison.Ordinal) + cursor,
            path.Replace(fixture.ApplicationA, foreign, StringComparison.Ordinal) + cursor,
            prefix + "available-trigger-providers?pageSize=1" + cursor,
            path + "&pageSize=1",
            path + "&environment=Other"
        })
        {
            using HttpResponseMessage invalidPage = await reader.GetAsync(invalid);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidPage.StatusCode, invalid);
        }
        using (HttpResponseMessage wrongActor = await fixture.Client("operator-a", 2).GetAsync(path + cursor))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, wrongActor.StatusCode);
        }
        Assert.IsEmpty((await HistoryGet<ManagementPage<ManagementSchedulerTrigger>>(reader,
            "applications/" + foreign + "/scheduler/available-triggers")).Items);

        string providerPath = prefix + "available-trigger-providers?pageSize=1";
        ManagementPage<ManagementSchedulerTriggerProviderChoice> providerFirst =
            await HistoryGet<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(reader, providerPath);
        Assert.HasCount(1, providerFirst.Items);
        Assert.IsNotNull(providerFirst.NextCursor);
        ManagementPage<ManagementSchedulerTriggerProviderChoice> providerSecond =
            await HistoryGet<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(reader,
                providerPath + "&cursor=" + Uri.EscapeDataString(providerFirst.NextCursor));
        Assert.HasCount(1, providerSecond.Items);
        Assert.IsNull(providerSecond.NextCursor);
        foreach (string invalid in new[]
        {
            providerPath.Replace("pageSize=1", "pageSize=2", StringComparison.Ordinal),
            providerPath.Replace(fixture.ApplicationA, foreign, StringComparison.Ordinal),
            path
        })
        {
            using HttpResponseMessage invalidPage = await reader.GetAsync(invalid + "&cursor=" + Uri.EscapeDataString(providerFirst.NextCursor));
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidPage.StatusCode, invalid);
        }
        CollectionAssert.AreEquivalent(new[] { fixture.ApplicationA, fixture.ApplicationB },
            providerFirst.Items.Concat(providerSecond.Items).Select(item => item.ApplicationId).ToArray());
        CollectionAssert.AreEquivalent(new[] { providerA.Key, ProviderKey },
            providerFirst.Items.Concat(providerSecond.Items).Select(item => item.Definition.Key).ToArray());
        Assert.IsFalse(providerFirst.Items.Concat(providerSecond.Items).Any(item => item.ApplicationId == foreign));
        ManagementPage<ManagementSchedulerTriggerProviderChoice> foreignProviders =
            await HistoryGet<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(reader,
                "applications/" + foreign + "/scheduler/available-trigger-providers");
        Assert.HasCount(1, foreignProviders.Items);
        Assert.AreEqual(foreign, foreignProviders.Items[0].ApplicationId);
        Assert.AreEqual(ProviderKey, foreignProviders.Items[0].Definition.Key);
    }

    [TestMethod]
    public async Task NativeAvailableProviderPagesBoundWholeDefinitionsAndRefuseAmbiguousImmutablePositions()
    {
        ManagementConfigurationMember[] members = Enumerable.Range(0, 24)
            .Select(index => new ManagementConfigurationMember("F" + index.ToString("D2"), false, new("string", false))).ToArray();
        ManagementFormFieldHint[] fields = members.Select(member => new ManagementFormFieldHint("/" + member.Name,
            "text", member.Name, new string('x', 1600))).ToArray();
        ManagementCapabilityDefinition[] definitions = Enumerable.Range(0, 30).Select(index =>
            new ManagementCapabilityDefinition(new(ProviderKey.OwnerApplication, ProviderKey.Kind, new string('\u6f22', 85) + "x",
                "large-" + index.ToString("D2"), ProviderKey.DefinitionVersion),
                "Whole published provider", ["inspect", "createConfigured"], configurationContract: new("large.settings", "1", new("object", false, members)),
                eventContract: EventContract, eventShape: new("object", false, [new("Value", true, new("string", false))]),
                form: new(fields))).ToArray();
        ManagementSchedulerOptions selected = ManagementSchedulerPersistenceTests.Deployment(definitions, 16L * 1024 * 1024);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        // Installation uses the actual immutable Scheduler catalog. These passive definitions
        // deliberately instantiate no configured source or producer.
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Concat(new[] { fixture.ApplicationA, fixture.ApplicationB }
                .Select(app => HistoryGrant("operator-b", SchedulerAuthority.DefinitionsRead, "management.application", app))).ToArray()));
        string path = "applications/" + fixture.ApplicationA + "/scheduler/available-trigger-providers?pageSize=500";
        HttpClient reader = fixture.Client("operator-b");
        var all = new List<ManagementSchedulerTriggerProviderChoice>();
        string? cursor = null;
        int pages = 0;
        do
        {
            using HttpResponseMessage response = await reader.GetAsync(path + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            byte[] bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.IsLessThanOrEqualTo(selected.WireLimits.MaximumBodyBytes, bytes.Length);
            ManagementPage<ManagementSchedulerTriggerProviderChoice> page = ManagementSchedulerWire.DecodeResponse<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(bytes)!;
            Assert.IsNotEmpty(page.Items);
            Assert.IsLessThan(definitions.Length, page.Items.Count, "The whole-body byte bound must stop before the requested count.");
            all.AddRange(page.Items);
            cursor = page.NextCursor;
            Assert.IsTrue(cursor is null || cursor.Length <= 2048, "A valid maximum-length Unicode identity must fit the existing signed cursor bound.");
            Assert.IsTrue(++pages <= definitions.Length, "A bounded provider continuation must make progress.");
        }
        while (cursor is not null);
        Assert.IsGreaterThan(1, pages);
        CollectionAssert.AreEquivalent(definitions.Select(item => item.Key).ToArray(), all.Select(item => item.Definition.Key).ToArray());
        Assert.IsTrue(all.All(item => item.ApplicationId == fixture.ApplicationB && item.Definition.Form!.Fields.Count == fields.Length));
        await using (var corrupt = fixture.Source.CreateCommand($"""
            UPDATE "{fixture.Options.Persistence.Schema}".scheduler_definition SET digest=(
                SELECT digest FROM "{fixture.Options.Persistence.Schema}".scheduler_definition WHERE definition_id='large-00')
                WHERE definition_id='large-01'
            """))
        {
            await corrupt.ExecuteNonQueryAsync();
        }
        using HttpResponseMessage refused = await reader.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "management.scheduler.definition_integrity");
    }
}
