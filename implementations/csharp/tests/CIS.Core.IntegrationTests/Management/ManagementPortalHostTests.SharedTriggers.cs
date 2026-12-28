using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Wire;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementPortalHostTests
{
    private static async Task VerifyPortalForeignPublisherAsync(ManagementHostFixture fixture,
        PortalSchedulerCalendarSeed seed, JsonElement proof, RSA signing, string issuer)
    {
        string taskId = proof.GetProperty("foreignTaskId").GetString()!;
        Assert.IsTrue(Guid.TryParseExact(taskId, "D", out _));

        ManagementSchedulerTask task = (await fixture.CreateSetupStore().ReadSchedulerTaskAsync(
            fixture.ApplicationA, taskId, CancellationToken.None)).Value!;
        Assert.AreEqual(fixture.ApplicationA, task.ApplicationId);
        Assert.AreEqual(seed.ForeignTriggerApplicationId, task.Definition.Trigger.ApplicationId);
        Assert.AreEqual(seed.ForeignTriggerId, task.Definition.Trigger.TriggerId);
        Assert.AreEqual(seed.Job, task.Definition.Job);
        Assert.AreEqual(proof.GetProperty("jobReleaseId").GetString(), task.Definition.JobConfiguration.ReleaseId);
        Assert.AreEqual(task.DesiredRevision, task.ActiveRevision);
        Assert.AreEqual("active", task.State);
        Assert.IsNotNull(task.ActiveSnapshot);
        Assert.AreEqual(task.Definition.JobConfiguration.ReleaseId, task.ActiveSnapshot.Definition.JobConfiguration.ReleaseId);

        HttpClient publisher = fixture.Client(subject: null, replica: fixture.Origins.Count - 1,
            explicitToken: PortalSchedulerWorkloadToken(signing, issuer, source: true));
        HttpClient consumer = fixture.Client(subject: null, replica: fixture.Origins.Count - 1,
            explicitToken: LookupToken(signing, issuer, OperatorA));
        string eventPath = "applications/" + seed.ForeignTriggerApplicationId + "/scheduler/triggers/" + seed.ForeignTriggerId + "/events";
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"),
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
            PortalForeignEventContract, "{\"Reason\":\"A different application published this catalogue event\"}");

        ManagementSchedulerEventReceipt first = await SubmitForeignOccurrenceAsync(publisher, eventPath, occurrence);
        Assert.AreEqual("accepted", first.Disposition);
        Assert.AreEqual(seed.ForeignTriggerApplicationId, first.ApplicationId);
        Assert.AreEqual(seed.ForeignTriggerId, first.TriggerId);
        Assert.IsNull(first.RunIds, "Publishing does not disclose another application's run identities.");
        Assert.IsNull(first.RunCount, "Publishing does not grant consumer history authority.");

        string runsPath = "applications/" + fixture.ApplicationA + "/scheduler/runs?taskId=" + taskId + "&pageSize=25";
        ManagementPage<ManagementSchedulerRun> page = await ReadForeignConsumerHistoryAsync<ManagementPage<ManagementSchedulerRun>>(consumer, runsPath);
        Assert.HasCount(1, page.Items);
        ManagementSchedulerRun run = page.Items[0];
        Assert.AreEqual(fixture.ApplicationA, run.ApplicationId);
        Assert.AreEqual(occurrence.EventId, run.EventId);
        Assert.AreEqual(taskId, run.TaskId);
        Assert.AreEqual(new ManagementSchedulerTriggerReference(seed.ForeignTriggerApplicationId, seed.ForeignTriggerId), run.Trigger);
        Assert.AreEqual(seed.Job, run.Job);
        Assert.AreEqual("pending", run.State, "The UI fixture admits a real run without inventing a business worker.");

        ManagementSchedulerRunDetail detail = await ReadForeignConsumerHistoryAsync<ManagementSchedulerRunDetail>(consumer,
            "applications/" + fixture.ApplicationA + "/scheduler/runs/" + run.RunId);
        Assert.AreEqual("allowed", detail.CapturedContentAccess);
        Assert.IsNotNull(detail.Capsule);
        Assert.AreEqual("managed-b", detail.Capsule.Producer.Application);
        Assert.AreEqual(SchedulerWorkloadB, detail.Capsule.Producer.Subject);
        Assert.AreEqual(issuer, detail.Capsule.Producer.Issuer);
        Assert.AreEqual("managed-a", detail.Capsule.ExecutionIdentity.Application);
        Assert.AreEqual(SchedulerWorkloadA, detail.Capsule.ExecutionIdentity.Subject);
        Assert.AreEqual(task.Definition.JobConfiguration.ReleaseId, detail.Capsule.JobSettings.Selection.ReleaseId);

        using JsonDocument input = JsonDocument.Parse(detail.Capsule.InputEnvelopeJson);
        Assert.AreEqual("A different application published this catalogue event", input.RootElement.GetProperty("payload").GetProperty("Reason").GetString());

        using JsonDocument settings = JsonDocument.Parse(detail.Capsule.JobSettings.PayloadJson);
        Assert.AreEqual(45, settings.RootElement.GetProperty("ExecutionTimeoutSeconds").GetInt32());

        ManagementSchedulerEventReceipt replay = await SubmitForeignOccurrenceAsync(publisher, eventPath, occurrence);
        Assert.AreEqual("replayed", replay.Disposition);
        Assert.IsNull(replay.RunIds);
        Assert.IsNull(replay.RunCount);
        ManagementPage<ManagementSchedulerRun> unchanged = await ReadForeignConsumerHistoryAsync<ManagementPage<ManagementSchedulerRun>>(consumer, runsPath);
        Assert.HasCount(1, unchanged.Items);
        Assert.AreEqual(run.RunId, unchanged.Items[0].RunId);
    }

    private static async Task<ManagementSchedulerEventReceipt> SubmitForeignOccurrenceAsync(HttpClient publisher,
        string path, ManagementSchedulerEventCommand occurrence)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(ManagementSchedulerWire.EncodeRequest(occurrence))
        };
        request.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage response = await publisher.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        ManagementSchedulerEventReceipt? receipt = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerEventReceipt>(await response.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(receipt);
        return receipt;
    }

    private static async Task<T> ReadForeignConsumerHistoryAsync<T>(HttpClient consumer, string path) where T : class
    {
        using HttpResponseMessage response = await consumer.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        T? value = ManagementSchedulerWire.DecodeResponse<T>(await response.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(value);
        return value;
    }
}
