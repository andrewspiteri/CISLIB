using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeManualAdmissionAcceptsCompatibleRetainedSettingsDuplicatesAndRefusesConflictingProofs()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask task = await AddTask(fixture, setup, [new("/Value", "constant", ConstantJson: "\"retained duplicate\"")]);
        HttpClient actor = fixture.Client("operator-a");
        string revisionTable = AdmissionLimitTable(fixture, "scheduler_task_revision");
        string revision = task.ActiveRevision ?? throw new InvalidOperationException("The test needs its actual active capture.");
        byte[] original = await ReadAdoption();
        JsonArray compatible = JsonNode.Parse(original) as JsonArray
            ?? throw new InvalidOperationException("The actual retained adoption must be an array.");
        JsonObject jobProof = compatible.OfType<JsonObject>().Single(item =>
            item["selection"]?["applicationId"]?.GetValue<string>() == fixture.ApplicationA);
        compatible.Add(jobProof.DeepClone());

        try
        {
            // Inject a second observation of the same real native adoption only in
            // this isolated fixture's capture; the production writer stays unchanged.
            await SetAdoption(JsonSerializer.SerializeToUtf8Bytes(compatible));
            using (HttpResponseMessage response = await Manual(actor, fixture, task, "compatible-settings-duplicate",
                new(1, Guid.NewGuid().ToString("D"), "Use compatible retained settings observations")))
            {
                Assert.AreEqual("manualRunAdmitted", (await OperationResult(response)).Result!.Kind);
            }
            Assert.AreEqual(setup.JobSettings, (await Capsules(fixture)).Single().JobSettings.Selection);
            string[] acceptedCapsules = await HistoryStoreStrings(fixture,
                $"SELECT encode(body,'hex') FROM {AdmissionLimitTable(fixture, "scheduler_run_capsule")} ORDER BY run_id");
            long wakeups = await Wakeups(fixture);
            foreach (string conflict in new[] { "binding", "content", "identity" })
            {
                JsonArray altered = compatible.DeepClone().AsArray();
                JsonObject duplicate = altered[altered.Count - 1] as JsonObject
                    ?? throw new InvalidOperationException("The duplicate proof must remain an object.");
                if (conflict == "binding")
                {
                    duplicate["bindingId"] = Guid.NewGuid().ToString("D");
                }
                else if (conflict == "content")
                {
                    duplicate["sha256"] = new string('0', 64);
                }
                else
                {
                    JsonObject identity = duplicate["adoption"]?["identity"] as JsonObject
                        ?? throw new InvalidOperationException("The actual native adoption must retain its identity.");
                    identity["subject"] = "different-native-owner";
                }
                byte[] corrupted = JsonSerializer.SerializeToUtf8Bytes(altered);
                await SetAdoption(corrupted);
                ManagementSchedulerTask readable = await HistoryGet<ManagementSchedulerTask>(actor,
                    "applications/" + fixture.ApplicationA + "/scheduler/tasks/" + task.TaskId);
                Assert.AreEqual(task.ActiveRevision, readable.ActiveRevision);
                using HttpResponseMessage refused = await Manual(actor, fixture, task, "conflicting-settings-" + conflict,
                    new(1, Guid.NewGuid().ToString("D"), "Refuse conflicting retained " + conflict + " proof"));
                Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode);
                ManagementSchedulerProblem? problem = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerProblem>(
                    await refused.Content.ReadAsByteArrayAsync());
                Assert.IsNotNull(problem);
                Assert.AreEqual("management.scheduler.configuration_scope", problem.Code);
                Assert.AreEqual("management.scheduler.configuration_scope", problem.Result?.Rejection?.Code);
                Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
                Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
                Assert.AreEqual(1L, await Rows(fixture, "scheduler_manual_event"));
                Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
                Assert.AreEqual(wakeups, await Wakeups(fixture), "A known refusal may require Audit, but stages no new work.");
                CollectionAssert.AreEqual(acceptedCapsules, await HistoryStoreStrings(fixture,
                    $"SELECT encode(body,'hex') FROM {AdmissionLimitTable(fixture, "scheduler_run_capsule")} ORDER BY run_id"));
                CollectionAssert.AreEqual(corrupted, await ReadAdoption(), "Refusal does not rewrite the retained proof.");
            }
        }
        finally
        {
            await SetAdoption(original);
        }

        async Task<byte[]> ReadAdoption()
        {
            await using NpgsqlCommand command = fixture.Source.CreateCommand($"SELECT adoption_body FROM {revisionTable} WHERE application_id=@app AND task_id=@task AND revision=CAST(@revision AS bigint)");
            command.Parameters.AddWithValue("app", Guid.Parse(fixture.ApplicationA));
            command.Parameters.AddWithValue("task", Guid.Parse(task.TaskId));
            command.Parameters.AddWithValue("revision", revision);
            return await command.ExecuteScalarAsync() as byte[]
                ?? throw new InvalidOperationException("The actual active adoption capture is missing.");
        }

        async Task SetAdoption(byte[] body)
        {
            await using NpgsqlCommand command = fixture.Source.CreateCommand($"UPDATE {revisionTable} SET adoption_body=@body WHERE application_id=@app AND task_id=@task AND revision=CAST(@revision AS bigint)");
            command.Parameters.AddWithValue("body", body);
            command.Parameters.AddWithValue("app", Guid.Parse(fixture.ApplicationA));
            command.Parameters.AddWithValue("task", Guid.Parse(task.TaskId));
            command.Parameters.AddWithValue("revision", revision);
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync());
        }
    }

    [TestMethod]
    public async Task NativeRunOnlyOperatorTargetsOneTaskAndOriginalResultUsesCurrentReadPermissions()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).Append(Grant("operator-b", "management.scheduler.runs.read", SchedulerAuthority.TaskResource)).ToArray()));
        ManagementSchedulerTask task = await AddTask(fixture, setup, [new("/Value", "constant", ConstantJson: "\"manual\"")]);
        await AddTask(fixture, setup, [new("/Value", "constant", ConstantJson: "\"sibling\"")]);
        var command = new ManagementSchedulerManualRunCommand(1, Guid.NewGuid().ToString("D"), "Run only this Task");
        string key = "manual-original";
        string runId;
        using (HttpResponseMessage response = await Manual(fixture.Client("operator-b", 2), fixture, task, key, command))
        {
            ManagementSchedulerOperationResult accepted = await OperationResult(response);
            Assert.AreEqual("manualRunAdmitted", accepted.Result!.Kind);
            Assert.IsNotNull(accepted.Result.RunId);
            runId = accepted.Result.RunId;
        }
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        Assert.AreEqual(task.TaskId, capsule.TaskId);
        Assert.AreEqual(runId, capsule.RunId);
        Assert.AreEqual("operator-b", capsule.RequestedBy!.Subject);
        Assert.AreEqual("operator-b", capsule.Producer.Subject);
        Assert.AreEqual("operator-a", capsule.ConfiguredBy.Subject);
        Assert.AreEqual("workload-a", capsule.ExecutionIdentity.Subject);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        string lookup = "applications/" + fixture.ApplicationA + "/scheduler/tasks/" + task.TaskId + "/operations/" + key;
        using (HttpResponseMessage response = await fixture.Client("operator-b").GetAsync(lookup))
        {
            ManagementSchedulerOperationResult hidden = await OperationResult(response);
            Assert.AreEqual("found", hidden.ResultSource);
            Assert.IsNull(hidden.Result!.RunId);
            Assert.AreEqual("committed", hidden.OriginalCompletion);
        }
        await Effect(fixture, context => setup.Store.ChangeSchedulerTaskStateAsync(context,
            new(fixture.ApplicationA, task.TaskId, task.ETag, new(1, "disable", "Stop future manual runs")),
            Editor, selected, CancellationToken.None));
        using (HttpResponseMessage response = await Manual(fixture.Client("operator-b"), fixture, task, key, command))
        {
            ManagementSchedulerOperationResult replay = await OperationResult(response);
            Assert.AreEqual("replayed", replay.ResultSource);
            Assert.IsNull(replay.Result!.RunId);
        }
        using (HttpResponseMessage response = await fixture.Client("operator-b", 2).GetAsync(lookup))
        {
            Assert.AreEqual(runId, (await OperationResult(response)).Result!.RunId,
                "A public redacted projection must not overwrite the complete original decision.");
        }
        using (HttpResponseMessage conflict = await Manual(fixture.Client("operator-b"), fixture, task, key,
            command with
            {
                EventId = Guid.NewGuid().ToString("D"),
                Reason = "Another command under the old key"
            }))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode, await conflict.Content.ReadAsStringAsync());
        }
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
    }

    [TestMethod]
    public async Task ManualMissingInputAndMissingRequestAuthorityCreateNoRunOrOutgoingWork()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask field = await AddTask(fixture, setup);
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        long wakeups = await Wakeups(fixture);
        var command = new ManagementSchedulerManualRunCommand(1, Guid.NewGuid().ToString("D"), "Do not invent event input");
        using (HttpResponseMessage refused = await Manual(fixture.Client("operator-b"), fixture, field, "manual-needs-input", command))
        {
            Assert.IsFalse(refused.IsSuccessStatusCode, await refused.Content.ReadAsStringAsync());
        }
        using (HttpResponseMessage denied = await Manual(fixture.Client("workload-a"), fixture, field, "manual-no-management-grant",
            command with
            {
                EventId = Guid.NewGuid().ToString("D")
            }))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode, await denied.Content.ReadAsStringAsync());
        }
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_event"));
        // An original known rejection can have its required Audit; it cannot stage a work wakeup.
        Assert.IsGreaterThanOrEqualTo(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(wakeups, await Wakeups(fixture));
    }

    private static async Task<HttpResponseMessage> Manual(HttpClient actor, ManagementHostFixture fixture, ManagementSchedulerTask task,
        string key, ManagementSchedulerManualRunCommand command)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "applications/" + fixture.ApplicationA + "/scheduler/tasks/" + task.TaskId + "/runs")
        {
            Content = new ByteArrayContent(ManagementSchedulerWire.EncodeRequest(command))
        };
        request.Headers.Add("Idempotency-Key", key);
        request.Headers.TryAddWithoutValidation("If-Match", task.ETag);
        request.Content.Headers.ContentType = new("application/json");
        return await actor.SendAsync(request);
    }

    private static async Task<ManagementSchedulerOperationResult> OperationResult(HttpResponseMessage response)
    {
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        ManagementSchedulerOperationResult? result = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerOperationResult>(
            await response.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(result);
        return result;
    }
}
