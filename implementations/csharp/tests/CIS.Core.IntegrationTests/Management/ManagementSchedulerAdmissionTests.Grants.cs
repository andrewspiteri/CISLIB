using System.Net;
using System.Text;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    [DataRow("task")]
    [DataRow("manual")]
    [DataRow("cancel")]
    public async Task NativeSchedulerWriteAndReplayRequireSameResourceRecoveryWhileLookupSurvivesWriteRevocation(string family)
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask task = await AddTask(fixture, setup, [new("/Value", "constant", ConstantJson: "\"manual grant check\"")]);
        string objectId = task.TaskId;
        if (family == "cancel")
        {
            using HttpResponseMessage submitted = await Submit(fixture.Client("workload-b"), fixture, setup,
                new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"cancel grant check\"}"));
            await Receipt(submitted);
            objectId = (await Capsules(fixture)).Single().RunId;
        }
        string type = family == "cancel" ? SchedulerAuthority.RunResource : SchedulerAuthority.TaskResource;
        string write = family switch
        {
            "manual" => SchedulerAuthority.ManualRun,
            "cancel" => SchedulerAuthority.RunCancel,
            _ => SchedulerAuthority.TaskWrite
        };
        string originalKey = "native-grant-original-" + family;
        object command = family == "manual"
            ? new ManagementSchedulerManualRunCommand(1, Guid.NewGuid().ToString("D"), "Grant-bound manual admission")
            : new ManagementSchedulerStateCommand(1, family == "cancel" ? "cancel" : "disable", "Grant-bound safe stop");
        string path = "applications/" + fixture.ApplicationA + "/scheduler/"
            + (family == "cancel" ? "runs/" + objectId + "/cancellation" : "tasks/" + objectId + (family == "manual" ? "/runs" : "/state"));
        string lookup = "applications/" + fixture.ApplicationA + "/scheduler/"
            + (family == "cancel" ? "runs/" : "tasks/") + objectId + "/operations/" + originalKey;
        ManagementSchedulerOperationResult original;
        using (HttpResponseMessage accepted = await GrantMutation(fixture.Client("operator-a"), path, originalKey,
            family == "cancel" ? null : task.ETag, command))
        {
            original = await OperationResult(accepted);
            Assert.AreEqual("committed", original.OriginalCompletion);
        }
        long journal = await Rows(fixture, fixture.Options.OperationsSchema, "operation_journal");
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        string wrong = SchedulerAuthority.Resource(fixture.ApplicationA, Guid.NewGuid().ToString("D"));
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Where(grant => !SchedulerOperatorGrant(grant, SchedulerAuthority.OperationsRead))
                .Append(HistoryGrant("operator-a", SchedulerAuthority.OperationsRead, type, wrong)).ToArray()));
        HttpClient writeOnly = fixture.Client("operator-a", 2);
        foreach (string key in new[] { "native-grant-fresh-" + family, originalKey })
        {
            using HttpResponseMessage denied = await GrantMutation(writeOnly, path, key, family == "cancel" ? null : task.ETag, command);
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode, await denied.Content.ReadAsStringAsync());
        }
        using (HttpResponseMessage denied = await writeOnly.GetAsync(lookup))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.IsFalse((await denied.Content.ReadAsStringAsync()).Contains(originalKey, StringComparison.Ordinal));
        }
        if (family != "cancel")
        {
            ManagementSchedulerTask deniedActions = await HistoryGet<ManagementSchedulerTask>(writeOnly,
                "applications/" + fixture.ApplicationA + "/scheduler/tasks/" + objectId);
            Assert.IsNotNull(deniedActions.Actions);
            Assert.IsTrue(deniedActions.Actions.All(action => !action.Allowed));
        }
        Assert.AreEqual(journal, await Rows(fixture, fixture.Options.OperationsSchema, "operation_journal"));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));

        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Where(grant => !SchedulerOperatorGrant(grant, write)).ToArray()));
        HttpClient lookupOnly = fixture.Client("operator-a", 3);
        using (HttpResponseMessage found = await lookupOnly.GetAsync(lookup))
        {
            ManagementSchedulerOperationResult recovered = await OperationResult(found);
            Assert.AreEqual("found", recovered.ResultSource);
            Assert.AreEqual(original.Operation, recovered.Operation);
            Assert.AreEqual(original.Result, recovered.Result);
            Assert.AreEqual("committed", recovered.OriginalCompletion);
        }
        using (HttpResponseMessage denied = await GrantMutation(lookupOnly, path, originalKey,
            family == "cancel" ? null : task.ETag, command))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        }
        Assert.AreEqual(journal, await Rows(fixture, fixture.Options.OperationsSchema, "operation_journal"));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
    }

    [TestMethod]
    public async Task NativeSchedulerObjectPagesUseExactCandidateGrantsAndDiscloseOnlyVisibleCursorPositions()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        var tasks = new List<ManagementSchedulerTask>();
        for (int index = 0; index < 4; index++)
        {
            tasks.Add(await AddTask(fixture, setup, [new("/Value", "constant", ConstantJson: "\"visible constant\"")]));
        }
        ManagementSchedulerTask[] ordered = tasks.OrderBy(item => item.TaskId, StringComparer.Ordinal).ToArray();
        string[] visible = [ordered[0].TaskId, ordered[2].TaskId];
        string[] hidden = [ordered[1].TaskId, ordered[3].TaskId];
        await GrantRetainedOversizedHiddenPair(fixture, ordered[1]);
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Concat(visible.Select(id => HistoryGrant("operator-b",
                SchedulerAuthority.TaskRead, SchedulerAuthority.TaskResource, SchedulerAuthority.Resource(fixture.ApplicationA, id))))
                .Append(HistoryGrant("operator-b", SchedulerAuthority.TriggerRead, SchedulerAuthority.TriggerResource,
                    SchedulerAuthority.Resource(fixture.ApplicationB, setup.TriggerId))).ToArray()));
        HttpClient reader = fixture.Client("operator-b", 2);
        string path = "applications/" + fixture.ApplicationA + "/scheduler/tasks?pageSize=1";
        ManagementPage<ManagementSchedulerTask> first = await HistoryGet<ManagementPage<ManagementSchedulerTask>>(reader, path);
        Assert.HasCount(1, first.Items);
        Assert.AreEqual(visible[0], first.Items[0].TaskId);
        Assert.IsNotNull(first.NextCursor);
        string tokenBody = first.NextCursor.Split('.')[0].Replace('-', '+').Replace('_', '/');
        string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(tokenBody.PadRight((tokenBody.Length + 3) / 4 * 4, '=')));
        foreach (string id in hidden)
        {
            Assert.IsFalse(decoded.Contains(id, StringComparison.Ordinal));
        }
        ManagementPage<ManagementSchedulerTask> last = await HistoryGet<ManagementPage<ManagementSchedulerTask>>(reader,
            path + "&cursor=" + Uri.EscapeDataString(first.NextCursor));
        Assert.HasCount(1, last.Items);
        Assert.AreEqual(visible[1], last.Items[0].TaskId);
        Assert.IsNull(last.NextCursor, "A hidden trailing row cannot disclose another public page.");
        Assert.IsTrue(first.Items[0].Actions!.Single(action => action.OperationId == "runSchedulerTaskNow").Allowed);
        using (HttpResponseMessage denied = await reader.GetAsync("applications/" + fixture.ApplicationA + "/scheduler/tasks/" + hidden[0]))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        }
        using (HttpResponseMessage changed = await reader.GetAsync(path.Replace("pageSize=1", "pageSize=2", StringComparison.Ordinal)
            + "&cursor=" + Uri.EscapeDataString(first.NextCursor)))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, changed.StatusCode);
        }
        using (HttpResponseMessage duplicate = await reader.GetAsync(path + "&pageSize=1"))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, duplicate.StatusCode);
        }
        ManagementPage<ManagementSchedulerTrigger> triggers = await HistoryGet<ManagementPage<ManagementSchedulerTrigger>>(reader,
            "applications/" + fixture.ApplicationB + "/scheduler/triggers");
        Assert.HasCount(1, triggers.Items);
        Assert.AreEqual(setup.TriggerId, triggers.Items[0].TriggerId);
        Assert.IsFalse(triggers.Items[0].Actions!.Single(action => action.OperationId == "updateSchedulerTrigger").Allowed);
    }

    private static bool SchedulerOperatorGrant(CapabilityGrant grant, string capability)
        => grant.Subject?.Issuer == ManagementHostFixture.Issuer && grant.Subject.Identifier == "operator-a" && grant.Capability == capability;

    private static async Task GrantRetainedOversizedHiddenPair(ManagementHostFixture fixture, ManagementSchedulerTask hidden)
    {
        // Model the supported retained-layout boundary already covered by the native
        // store tests: each immutable snapshot fits, while its whole pair is too large.
        // It establishes no runnable mapping or successful activation and stays hidden.
        string constant = JsonSerializer.Serialize(new string('x', 60_000));
        ManagementSchedulerTaskDraft original = hidden.Definition;
        var draft = new ManagementSchedulerTaskDraft(original.Name, original.Trigger, original.Job, original.Resource,
            Enumerable.Range(0, 9).Select(index => new ManagementSchedulerInputMapping("/F" + index, "constant", ConstantJson: constant)).ToArray(),
            original.JobConfiguration, original.TriggerConfiguration, original.ExecutionProfileId, original.Retry,
            original.Enabled, original.ExecutionSettings);
        var snapshot = new ManagementSchedulerTaskSnapshot(hidden.DesiredRevision, draft, hidden.ConfiguredBy, hidden.ChangedAtUtc);
        byte[] body = ManagementSchedulerWire.EncodeResponse(snapshot);
        Assert.Throws<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(hidden with { Definition = draft, ActiveSnapshot = snapshot }));
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("management");
        await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = $"SELECT octet_length(body) FROM {AdmissionLimitTable(fixture, "scheduler_task_revision")} WHERE task_id='{hidden.TaskId}'::uuid AND revision={hidden.DesiredRevision}";
            int previous = (int)(await read.ExecuteScalarAsync(token))!;
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = $"""
                UPDATE {AdmissionLimitTable(fixture, "scheduler_task_revision")} SET body=@body,logical_bytes=logical_bytes+@delta
                    WHERE task_id='{hidden.TaskId}'::uuid AND revision={hidden.DesiredRevision};
                UPDATE {AdmissionLimitTable(fixture, "scheduler_catalog")} SET used_bytes=used_bytes+@delta WHERE singleton=true;
                """;
            var bytes = update.CreateParameter();
            bytes.ParameterName = "body";
            bytes.Value = body;
            update.Parameters.Add(bytes);
            var delta = update.CreateParameter();
            delta.ParameterName = "delta";
            delta.Value = body.LongLength - previous;
            update.Parameters.Add(delta);
            await update.ExecuteNonQueryAsync(token);
        });
        TransactionCompletion completion = await owner.CommitAsync();
        Assert.AreEqual(TransactionOutcome.Committed, completion.Outcome);
        Assert.IsEmpty(completion.CleanupErrors);
    }

    private static async Task<HttpResponseMessage> GrantMutation(HttpClient actor, string path, string key, string? etag, object command)
    {
        byte[] bytes = command switch
        {
            ManagementSchedulerManualRunCommand manual => ManagementSchedulerWire.EncodeRequest(manual),
            ManagementSchedulerStateCommand state => ManagementSchedulerWire.EncodeRequest(state),
            _ => throw new ArgumentException("Use the existing fixed native command.", nameof(command))
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(bytes) };
        request.Headers.Add("Idempotency-Key", key);
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }
        request.Content.Headers.ContentType = new("application/json");
        return await actor.SendAsync(request);
    }
}
