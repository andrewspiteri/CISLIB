using System.Data.Common;
using System.Net;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationCatalogTests;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationDistributionTests;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("RabbitMq")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeConcurrentEventReplayRetainsOriginalActiveSelectionAndRechecksReceiptDisclosure()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask first = await AddTask(fixture, setup);
        ManagementSchedulerTask second = await AddTask(fixture, setup);
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract,
            "{\"Value\":\"original\"}", CorrelationId: "original-correlation");
        HttpClient producer = fixture.Client("workload-b");
        HttpClient replica = fixture.Client("workload-b", 1);
        HttpResponseMessage[] attempts = await Task.WhenAll(Submit(producer, fixture, setup, occurrence),
            Submit(replica, fixture, setup, occurrence));
        try
        {
            foreach (HttpResponseMessage response in attempts)
            {
                ManagementSchedulerEventReceipt accepted = await Receipt(response);
                Assert.IsNull(accepted.RunIds, "Source emission grants no target visibility.");
                Assert.IsNull(accepted.RunCount);
            }
        }
        finally
        {
            foreach (HttpResponseMessage response in attempts)
            {
                response.Dispose();
            }
        }

        HttpClient editor = fixture.Client("operator-a");
        ManagementSchedulerEventReceipt original = await ReadReceipt(editor, fixture, setup, occurrence.EventId);
        Assert.AreEqual(2, original.RunCount);
        Assert.HasCount(2, original.RunIds!);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(2L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(2L, await Rows(fixture, "scheduler_run_capsule"));
        Assert.AreEqual(1L, await Wakeups(fixture), "A nonempty acceptance stages one real work notification.");
        ManagementSchedulerRunCapsule[] capsules = await Capsules(fixture);
        CollectionAssert.AreEquivalent(new[] { first.TaskId, second.TaskId }, capsules.Select(item => item.TaskId).ToArray());
        Assert.IsTrue(capsules.All(item => item.Producer.Subject == "workload-b" && item.RequestedBy is null));
        Assert.IsTrue(capsules.All(item => item.ExecutionIdentity.Subject == "workload-a" && item.ConfiguredBy.Subject == "operator-a"));
        Assert.IsTrue(capsules.All(item => item.EventId == occurrence.EventId && item.JobSettings.PayloadJson.Contains("Captured admission settings", StringComparison.Ordinal)));
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");

        ManagementSchedulerTaskDraft before = first.Definition;
        var changed = new ManagementSchedulerTaskDraft(before.Name, before.Trigger, before.Job, before.Resource,
            [new("/Value", "constant", ConstantJson: "\"future\"")], before.JobConfiguration, before.TriggerConfiguration,
            before.ExecutionProfileId, before.Retry, before.Enabled, before.ExecutionSettings);
        ManagementStoreResult<ManagementSchedulerTaskPreview> preview = await setup.Store.PreviewSchedulerTaskAsync(fixture.ApplicationA,
            new(1, changed, TaskId: first.TaskId), selected, CancellationToken.None);
        Assert.IsTrue(preview.Value!.Valid);
        await Effect(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
            new(fixture.ApplicationA, first.ETag, false, new(1, first.TaskId, changed, "Retain old active capture",
                preview.Value.TriggerETag, preview.Value.DraftDigest)), Editor, selected, CancellationToken.None));
        ManagementSchedulerTask pending = (await setup.Store.ReadSchedulerTaskAsync(fixture.ApplicationA, first.TaskId, CancellationToken.None)).Value!;
        Assert.AreNotEqual(pending.DesiredRevision, pending.ActiveRevision);
        string shared = (await Definitions(editor)).Items.Single(item => item.Kind == "common").SourceId;
        string futureValues = await PublishValue(editor, shared, "future-live-values", "{\"Greeting\":\"Future live settings\"}");
        ManagementConfigurationAssignmentMap currentMap = await Map(editor, fixture.ApplicationA);
        string futureRelease = (await CreateRelease(editor, fixture.ApplicationA, currentMap.ETag, "future-live-release",
            new(1, new("present", futureValues), new("absent"), "Keep active Task settings detached"))).Result!.ReleaseId!;
        await Assign(editor, fixture.ApplicationA, currentMap.ETag, "future-live-assignment",
            new(1, "replace", futureRelease, [], "A later assignment does not rewrite active Task capture"));
        ManagementSchedulerEventCommand next = occurrence with
        {
            EventId = Guid.NewGuid().ToString("D"),
            PayloadJson = "{\"Value\":\"second\"}"
        };
        using (HttpResponseMessage response = await Submit(replica, fixture, setup, next))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule stillActive = (await Capsules(fixture)).Single(item => item.EventId == next.EventId && item.TaskId == first.TaskId);
        Assert.AreEqual(first.ActiveRevision, stillActive.TaskRevision);
        Assert.AreEqual(setup.JobSettings, stillActive.JobSettings.Selection);
        Assert.IsTrue(stillActive.JobSettings.PayloadJson.Contains("Captured admission settings", StringComparison.Ordinal));
        Assert.IsFalse(stillActive.JobSettings.PayloadJson.Contains("Future live settings", StringComparison.Ordinal));
        using (JsonDocument input = JsonDocument.Parse(stillActive.InputEnvelopeJson))
        {
            Assert.AreEqual("second", input.RootElement.GetProperty("payload").GetProperty("Value").GetString(),
                "A pending desired constant must not replace the original active field mapping.");
        }
        outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        await PauseSource(fixture, setup);

        using (HttpResponseMessage replay = await Submit(replica, fixture, setup, occurrence))
        {
            ManagementSchedulerEventReceipt retained = await Receipt(replay);
            Assert.AreEqual("replayed", retained.Disposition);
            Assert.AreEqual(original.AcceptedAtUtc, retained.AcceptedAtUtc);
            Assert.IsNull(retained.RunIds);
            Assert.IsNull(retained.RunCount);
        }
        ManagementSchedulerEventReceipt found = await ReadReceipt(editor, fixture, setup, occurrence.EventId);
        CollectionAssert.AreEqual(original.RunIds!.ToArray(), found.RunIds!.ToArray());
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(4L, await Rows(fixture, "scheduler_run"));
        using HttpResponseMessage conflict = await Submit(producer, fixture, setup,
            occurrence with
            {
                PayloadJson = "{ \"Value\": \"original\" }"
            });
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode, await conflict.Content.ReadAsStringAsync());
        Assert.AreEqual(2L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
    }

    [TestMethod]
    public async Task NativeZeroRunReceiptCannotSelectNewTasksOnReplayAndSourceClaimsCannotGrantAuthority()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"zero\"}");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            ManagementSchedulerEventReceipt hidden = await Receipt(response);
            Assert.IsNull(hidden.RunCount, "Producer-only visibility must not expose a zero-versus-nonzero selection.");
            Assert.IsNull(hidden.RunIds);
        }
        ManagementSchedulerEventReceipt zero = await ReadReceipt(fixture.Client("operator-a"), fixture, setup, occurrence.EventId);
        Assert.AreEqual(0, zero.RunCount);
        Assert.IsEmpty(zero.RunIds!);
        Assert.AreEqual(0L, await Wakeups(fixture), "A genuine zero-run acceptance invents no work notification.");
        await AddTask(fixture, setup);
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b", 1), fixture, setup, occurrence))
        {
            Assert.AreEqual("replayed", (await Receipt(response)).Disposition);
        }
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        foreach (string subject in new[] { "workload-a", "operator-a", "reader" })
        {
            using HttpResponseMessage denied = await Submit(fixture.Client(subject), fixture, setup,
                occurrence with
                {
                    EventId = Guid.NewGuid().ToString("D")
                });
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode, await denied.Content.ReadAsStringAsync());
        }
        using (HttpResponseMessage anonymous = await Submit(fixture.Client(null), fixture, setup,
            occurrence with
            {
                EventId = Guid.NewGuid().ToString("D")
            }))
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
        using HttpResponseMessage fresh = await Submit(fixture.Client("workload-b"), fixture, setup,
            occurrence with
            {
                EventId = Guid.NewGuid().ToString("D")
            });
        await Receipt(fresh);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
        ManagementSchedulerEventReceipt retained = await ReadReceipt(fixture.Client("operator-a"), fixture, setup, occurrence.EventId);
        Assert.AreEqual(0, retained.RunCount);
    }

    private static async Task<HttpResponseMessage> Submit(HttpClient actor, ManagementHostFixture fixture, AdmissionSetup setup,
        ManagementSchedulerEventCommand command)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, EventPath(fixture, setup))
        {
            Content = new ByteArrayContent(ManagementSchedulerWire.EncodeRequest(command))
        };
        request.Content.Headers.ContentType = new("application/json");
        return await actor.SendAsync(request);
    }

    private static async Task<ManagementSchedulerEventReceipt> Receipt(HttpResponseMessage response)
    {
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        ManagementSchedulerEventReceipt? receipt = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerEventReceipt>(
            await response.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(receipt);
        return receipt;
    }

    private static async Task<ManagementSchedulerEventReceipt> ReadReceipt(HttpClient actor, ManagementHostFixture fixture,
        AdmissionSetup setup, string eventId)
    {
        using HttpResponseMessage response = await actor.GetAsync(EventPath(fixture, setup) + "/" + eventId + "/receipt");
        return await Receipt(response);
    }

    private static async Task PauseSource(ManagementHostFixture fixture, AdmissionSetup setup)
    {
        ManagementSchedulerTrigger source = (await setup.Store.ReadSchedulerTriggerAsync(fixture.ApplicationB, setup.TriggerId,
            CancellationToken.None)).Value!;
        await Effect(fixture, context => setup.Store.ChangeSchedulerTriggerStateAsync(context,
            new(fixture.ApplicationB, setup.TriggerId, source.ETag, new(1, "disable", "Pause new source admissions")),
            Editor, setup.Selected, CancellationToken.None));
    }

    private static string EventPath(ManagementHostFixture fixture, AdmissionSetup setup)
        => "applications/" + fixture.ApplicationB + "/scheduler/triggers/" + setup.TriggerId + "/events";

    private static Task<long> Rows(ManagementHostFixture fixture, string table)
        => Rows(fixture, fixture.Options.Persistence.Schema, table);

    private static async Task<long> Rows(ManagementHostFixture fixture, string schema, string table)
    {
        await using var command = fixture.Source.CreateCommand($"SELECT count(*) FROM \"{schema}\".\"{table}\"");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> Wakeups(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand(
            $"SELECT count(*) FROM \"{fixture.Options.MessagingSchema}\".outbox WHERE route_alias='management-scheduler-work'");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<ManagementSchedulerRunCapsule[]> Capsules(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand($"SELECT body FROM \"{fixture.Options.Persistence.Schema}\".scheduler_run_capsule ORDER BY run_id");
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        var capsules = new List<ManagementSchedulerRunCapsule>();
        while (await reader.ReadAsync())
        {
            ManagementSchedulerRunCapsule? capsule = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(reader.GetFieldValue<byte[]>(0));
            Assert.IsNotNull(capsule);
            capsules.Add(capsule);
        }
        return capsules.ToArray();
    }
}
