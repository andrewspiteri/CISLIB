using System.Net;
using CIS.Management;
using CIS.Management.Service;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeSchedulerAdministrationUsesCurrentStoredAssociationsAndItsOriginalResultPrecedesNewChecks()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Concat(new[] { SchedulerAuthority.DefinitionsRead, SchedulerAuthority.Preview,
                SchedulerAuthority.TaskWrite, SchedulerAuthority.TriggerWrite }.Select(capability => Grant("operator-a", capability, "management.application"))).ToArray()));
        HttpClient editor = fixture.Client("operator-a", 2);
        string a = "applications/" + fixture.ApplicationA;
        string b = "applications/" + fixture.ApplicationB;
        ManagementPage<ManagementCapabilityDefinition> definitions = await HistoryGet<ManagementPage<ManagementCapabilityDefinition>>(editor,
            a + "/capability-definitions?kind=job&pageSize=1");
        Assert.HasCount(1, definitions.Items);
        Assert.AreEqual(JobKey, definitions.Items[0].Key);
        string keyQuery = "?ownerApplication=" + Uri.EscapeDataString(JobKey.OwnerApplication) + "&kind=" + JobKey.Kind
            + "&executionScope=" + JobKey.ExecutionScope + "&definitionId=" + JobKey.DefinitionId + "&definitionVersion=" + JobKey.DefinitionVersion;
        ManagementCapabilityDefinition exact = await HistoryGet<ManagementCapabilityDefinition>(editor, a + "/capability-definition" + keyQuery);
        Assert.AreEqual(JobKey, exact.Key);
        using (HttpResponseMessage wrongOwner = await editor.GetAsync(b + "/capability-definition" + keyQuery))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, wrongOwner.StatusCode);
        }

        string sourceId = Guid.NewGuid().ToString("D");
        var sourceCommand = new ManagementSchedulerTriggerCommand(1, sourceId,
            new("Administratively created source", ProviderKey, setup.TriggerSettings), "Create one disabled source");
        using (HttpResponseMessage created = await SchedulerAdminRequest(editor, HttpMethod.Post, b + "/scheduler/triggers", sourceCommand, "source-create", create: true))
        {
            Assert.AreEqual("triggerCreated", (await OperationResult(created)).Result!.Kind);
        }
        ManagementSchedulerTrigger source = await HistoryGet<ManagementSchedulerTrigger>(editor, b + "/scheduler/triggers/" + sourceId);
        Assert.IsTrue(source.Actions!.Single(action => action.OperationId == "updateSchedulerTrigger").Allowed);
        using (HttpResponseMessage updated = await SchedulerAdminRequest(editor, HttpMethod.Put, b + "/scheduler/triggers/" + sourceId,
            sourceCommand with
            {
                Definition = source.Definition with
                {
                    Name = "Renamed retained source"
                },
                Reason = "Edit one source"
            }, "source-update", source.ETag))
        {
            await OperationResult(updated);
        }
        source = await HistoryGet<ManagementSchedulerTrigger>(editor, b + "/scheduler/triggers/" + sourceId);
        using (HttpResponseMessage retired = await SchedulerAdminRequest(editor, HttpMethod.Post, b + "/scheduler/triggers/" + sourceId + "/state",
            new ManagementSchedulerStateCommand(1, "retire", "Retire only the spare source"), "source-retire", source.ETag))
        {
            await OperationResult(retired);
        }
        ManagementSchedulerOperationResult originalSource = await HistoryGet<ManagementSchedulerOperationResult>(editor,
            b + "/scheduler/triggers/" + sourceId + "/operations/source-create");
        Assert.AreEqual("found", originalSource.ResultSource);
        Assert.AreEqual("triggerCreated", originalSource.Result!.Kind);

        string taskId = Guid.NewGuid().ToString("D");
        var draft = new ManagementSchedulerTaskDraft("Native Task administration", new(fixture.ApplicationB, setup.TriggerId), JobKey,
            new("constant", "customer-set"), [new("/Value", "constant", ConstantJson: "\"native administration\"")],
            setup.JobSettings, setup.TriggerSettings);
        ManagementSchedulerTaskPreview preview;
        using (HttpResponseMessage response = await SchedulerAdminRequest(editor, HttpMethod.Post, a + "/scheduler/tasks/preview",
            new ManagementSchedulerTaskPreviewCommand(1, draft)))
        {
            preview = await HistoryDecode<ManagementSchedulerTaskPreview>(response);
            Assert.IsTrue(preview.Valid);
        }
        var create = new ManagementSchedulerTaskCommand(1, taskId, draft, "Create the exact reviewed Task", preview.TriggerETag, preview.DraftDigest);
        using (HttpResponseMessage response = await SchedulerAdminRequest(editor, HttpMethod.Post, a + "/scheduler/tasks", create, "task-create", create: true))
        {
            Assert.AreEqual("taskCreated", (await OperationResult(response)).Result!.Kind);
        }
        ManagementSchedulerTask task = await HistoryGet<ManagementSchedulerTask>(editor, a + "/scheduler/tasks/" + taskId);
        Assert.IsFalse(task.Actions!.Single(action => action.OperationId == "runSchedulerTaskNow").Allowed);
        ManagementSchedulerTaskDraft editedDraft = draft with
        {
            Name = "Edited current Task"
        };
        ManagementSchedulerTaskPreview editedPreview;
        using (HttpResponseMessage response = await SchedulerAdminRequest(editor, HttpMethod.Post, a + "/scheduler/tasks/preview",
            new ManagementSchedulerTaskPreviewCommand(1, editedDraft, TaskId: taskId)))
        {
            editedPreview = await HistoryDecode<ManagementSchedulerTaskPreview>(response);
        }
        using (HttpResponseMessage updated = await SchedulerAdminRequest(editor, HttpMethod.Put, a + "/scheduler/tasks/" + taskId,
            new ManagementSchedulerTaskCommand(1, taskId, editedDraft, "Update current stored associations", editedPreview.TriggerETag, editedPreview.DraftDigest), "task-update", task.ETag))
        {
            await OperationResult(updated);
        }
        task = await HistoryGet<ManagementSchedulerTask>(editor, a + "/scheduler/tasks/" + taskId);
        long beforeDenied = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy,
            policy.Grants.Concat(AdmissionGrants()).Concat(new[] { SchedulerAuthority.DefinitionsRead, SchedulerAuthority.Preview,
                SchedulerAuthority.TaskWrite, SchedulerAuthority.TriggerWrite }.Select(capability => Grant("operator-a", capability, "management.application")))
                .Where(grant => !SchedulerOperatorGrant(grant, SchedulerAuthority.TriggerRead)).ToArray()));
        HttpClient withoutSourceRead = fixture.Client("operator-a", 3);
        using (HttpResponseMessage rejected = await SchedulerAdminRequest(withoutSourceRead, HttpMethod.Put, a + "/scheduler/tasks/" + taskId,
            create with
            {
                Definition = task.Definition with
                {
                    Name = "Forbidden association edit"
                }
            }, "task-association-denial", task.ETag))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, rejected.StatusCode, await rejected.Content.ReadAsStringAsync());
        }
        long afterDenied = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        Assert.AreEqual(beforeDenied + 1, afterDenied, "The known original rejection retains its required payload-free Audit.");
        using (HttpResponseMessage replay = await SchedulerAdminRequest(withoutSourceRead, HttpMethod.Post, a + "/scheduler/tasks", create, "task-create", create: true))
        {
            Assert.AreEqual("replayed", (await OperationResult(replay)).ResultSource);
        }
        Assert.AreEqual(afterDenied, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        using (HttpResponseMessage safeStop = await SchedulerAdminRequest(withoutSourceRead, HttpMethod.Post, a + "/scheduler/tasks/" + taskId + "/state",
            new ManagementSchedulerStateCommand(1, "retire", "Safe stop needs no new association grant"), "task-safe-stop", task.ETag))
        {
            await OperationResult(safeStop);
        }
    }

    [TestMethod]
    public async Task NativeSchedulerDiscoveryAndOlderOptionalCompanionNeverInventImplementedOperations()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask task = await AddTask(fixture, setup, [new("/Value", "constant", ConstantJson: "\"legacy companion\"")]);
        HttpClient current = fixture.Client("operator-a");
        ManagementFeature[] features = await SchedulerInstalledFeatures(current);
        foreach (string operation in new[] { "createSchedulerTrigger", "listSchedulerTasks", "previewSchedulerTask",
            "runSchedulerTaskNow", "cancelSchedulerRun", "getApplicationCapabilityDefinition", "getSchedulerRunCapsule",
            "listAvailableSchedulerTriggers", "listAvailableSchedulerTriggerProviders" })
        {
            Assert.IsTrue(features.Any(item => item.OperationId == operation), operation);
        }
        using (HttpResponseMessage legacy = await current.GetAsync("service-info"))
        {
            ManagementServiceInfo info = ManagementWire.DecodeResponse<ManagementServiceInfo>(await legacy.Content.ReadAsByteArrayAsync())!;
            Assert.IsFalse(info.Features.Any(item => item.OperationId.Contains("Scheduler", StringComparison.Ordinal)));
        }
        await fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy, policy.Grants.Concat(AdmissionGrants()).ToArray()),
            configure: builder => builder.Services.AddScoped<IManagementSchedulerBackend>(services =>
                new SchedulerOriginalCompanion((IManagementSchedulerBackend)services.GetRequiredService<IManagementBackend>())));
        HttpClient old = fixture.Client("operator-a", 2);
        ManagementSchedulerTask retained = await HistoryGet<ManagementSchedulerTask>(old,
            "applications/" + fixture.ApplicationA + "/scheduler/tasks/" + task.TaskId);
        Assert.IsNull(retained.Actions, "An older companion makes no new action-support claim.");
        using (HttpResponseMessage unsupported = await Manual(old, fixture, task, "legacy-cannot-run",
            new(1, Guid.NewGuid().ToString("D"), "Do not manufacture optional support")))
        {
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, unsupported.StatusCode);
            Assert.IsTrue((await unsupported.Content.ReadAsStringAsync()).Contains("management.scheduler.unsupported", StringComparison.Ordinal));
        }
        ManagementFeature[] oldFeatures = await SchedulerInstalledFeatures(old);
        Assert.IsFalse(oldFeatures.Any(item => item.OperationId.Contains("Scheduler", StringComparison.Ordinal)
            || item.OperationId is "getApplicationCapabilityDefinitions" or "getApplicationCapabilityDefinition"));
        foreach (string suffix in new[] { "available-triggers", "available-trigger-providers" })
        {
            using HttpResponseMessage unsupported = await old.GetAsync("applications/" + fixture.ApplicationA + "/scheduler/" + suffix);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, unsupported.StatusCode);
            StringAssert.Contains(await unsupported.Content.ReadAsStringAsync(), "management.scheduler.unsupported");
        }
        var unselected = new ManagementServiceOptions(fixture.Options.ConnectionString, fixture.Options.CopyCursorSigningKey(), fixture.Options.Persistence,
            fixture.Options.BasePath, fixture.Options.MaximumConcurrentRequests, fixture.Options.OperationsSchema, fixture.Options.MessagingSchema,
            fixture.Options.Delivery, fixture.Options.Backend, fixture.Options.Configuration, scheduler: null);
        await fixture.StartReplicaAsync(serviceOptions: unselected);
        HttpClient disabled = fixture.Client("operator-a", 3);
        using HttpResponseMessage absent = await disabled.GetAsync("applications/" + fixture.ApplicationA + "/scheduler/tasks/" + task.TaskId);
        Assert.AreEqual(HttpStatusCode.NotFound, absent.StatusCode);
        Assert.IsFalse((await SchedulerInstalledFeatures(disabled)).Any(item => item.OperationId.Contains("Scheduler", StringComparison.Ordinal)));
    }

    private static async Task<HttpResponseMessage> SchedulerAdminRequest<T>(HttpClient actor, HttpMethod method, string path, T value,
        string? key = null, string? match = null, bool create = false) where T : class
    {
        using var request = new HttpRequestMessage(method, path) { Content = new ByteArrayContent(ManagementSchedulerWire.EncodeRequest(value)) };
        request.Content.Headers.ContentType = new("application/json");
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }
        if (create || match is not null)
        {
            request.Headers.TryAddWithoutValidation(create ? "If-None-Match" : "If-Match", create ? "*" : match);
        }
        return await actor.SendAsync(request);
    }

    private static async Task<ManagementFeature[]> SchedulerInstalledFeatures(HttpClient actor)
    {
        var features = new List<ManagementFeature>();
        string? cursor = null;
        do
        {
            using HttpResponseMessage response = await actor.GetAsync("service-features?pageSize=32"
                + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            ManagementServiceFeaturePage page = ManagementWire.DecodeResponse<ManagementServiceFeaturePage>(await response.Content.ReadAsByteArrayAsync())!;
            features.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(features.Count, features.Select(item => item.OperationId).Distinct(StringComparer.Ordinal).Count());
        return features.ToArray();
    }

    // The original optional interface forwards real native CRUD but deliberately implements
    // none of the additive admission/history/support members, matching a retained substitute.
    private sealed class SchedulerOriginalCompanion(IManagementSchedulerBackend native) : IManagementSchedulerBackend
    {
        public bool SchedulerSelected => native.SchedulerSelected;
        public ManagementSchedulerWireLimits SchedulerWireLimits => native.SchedulerWireLimits;
        public Task<ManagementStoreResult<ManagementSchedulerCatalogState>> ReadSchedulerCatalogAsync(CancellationToken token = default) => native.ReadSchedulerCatalogAsync(token);
        public Task<ManagementStoreResult<IReadOnlyList<ManagementCapabilityDefinition>>> ReadSchedulerDefinitionsAsync(string app, ManagementCapabilityQuery? query, string? after, int take, CancellationToken token = default) => native.ReadSchedulerDefinitionsAsync(app, query, after, take, token);
        public Task<ManagementStoreResult<ManagementCapabilityDefinition>> ReadSchedulerDefinitionAsync(string app, ManagementCapabilityKey key, CancellationToken token = default) => native.ReadSchedulerDefinitionAsync(app, key, token);
        public Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>>> ReadSchedulerTriggersAsync(string app, string? after, int take, CancellationToken token = default) => native.ReadSchedulerTriggersAsync(app, after, take, token);
        public async Task<ManagementStoreResult<ManagementSchedulerTrigger>> ReadSchedulerTriggerAsync(string app, string id, CancellationToken token = default)
        {
            ManagementStoreResult<ManagementSchedulerTrigger> result = await native.ReadSchedulerTriggerAsync(app, id, token);
            return result.Value is { } value ? result with
            {
                Value = value with
                {
                    Actions = null
                }
            } : result;
        }
        public Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>>> ReadSchedulerTasksAsync(string app, string? after, int take, CancellationToken token = default) => native.ReadSchedulerTasksAsync(app, after, take, token);
        public async Task<ManagementStoreResult<ManagementSchedulerTask>> ReadSchedulerTaskAsync(string app, string id, CancellationToken token = default)
        {
            ManagementStoreResult<ManagementSchedulerTask> result = await native.ReadSchedulerTaskAsync(app, id, token);
            return result.Value is { } value ? result with
            {
                Value = value with
                {
                    Actions = null
                }
            } : result;
        }
        public Task<ManagementStoreResult<ManagementSchedulerTaskPreview>> PreviewSchedulerTaskAsync(string app, ManagementSchedulerTaskPreviewCommand command, CancellationToken token = default) => native.PreviewSchedulerTaskAsync(app, command, token);
        public Task<ManagementSchedulerResponse> CreateSchedulerTriggerAsync(string app, string key, ManagementSchedulerTriggerCommand command, CancellationToken token = default) => native.CreateSchedulerTriggerAsync(app, key, command, token);
        public Task<ManagementSchedulerResponse> UpdateSchedulerTriggerAsync(string app, string id, string key, string match, ManagementSchedulerTriggerCommand command, CancellationToken token = default) => native.UpdateSchedulerTriggerAsync(app, id, key, match, command, token);
        public Task<ManagementSchedulerResponse> ChangeSchedulerTriggerStateAsync(string app, string id, string key, string match, ManagementSchedulerStateCommand command, CancellationToken token = default) => native.ChangeSchedulerTriggerStateAsync(app, id, key, match, command, token);
        public Task<ManagementSchedulerResponse> LookupSchedulerTriggerAsync(string app, string id, string key, CancellationToken token = default) => native.LookupSchedulerTriggerAsync(app, id, key, token);
        public Task<ManagementSchedulerResponse> CreateSchedulerTaskAsync(string app, string key, ManagementSchedulerTaskCommand command, CancellationToken token = default) => native.CreateSchedulerTaskAsync(app, key, command, token);
        public Task<ManagementSchedulerResponse> UpdateSchedulerTaskAsync(string app, string id, string key, string match, ManagementSchedulerTaskCommand command, CancellationToken token = default) => native.UpdateSchedulerTaskAsync(app, id, key, match, command, token);
        public Task<ManagementSchedulerResponse> ChangeSchedulerTaskStateAsync(string app, string id, string key, string match, ManagementSchedulerStateCommand command, CancellationToken token = default) => native.ChangeSchedulerTaskStateAsync(app, id, key, match, command, token);
        public Task<ManagementSchedulerResponse> LookupSchedulerTaskAsync(string app, string id, string key, CancellationToken token = default) => native.LookupSchedulerTaskAsync(app, id, key, token);
    }
}
