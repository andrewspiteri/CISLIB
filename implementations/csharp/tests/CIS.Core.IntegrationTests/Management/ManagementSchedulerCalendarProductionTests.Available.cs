using System.Net;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerCalendarProductionTests
{
    [TestMethod]
    public async Task NativeManagementCalendarPublicationIsDiscoverableFromAnotherApplicationWithoutCopyingItsProviderOrSource()
    {
        CalendarSetup setup = await CalendarSetupAsync(dueAfterSeconds: 3600);
        await using ManagementHostFixture fixture = setup.Fixture;
        HttpClient editor = fixture.Client("operator-a");
        string consumer = "applications/" + fixture.ApplicationA;
        using (HttpResponseMessage hidden = await editor.GetAsync("applications/" + setup.SourceApplicationId))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, hidden.StatusCode, "The actual Management publisher needs no application-list grant.");
        }
        ManagementPage<ManagementSchedulerTriggerProviderChoice> providers = await AvailableCalendarGet<ManagementSchedulerTriggerProviderChoice>(editor,
            consumer + "/scheduler/available-trigger-providers");
        Assert.HasCount(1, providers.Items);
        Assert.AreEqual(setup.SourceApplicationId, providers.Items[0].ApplicationId);
        Assert.AreEqual(ManagementSchedulerCalendarProvider.Key, providers.Items[0].Definition.Key);
        Assert.IsNotNull(providers.Items[0].Definition.ConfigurationContract);
        ManagementPage<ManagementSchedulerTrigger> triggers = await AvailableCalendarGet<ManagementSchedulerTrigger>(editor,
            consumer + "/scheduler/available-triggers");
        Assert.HasCount(1, triggers.Items);
        Assert.AreEqual(setup.SourceApplicationId, triggers.Items[0].ApplicationId);
        Assert.AreEqual(setup.TriggerId, triggers.Items[0].TriggerId);
        Assert.AreEqual(ManagementSchedulerCalendarProvider.Key, triggers.Items[0].Definition.Provider);
        Assert.AreNotEqual(fixture.ApplicationA, triggers.Items[0].ApplicationId);
        ManagementPage<ManagementCapabilityDefinition> owned = await AvailableCalendarGet<ManagementCapabilityDefinition>(editor,
            consumer + "/capability-definitions?kind=triggerProvider");
        Assert.IsEmpty(owned.Items, "The consumer's owner catalog must not gain a copied Calendar definition.");
        using var content = new ByteArrayContent(ManagementSchedulerWire.EncodeRequest(new ManagementSchedulerTaskPreviewCommand(1, setup.Task.Definition)));
        content.Headers.ContentType = new("application/json");
        using HttpResponseMessage preview = await editor.PostAsync(consumer + "/scheduler/tasks/preview", content);
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode, await preview.Content.ReadAsStringAsync());
        ManagementSchedulerTaskPreview result = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerTaskPreview>(await preview.Content.ReadAsByteArrayAsync())!;
        Assert.IsTrue(result.Valid, string.Join(',', result.Issues.Select(issue => issue.Code)));
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_run"));
    }

    private static async Task<ManagementPage<T>> AvailableCalendarGet<T>(HttpClient client, string path) where T : class
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return ManagementSchedulerWire.DecodeResponse<ManagementPage<T>>(await response.Content.ReadAsByteArrayAsync())!;
    }
}
