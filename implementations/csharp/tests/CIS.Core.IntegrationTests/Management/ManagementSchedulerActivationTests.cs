using System.Net;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationCatalogTests;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationDistributionTests;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed class ManagementSchedulerActivationTests
{
    private static readonly ManagementConfigurationShape SettingsShape = new("object", false,
        [new("Greeting", true, new("string", false)), new("Enabled", true, new("boolean", false))]);
    private static readonly ManagementCapabilityKey ProviderKey = new("managed-b", "triggerProvider", "maintenance", "source", "1");
    private static readonly ManagementCapabilityKey JobKey = new("managed-a", "job", "maintenance", "reconcile", "1");
    private static readonly ManagementSchedulerActor Actor = new("user", "native-test", "scheduler-operator");

    [TestMethod]
    public async Task PromotionRequiresExactNativeOwnerAdoptionWhileDesiredAndActiveSnapshotsRemainIndependent()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected, adoptJob: false);
        string id = Guid.NewGuid().ToString("D");
        ManagementSchedulerTaskDraft original = Draft(setup, "Reconcile customers");
        ManagementSchedulerTaskPreview waiting = await Preview(setup, original);
        Assert.IsFalse(waiting.Valid);
        Assert.IsTrue(waiting.Issues.Any(issue => issue.Code == "management.scheduler.owner_adoption_pending"));
        await Save(fixture, setup, id, "*", original, waiting, create: true);
        ManagementSchedulerTask desired = await Read(setup, id);
        Assert.AreEqual("1", desired.DesiredRevision);
        Assert.IsNull(desired.ActiveRevision);
        Assert.AreEqual("pending", desired.State);
        SchedulerEffect denied = await State(fixture, setup, desired, "activate");
        Assert.AreEqual("management.scheduler.owner_adoption_pending", denied.RejectionCode);
        Assert.IsNull((await Read(setup, id)).ActiveRevision);

        await Report(fixture, setup.JobRegistration, setup.JobSettings, "1", "PendingRestart", live: true);
        Assert.IsFalse((await Preview(setup, original, id)).Valid, "Restart-required adoption has not applied the selected settings.");
        await Report(fixture, setup.JobRegistration, setup.JobSettings, "2", "Applied", live: true);
        Assert.IsTrue((await Preview(setup, original, id)).Valid);
        await Applied(State(fixture, setup, await Read(setup, id), "activate"));
        ManagementSchedulerTask active = await Read(setup, id);
        Assert.AreEqual("active", active.State);
        Assert.AreEqual("1", active.ActiveRevision);
        Assert.AreEqual(original.Name, active.ActiveSnapshot!.Definition.Name);
        Assert.AreEqual(JsonSerializer.Serialize(active.Definition), JsonSerializer.Serialize(active.ActiveSnapshot.Definition));

        ManagementSchedulerTaskDraft edited = original with
        {
            Name = "Reconcile changed customers"
        };
        await Save(fixture, setup, id, active.ETag, edited, await Preview(setup, edited, id), create: false);
        ManagementSchedulerTask pending = await Read(setup, id);
        Assert.AreEqual("2", pending.DesiredRevision);
        Assert.AreEqual("1", pending.ActiveRevision);
        Assert.AreEqual(edited.Name, pending.Definition.Name);
        Assert.AreEqual(original.Name, pending.ActiveSnapshot!.Definition.Name);
        Assert.AreEqual("pending", pending.State);
        await Report(fixture, setup.JobRegistration, setup.JobSettings, "3", "Faulted", live: false);
        Assert.AreEqual("management.scheduler.owner_adoption_pending", (await State(fixture, setup, pending, "activate")).RejectionCode);
        Assert.AreEqual("1", (await Read(setup, id)).ActiveRevision, "Failed promotion must preserve the previous executable snapshot.");
        await Report(fixture, setup.JobRegistration, setup.JobSettings, "4", "Applied", live: true);
        await Sql(fixture, $"UPDATE {Table(fixture, "configuration_adoption")} SET received_at=clock_timestamp()-interval '1 day' WHERE registration_id='{setup.JobRegistration}'::uuid");
        Assert.AreEqual("management.scheduler.owner_adoption_pending", (await State(fixture, setup, pending, "activate")).RejectionCode);
        await Report(fixture, setup.JobRegistration, setup.JobSettings, "5", "Applied", live: true);
        await Applied(State(fixture, setup, await Read(setup, id), "activate"));
        ManagementSchedulerTask promoted = await Read(setup, id);
        Assert.AreEqual("2", promoted.ActiveRevision);
        Assert.AreEqual(edited.Name, promoted.ActiveSnapshot!.Definition.Name);
        Assert.AreEqual("management.scheduler.precondition_failed", (await State(fixture, setup, pending, "disable")).RejectionCode);
        await Applied(State(fixture, setup, promoted, "disable"));
        Assert.IsNull((await Read(setup, id)).ActiveRevision);
        Assert.AreEqual(2L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task_revision")}"));
    }

    [TestMethod]
    public async Task TriggerAndSharedConfigurationChangesInvalidateEveryAffectedTaskWithoutOverwritingConcurrentDesiredEdits()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        var ids = new[] { Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D") };
        foreach (string id in ids)
        {
            ManagementSchedulerTaskDraft draft = Draft(setup, "Original " + id[..8]);
            await Save(fixture, setup, id, "*", draft, await Preview(setup, draft), create: true);
            await Applied(State(fixture, setup, await Read(setup, id), "activate"));
        }
        ManagementSchedulerTask before = await Read(setup, ids[0]);
        ManagementSchedulerTaskDraft edit = before.Definition with
        {
            Name = "Concurrent desired change"
        };
        ManagementSchedulerTaskPreview stale = await Preview(setup, edit, ids[0]);
        ManagementSchedulerTrigger source = (await setup.Store.ReadSchedulerTriggerAsync(fixture.ApplicationB, setup.TriggerId, CancellationToken.None)).Value!;
        await Applied(Mutate(fixture, context => setup.Store.DecideSchedulerTriggerAsync(context,
            new(fixture.ApplicationB, source.ETag, false, new(1, setup.TriggerId, source.Definition with
            {
                Name = "Changed shared source"
            }, "Update source")), Actor, selected, CancellationToken.None)));
        SchedulerEffect refused = await Mutate(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
            new(fixture.ApplicationA, before.ETag, false, new(1, ids[0], edit, "Stale preview", stale.TriggerETag, stale.DraftDigest)), Actor, selected, CancellationToken.None));
        Assert.AreEqual("management.scheduler.preview_stale", refused.RejectionCode);
        foreach (string id in ids)
        {
            ManagementSchedulerTask row = await Read(setup, id);
            Assert.AreEqual("pending", row.State);
            Assert.AreEqual("1", row.ActiveRevision);
            Assert.AreEqual("1", row.DesiredRevision);
            Assert.AreEqual("revalidation_required", row.WaitingReason);
        }
        await Save(fixture, setup, ids[0], before.ETag, edit, await Preview(setup, edit, ids[0]), create: false);
        ManagementSchedulerTask preserved = await Read(setup, ids[0]);
        HttpClient actor = fixture.Client("operator-a");
        ManagementConfigurationAssignmentMap oldMap = await Map(actor, fixture.ApplicationA);
        string replacement = (await CreateRelease(actor, fixture.ApplicationA, oldMap.ETag, "new-settings-release",
            new(1, new("absent"), new("absent"), "A new selected release"))).Result!.ReleaseId!;
        await Assign(actor, fixture.ApplicationA, oldMap.ETag, "new-settings-map", new(1, "replace", replacement, [], "Change shared settings selection"));
        ManagementSchedulerTask retained = await Read(setup, ids[0]);
        Assert.AreEqual(preserved.ETag, retained.ETag);
        Assert.AreEqual("2", retained.DesiredRevision);
        Assert.AreEqual(edit.Name, retained.Definition.Name);
        Assert.AreEqual("1", retained.ActiveRevision);
        Assert.AreEqual("management.scheduler.configuration_precondition_failed", (await State(fixture, setup, retained, "activate")).RejectionCode);
        Assert.AreEqual("1", (await Read(setup, ids[1])).ActiveRevision);
    }

    [TestMethod]
    public async Task OneCurrentETagWinsConcurrentPromotionAndDesiredEdit()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        string id = Guid.NewGuid().ToString("D");
        ManagementSchedulerTaskDraft first = Draft(setup, "Original desired");
        await Save(fixture, setup, id, "*", first, await Preview(setup, first), create: true);
        ManagementSchedulerTask current = await Read(setup, id);
        ManagementSchedulerTaskDraft edit = first with
        {
            Name = "Racing desired edit"
        };
        ManagementSchedulerTaskPreview preview = await Preview(setup, edit, id);
        SchedulerEffect[] effects = await Task.WhenAll(State(fixture, setup, current, "activate"),
            Mutate(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
                new(fixture.ApplicationA, current.ETag, false, new(1, id, edit, "Racing edit", preview.TriggerETag, preview.DraftDigest)),
                Actor, selected, CancellationToken.None)));
        Assert.HasCount(1, effects.Where(effect => effect.Decision is not null).ToArray());
        Assert.HasCount(1, effects.Where(effect => effect.RejectionCode == "management.scheduler.precondition_failed").ToArray());
        ManagementSchedulerTask winner = await Read(setup, id);
        Assert.IsTrue(winner.ActiveRevision == "1" && winner.DesiredRevision == "1"
            || winner.ActiveRevision is null && winner.DesiredRevision == "2");
    }

    [TestMethod]
    public async Task NativeDisabledDraftPagesStopBeforeTheirByteBudgetAndOversizedRetainedPairsRefuseReads()
    {
        ManagementConfigurationMember[] members = Enumerable.Range(0, 9)
            .Select(index => new ManagementConfigurationMember("F" + index, false, new("string", false))).ToArray();
        ManagementSchedulerOptions selected = Deployment(quota: 8L * 1024 * 1024, inputShape: new("object", false, members));
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        var ids = new List<string>();
        for (int index = 0; index < 3; index++)
        {
            string id = Guid.NewGuid().ToString("D");
            ids.Add(id);
            string text = JsonSerializer.Serialize(new string('x', 60_000));
            var large = new ManagementSchedulerTaskDraft("Large task " + index,
                new(setup.TriggerSettings.ApplicationId, setup.TriggerId), JobKey, new("constant", "customer-set"),
                members.Select(member => new ManagementSchedulerInputMapping("/" + member.Name, "constant", ConstantJson: text)).ToArray(),
                setup.JobSettings, setup.TriggerSettings, Enabled: false);
            ManagementSchedulerTaskPreview preview = await Preview(setup, large);
            Assert.IsFalse(preview.Valid);
            Assert.IsTrue(preview.Issues.Any(issue => issue.Code == "management.scheduler.input_too_large"));
            await Save(fixture, setup, id, "*", large, preview, create: true);
        }
        var seen = new List<string>();
        string? after = null;
        for (int index = 0; index < 3; index++)
        {
            ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>> page = await setup.Store.ReadSchedulerTasksAsync(fixture.ApplicationA, after, 500, CancellationToken.None);
            Assert.IsTrue(page.IsKnownCommitted, page.Code);
            Assert.HasCount(1, page.Value!);
            seen.Add(page.Value![0].TaskId);
            Assert.AreEqual(index < 2, page.HasMore);
            after = page.Value[0].TaskId;
        }
        CollectionAssert.AreEquivalent(ids, seen);
        ManagementSchedulerTask row = await Read(setup, ids[0]);
        Assert.AreEqual("disabled", row.State);
        SchedulerEffect refused = await State(fixture, setup, row, "activate");
        Assert.AreEqual("management.scheduler.disabled", refused.RejectionCode);
        ManagementSchedulerTask unchanged = await Read(setup, ids[0]);
        Assert.IsNull(unchanged.ActiveRevision);
        Assert.AreEqual(row.ETag, unchanged.ETag);
        Assert.AreEqual(row.DesiredRevision, unchanged.DesiredRevision);

        // The constants are stored draft metadata, not a runnable invocation: their combined
        // mapped input exceeds the separate 64 KiB execution bound. Complete output admission belongs to WORK-158.
        // Model a retained pair whose individual immutable rows fit but whose complete view cannot.
        // This fixture state grants no callback admission or successful promotion.
        ManagementSchedulerTask oversized = row with
        {
            ActiveRevision = row.DesiredRevision,
            ActiveSnapshot = new(row.DesiredRevision, row.Definition, row.ConfiguredBy, row.ChangedAtUtc),
            State = "active"
        };
        Assert.Throws<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(oversized));
        await Sql(fixture, $"UPDATE {Table(fixture, "scheduler_task")} SET active_revision=desired_revision,state='active',revalidation_required=false");
        ManagementStoreResult<ManagementSchedulerTask> exact = await setup.Store.ReadSchedulerTaskAsync(fixture.ApplicationA, ids[0], CancellationToken.None);
        Assert.AreEqual("management.scheduler.response_too_large", exact.Code);
        Assert.IsNull(exact.Value);
        ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>> impossible = await setup.Store.ReadSchedulerTasksAsync(fixture.ApplicationA, null, 500, CancellationToken.None);
        Assert.AreEqual("management.scheduler.response_too_large", impossible.Code);
        Assert.IsNull(impossible.Value, "An impossible first item must refuse, never return an empty advancing page.");
        Assert.IsFalse(impossible.HasMore);
    }

    [TestMethod]
    public async Task FullLogicalQuotaStillAllowsStopWithoutNewConfigurationHistoryOrChangedOriginalAttribution()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        string id = Guid.NewGuid().ToString("D");
        ManagementSchedulerTaskDraft draft = Draft(setup, "Stop at capacity");
        await Save(fixture, setup, id, "*", draft, await Preview(setup, draft), create: true);
        await Applied(State(fixture, setup, await Read(setup, id), "activate"));
        ManagementSchedulerTask beforeTask = await Read(setup, id);
        ManagementSchedulerTrigger beforeTrigger = (await setup.Store.ReadSchedulerTriggerAsync(fixture.ApplicationB, setup.TriggerId, CancellationToken.None)).Value!;
        ManagementSchedulerCatalogState before = (await setup.Store.ReadSchedulerCatalogAsync(selected, CancellationToken.None)).Value!;
        var full = new ManagementSchedulerOptions(selected.Definitions, before.UsedBytes, selected.WorkloadBindings);
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            ManagementSchedulerCatalogState applied = await setup.Store.ApplySchedulerCatalogAsync(owner.Context, full, CancellationToken.None);
            Assert.AreEqual(applied.QuotaBytes, applied.UsedBytes);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        setup = setup with
        {
            Selected = full
        };
        await Applied(State(fixture, setup, beforeTask, "disable"));
        await Applied(Mutate(fixture, context => setup.Store.ChangeSchedulerTriggerStateAsync(context,
            new(fixture.ApplicationB, setup.TriggerId, beforeTrigger.ETag, new(1, "disable", "Stop source at full quota")), Actor, full, CancellationToken.None)));
        ManagementSchedulerTrigger stopped = (await setup.Store.ReadSchedulerTriggerAsync(fixture.ApplicationB, setup.TriggerId, CancellationToken.None)).Value!;
        Assert.AreEqual("disabled", stopped.State);
        Assert.AreEqual(beforeTrigger.Revision, stopped.Revision);
        Assert.AreNotEqual(beforeTrigger.ETag, stopped.ETag);
        Assert.AreEqual(beforeTrigger.ConfiguredBy, stopped.ConfiguredBy);
        Assert.AreEqual(beforeTrigger.ChangedAtUtc, stopped.ChangedAtUtc);
        Assert.AreEqual(JsonSerializer.Serialize(beforeTrigger.Definition), JsonSerializer.Serialize(stopped.Definition));
        ManagementSchedulerTask stoppedTask = await Read(setup, id);
        Assert.IsNull(stoppedTask.ActiveRevision);
        Assert.AreEqual(beforeTask.DesiredRevision, stoppedTask.DesiredRevision);
        Assert.AreEqual(beforeTask.ConfiguredBy, stoppedTask.ConfiguredBy);
        Assert.AreEqual(before.UsedBytes, (await setup.Store.ReadSchedulerCatalogAsync(full, CancellationToken.None)).Value!.UsedBytes);
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_trigger_revision")}"));
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task_revision")}"));
    }

    [TestMethod]
    public async Task PreviewValidatesUnpublishedCandidatesWithoutMutatingConfigurationOrPromotingThem()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        ManagementSchedulerTaskDraft draft = Draft(setup, "Candidate preview");
        long publications = await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "configuration_publication")}");
        long releases = await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "configuration_release")}");
        ManagementSchedulerTaskPreview baseline = await Preview(setup, draft);
        ManagementSchedulerTaskPreview invalid = (await setup.Store.PreviewSchedulerTaskAsync(fixture.ApplicationA,
            new(1, draft, CandidateJobPayloadJson: "{\"Greeting\":99,\"Enabled\":true}"), selected, CancellationToken.None)).Value!;
        Assert.IsFalse(invalid.Valid);
        Assert.IsNotEmpty(invalid.Issues);
        ManagementSchedulerTaskPreview candidate = (await setup.Store.PreviewSchedulerTaskAsync(fixture.ApplicationA,
            new(1, draft, CandidateJobPayloadJson: "{\"Greeting\":\"Unpublished preview\",\"Enabled\":false}"), selected, CancellationToken.None)).Value!;
        Assert.AreNotEqual(baseline.DraftDigest, candidate.DraftDigest, "Candidate bytes must participate in preview identity.");
        Assert.AreNotEqual("eligible", candidate.ActivationState, "An unpublished candidate is not an adopted executable settings selection.");
        Assert.AreEqual(publications, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "configuration_publication")}"));
        Assert.AreEqual(releases, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "configuration_release")}"));
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task")}"));
    }

    [TestMethod]
    public async Task RequiredNestedInputMembersNeedCompleteChildCoverageOrOneValidatedWholeParentMapping()
    {
        var person = new ManagementConfigurationShape("object", false,
            [new("Name", true, new("string", false)), new("Age", true, new("number", false))]);
        ManagementSchedulerOptions selected = Deployment(inputShape: new("object", false, [new("Person", true, person)]));
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        ManagementSchedulerTaskPreview incomplete = await Preview(setup, Draft(setup, "Missing nested required member",
            [new("/Person/Name", "constant", ConstantJson: "\"Ada\"")]));
        Assert.IsFalse(incomplete.Valid);
        Assert.IsTrue(incomplete.Issues.Any(issue => issue.Code == "management.scheduler.required_input_missing" && issue.Path == "/Person/Age"));
        Assert.IsTrue((await Preview(setup, Draft(setup, "Complete child mappings",
            [new("/Person/Name", "constant", ConstantJson: "\"Ada\""), new("/Person/Age", "constant", ConstantJson: "42")]))).Valid);
        Assert.IsTrue((await Preview(setup, Draft(setup, "Whole parent mapping",
            [new("/Person", "constant", ConstantJson: "{\"Name\":\"Ada\",\"Age\":42}")]))).Valid);
        ManagementSchedulerTaskPreview overlapping = await Preview(setup, Draft(setup, "Parent and child conflict",
            [new("/Person", "constant", ConstantJson: "{\"Name\":\"Ada\",\"Age\":42}"), new("/Person/Name", "constant", ConstantJson: "\"Grace\"")]));
        Assert.IsFalse(overlapping.Valid);
        Assert.IsTrue(overlapping.Issues.Any(issue => issue.Code == "management.scheduler.mapper_unsupported"));
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task")}"));
    }

    [TestMethod]
    public async Task ConstantMappingsAcceptBooleanNullableAndArrayValuesButRejectDeclaredShapeMismatches()
    {
        var shape = new ManagementConfigurationShape("object", false,
            [new("Enabled", true, new("boolean", false)), new("Optional", true, new("string", true)),
                new("Tags", true, new("array", false, Element: new("string", false)))]);
        ManagementSchedulerOptions selected = Deployment(inputShape: shape);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        string id = Guid.NewGuid().ToString("D");
        ManagementSchedulerTaskDraft draft = Draft(setup, "Typed JSON constants",
            [new("/Enabled", "constant", ConstantJson: "true"), new("/Optional", "constant", ConstantJson: "null"),
                new("/Tags", "constant", ConstantJson: "[\"red\",\"blue\"]")]);
        ManagementSchedulerTaskPreview valid = await Preview(setup, draft);
        Assert.IsTrue(valid.Valid, string.Join(", ", valid.Issues.Select(issue => issue.Code)));
        await Save(fixture, setup, id, "*", draft, valid, create: true);
        await Applied(State(fixture, setup, await Read(setup, id), "activate"));
        ManagementSchedulerTask active = await Read(setup, id);
        Assert.AreEqual(active.DesiredRevision, active.ActiveRevision);
        Assert.IsNotNull(active.ActiveSnapshot);
        CollectionAssert.AreEqual(draft.InputMappings.Select(mapping => mapping.ConstantJson).ToArray(),
            active.ActiveSnapshot.Definition.InputMappings.Select(mapping => mapping.ConstantJson).ToArray());

        ManagementSchedulerTaskPreview wrongShape = await Preview(setup, Draft(setup, "String is not a boolean",
            [new("/Enabled", "constant", ConstantJson: "\"true\""), new("/Optional", "constant", ConstantJson: "null"),
                new("/Tags", "constant", ConstantJson: "[\"red\",\"blue\"]")]));
        Assert.IsFalse(wrongShape.Valid);
        Assert.IsTrue(wrongShape.Issues.Any(issue => issue.Path == "/Enabled" && issue.Code == "management.scheduler.input_invalid"));
        Assert.AreEqual(active.ETag, (await Read(setup, id)).ETag);
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task")}"));
    }

    [TestMethod]
    public async Task ExistingCleanupPrunesAnOldRegistrationAndUnreferencedReleaseWhileRetainingCapturedIdentityAndTaskSettings()
    {
        ManagementSchedulerOptions selected = Deployment();
        ManagementConfigurationOptions original = ManagementConfigurationCatalogTests.Deployment();
        var policy = new ManagementConfigurationOptions(JsonSerializer.Serialize(original.Manifest, ManagementConfigurationOptions.Json),
            original.QuotaBytes, retainedUnreferencedReleases: 0);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1, configuration: policy, scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        string id = Guid.NewGuid().ToString("D");
        ManagementSchedulerTaskDraft draft = Draft(setup, "Retained executable intent");
        await Save(fixture, setup, id, "*", draft, await Preview(setup, draft), create: true);
        await Applied(State(fixture, setup, await Read(setup, id), "activate"));
        string identity = await Text(fixture, $"SELECT encode(identity_body,'hex') FROM {Table(fixture, "scheduler_task_revision")} WHERE task_id='{id}'::uuid");
        string adoption = await Text(fixture, $"SELECT convert_from(adoption_body,'UTF8') FROM {Table(fixture, "scheduler_task_revision")} WHERE task_id='{id}'::uuid");
        using (JsonDocument proof = JsonDocument.Parse(adoption))
        {
            JsonElement retainedOwner = proof.RootElement.EnumerateArray().Single(item => item.GetProperty("selection").GetProperty("applicationId").GetString() == fixture.ApplicationA);
            JsonElement native = retainedOwner.GetProperty("adoption");
            Assert.AreEqual(setup.JobRegistration, native.GetProperty("registrationId").GetString());
            Assert.AreEqual("1", native.GetProperty("reportSequence").GetString());
            Assert.AreEqual("1", native.GetProperty("localRevision").GetString());
            Assert.IsTrue(ManagementWire.IsTimestamp(native.GetProperty("observedAtUtc").GetString()!));
            Assert.IsTrue(ManagementWire.IsTimestamp(native.GetProperty("receivedAtUtc").GetString()!));
            Assert.AreEqual("workload-a", native.GetProperty("identity").GetProperty("subject").GetString());
            Assert.AreEqual(setup.JobSettings.ReleaseId, retainedOwner.GetProperty("selection").GetProperty("releaseId").GetString());
            Assert.IsTrue(ManagementConfigurationWire.IsSha256(retainedOwner.GetProperty("sha256").GetString()!));
        }
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task_revision")} WHERE task_id='{id}'::uuid AND adoption_finalized"));
        HttpClient actor = fixture.Client("operator-a");
        ManagementConfigurationAssignmentMap map = await Map(actor, fixture.ApplicationA);
        string orphan = (await CreateRelease(actor, fixture.ApplicationA, map.ETag, "orphan-release", new(1, new("absent"), new("absent"), "Unreferenced release"))).Result!.ReleaseId!;
        string replacement = (await CreateRelease(actor, fixture.ApplicationA, map.ETag, "replacement-release", new(1, new("absent"), new("absent"), "Replacement release"))).Result!.ReleaseId!;
        await Assign(actor, fixture.ApplicationA, map.ETag, "replacement-map", new(1, "replace", replacement, [], "Advance current settings"));
        long journal = await ManagementConfigurationCatalogTests.Count(fixture, fixture.Options.OperationsSchema, "operation_journal");
        long outgoing = await ManagementConfigurationCatalogTests.Count(fixture, fixture.Options.MessagingSchema, "outbox");
        await Sql(fixture, $"UPDATE {Table(fixture, "management_registration")} SET registered_at=clock_timestamp()-interval '30 days',observation_received_at=NULL,inventory_received_at=NULL WHERE registration_id='{setup.JobRegistration}'::uuid");
        ManagementStoreResult<ManagementCleanupResult> cleanup = await setup.Store.CleanupAsync(fixture.Options.Persistence.CleanupBatchSize);
        Assert.IsTrue(cleanup.IsKnownCommitted, cleanup.Code);
        Assert.IsGreaterThanOrEqualTo(1, cleanup.Value!.RemovedRegistrations);
        Assert.IsGreaterThanOrEqualTo(1, cleanup.Value.RemovedConfigurationReleases);
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "management_registration")} WHERE registration_id='{setup.JobRegistration}'::uuid"));
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "configuration_release")} WHERE release_id='{orphan}'::uuid"));
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "configuration_release")} WHERE release_id='{setup.JobSettings.ReleaseId}'::uuid"));
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "configuration_publication")}"));
        Assert.AreEqual(identity, await Text(fixture, $"SELECT encode(identity_body,'hex') FROM {Table(fixture, "scheduler_task_revision")} WHERE task_id='{id}'::uuid"));
        Assert.AreEqual(adoption, await Text(fixture, $"SELECT convert_from(adoption_body,'UTF8') FROM {Table(fixture, "scheduler_task_revision")} WHERE task_id='{id}'::uuid"));
        ManagementSchedulerTask retained = await Read(setup, id);
        Assert.AreEqual("1", retained.ActiveRevision);
        Assert.AreEqual(setup.JobSettings, retained.ActiveSnapshot!.Definition.JobConfiguration);
        Assert.AreEqual(journal, await ManagementConfigurationCatalogTests.Count(fixture, fixture.Options.OperationsSchema, "operation_journal"));
        Assert.AreEqual(outgoing, await ManagementConfigurationCatalogTests.Count(fixture, fixture.Options.MessagingSchema, "outbox"));
    }

    [TestMethod]
    public async Task PreviewRejectsStaticallyKnownCompleteInputAbove64KiBEvenWhenEachConstantFits()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        string one = JsonSerializer.Serialize(new string('a', 40 * 1024));
        string two = JsonSerializer.Serialize(new string('b', 40 * 1024));
        ManagementSchedulerTaskDraft draft = Draft(setup, "Two individually legal constants",
            [new("/A", "constant", ConstantJson: one), new("/B", "constant", ConstantJson: two)]);
        ManagementSchedulerTaskPreview preview = await Preview(setup, draft);
        Assert.IsFalse(preview.Valid);
        Assert.IsTrue(preview.Issues.Any(issue => issue.Code == "management.scheduler.input_too_large"));
        Assert.AreNotEqual("eligible", preview.ActivationState);
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task")}"));
    }
    [TestMethod]
    public async Task PlainResourceFieldMappingRequiresAnActualStringFieldRatherThanObjectConversion()
    {
        var events = new ManagementConfigurationShape("object", false,
            [new("Customer", false, new("object", false, [new("Name", false, new("string", false))])),
                new("CustomerId", false, new("string", false))]);
        ManagementSchedulerOptions selected = Deployment(eventShape: events);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        ManagementSchedulerTaskDraft original = Draft(setup, "Explicit resource field contract");
        ManagementSchedulerTaskPreview composite = await Preview(setup, original with
        {
            Resource = new("field", EventPath: "/Customer")
        });
        Assert.IsFalse(composite.Valid);
        Assert.IsTrue(composite.Issues.Any(issue => issue.Code == "management.scheduler.mapper_unsupported"));
        Assert.IsTrue((await Preview(setup, original with
        {
            Resource = new("field", EventPath: "/CustomerId")
        })).Valid);
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task")}"));
    }

    [TestMethod]
    [DataRow("provider")]
    [DataRow("settings")]
    public async Task IncompatibleSourceReplacementCannotReplaceBindingsUsedByAnActiveTask(string changed)
    {
        var events = new ManagementConfigurationShape("object", false, [new("CustomerId", false, new("string", false))]);
        ManagementSchedulerOptions selected = Deployment(eventShape: events);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        Setup setup = await Prepare(fixture, selected);
        string id = Guid.NewGuid().ToString("D");
        ManagementSchedulerTaskDraft draft = Draft(setup, "Retain the coherent active source") with
        {
            Resource = new("field", EventPath: "/CustomerId")
        };
        await Save(fixture, setup, id, "*", draft, await Preview(setup, draft), create: true);
        await Applied(State(fixture, setup, await Read(setup, id), "activate"));
        ManagementSchedulerTask active = await Read(setup, id);
        ManagementSchedulerTrigger original = (await setup.Store.ReadSchedulerTriggerAsync(fixture.ApplicationB, setup.TriggerId, CancellationToken.None)).Value!;
        ManagementSchedulerTriggerDraft replacement = original.Definition;
        if (changed == "provider")
        {
            string nextSource = Guid.NewGuid().ToString("D");
            await Applied(Mutate(fixture, context => setup.Store.DecideSchedulerTriggerAsync(context,
                new(fixture.ApplicationB, "*", true, new(1, nextSource, original.Definition with
                {
                    Name = "Next desired source"
                }, "Create another configured source")),
                Actor, selected, CancellationToken.None)));
            ManagementSchedulerTaskDraft moved = active.Definition with
            {
                Trigger = new(fixture.ApplicationB, nextSource)
            };
            await Save(fixture, setup, id, active.ETag, moved, await Preview(setup, moved, id), create: false);
            active = await Read(setup, id);
            Assert.AreEqual(nextSource, active.Definition.Trigger.TriggerId);
            Assert.AreEqual(setup.TriggerId, active.ActiveSnapshot!.Definition.Trigger.TriggerId);
            var nextProvider = new ManagementCapabilityDefinition(new("managed-b", "triggerProvider", "maintenance", "source", "2"),
                "Changed source event contract", ["inspect", "createConfigured", "configure"],
                configurationContract: new("shared.settings", "1", SettingsShape), eventContract: new("source.event", 2),
                eventShape: new("object", false, [new("CustomerId", false, new("object", false, []))]));
            selected = new ManagementSchedulerOptions(selected.Definitions.Append(nextProvider).ToArray(), selected.QuotaBytes, selected.WorkloadBindings);
            await using ILocalTransaction deployment = await fixture.Transactions.BeginAsync("management");
            await setup.Store.ApplySchedulerCatalogAsync(deployment.Context, selected, CancellationToken.None);
            Assert.AreEqual(TransactionOutcome.Committed, (await deployment.CommitAsync()).Outcome);
            setup = setup with
            {
                Selected = selected
            };
            replacement = replacement with
            {
                Provider = nextProvider.Key
            };
        }
        else
        {
            HttpClient actor = fixture.Client("operator-a");
            ManagementConfigurationAssignmentMap map = await Map(actor, fixture.ApplicationB);
            string release = (await CreateRelease(actor, fixture.ApplicationB, map.ETag, "replacement-source-settings",
                new(1, new("absent"), new("absent"), "New exact source settings"))).Result!.ReleaseId!;
            ManagementConfigurationOperationResult assigned = await Assign(actor, fixture.ApplicationB, map.ETag, "replacement-source-map",
                new(1, "replace", release, [], "Owner adopts the changed source selection"));
            var selection = new ManagementSchedulerSettingsSelection(fixture.ApplicationB, "shared.settings", "1", release, assigned.Result!.Generation!);
            await Report(fixture, setup.TriggerRegistration, selection, "2", "Applied", live: true, workload: "workload-b");
            replacement = replacement with
            {
                Configuration = selection
            };
        }
        ManagementSchedulerCatalogState before = (await setup.Store.ReadSchedulerCatalogAsync(selected, CancellationToken.None)).Value!;
        long revisions = await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_trigger_revision")}");
        var command = new ManagementSchedulerTriggerCommand(1, setup.TriggerId, replacement, "Do not invalidate an active event binding");
        SchedulerEffect refused = await Mutate(fixture, context => setup.Store.DecideSchedulerTriggerAsync(context,
            new(fixture.ApplicationB, original.ETag, false, command), Actor, selected, CancellationToken.None));
        Assert.AreEqual("management.scheduler.active_binding_conflict", refused.RejectionCode);
        Assert.IsNull(refused.Decision);
        Assert.AreEqual(before, (await setup.Store.ReadSchedulerCatalogAsync(selected, CancellationToken.None)).Value);
        Assert.AreEqual(revisions, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_trigger_revision")}"));
        ManagementSchedulerTrigger retainedSource = (await setup.Store.ReadSchedulerTriggerAsync(fixture.ApplicationB, setup.TriggerId, CancellationToken.None)).Value!;
        Assert.AreEqual(original.Revision, retainedSource.Revision);
        Assert.AreEqual(original.ETag, retainedSource.ETag);
        Assert.AreEqual(original.State, retainedSource.State);
        Assert.AreEqual(JsonSerializer.Serialize(original.Definition), JsonSerializer.Serialize(retainedSource.Definition));
        ManagementSchedulerTask retainedTask = await Read(setup, id);
        Assert.AreEqual(active.ActiveRevision, retainedTask.ActiveRevision);
        Assert.AreEqual(active.DesiredRevision, retainedTask.DesiredRevision);
        Assert.AreEqual(active.ETag, retainedTask.ETag);
        Assert.AreEqual(JsonSerializer.Serialize(active.ActiveSnapshot), JsonSerializer.Serialize(retainedTask.ActiveSnapshot));

        await Applied(State(fixture, setup, retainedTask, "disable"));
        await Applied(Mutate(fixture, context => setup.Store.DecideSchedulerTriggerAsync(context,
            new(fixture.ApplicationB, original.ETag, false, command), Actor, selected, CancellationToken.None)));
        ManagementSchedulerTrigger promoted = (await setup.Store.ReadSchedulerTriggerAsync(fixture.ApplicationB, setup.TriggerId, CancellationToken.None)).Value!;
        Assert.AreEqual("2", promoted.Revision);
        Assert.AreEqual(JsonSerializer.Serialize(replacement), JsonSerializer.Serialize(promoted.Definition));
        Assert.IsNull((await Read(setup, id)).ActiveRevision);
    }
    private static ManagementSchedulerOptions Deployment(long quota = 2L * 1024 * 1024,
        ManagementConfigurationShape? inputShape = null, ManagementConfigurationShape? eventShape = null)
    {
        var contract = new ManagementConfigurationContractReference("shared.settings", "1", SettingsShape);
        var execution = new CIS.Messaging.MessageContract("reconcile.execution", 1);
        return ManagementSchedulerPersistenceTests.Deployment(
        [
            new(ProviderKey, "Shared source", ["inspect", "createConfigured", "configure"], configurationContract: contract,
                eventContract: new("source.event", 1), eventShape: eventShape ?? new("object", false, [])),
            new(JobKey, "Reconcile customers", ["inspect", "configure"], configurationContract: contract,
                inputContract: new("reconcile.input", 1), inputShape: inputShape ?? new("object", false,
                    [new("A", false, new("string", false)), new("B", false, new("string", false)), new("C", false, new("string", false))]),
                executionSupport: new(execution, [execution], [execution], operationName: "ReconcileCustomers"))
        ], quota);
    }

    private static async Task<Setup> Prepare(ManagementHostFixture fixture, ManagementSchedulerOptions selected, bool adoptJob = true)
    {
        HttpClient actor = fixture.Client("operator-a");
        await Apply(actor, await Catalog(actor), "scheduler-catalog");
        string source = (await Definitions(actor)).Items.Single(row => row.Kind == "common").SourceId;
        string publication = await PublishValue(actor, source, "scheduler-common-source", "{\"Greeting\":\"Captured scheduler settings\"}");
        var selections = new List<ManagementSchedulerSettingsSelection>();
        foreach (string application in new[] { fixture.ApplicationA, fixture.ApplicationB })
        {
            ManagementConfigurationAssignmentMap map = await Map(actor, application);
            string release = (await CreateRelease(actor, application, map.ETag, "release-" + application,
                new(1, new("present", publication), new("absent"), "Explicit scheduler settings"))).Result!.ReleaseId!;
            await Assign(actor, application, map.ETag, "assign-" + application, new(1, "replace", release, [], "Select scheduler settings"));
            selections.Add(new(application, "shared.settings", "1", release, "1"));
        }
        string jobRegistration = await Register(fixture.Client("workload-a"), "scheduler-job-owner");
        string triggerRegistration = await Register(fixture.Client("workload-b"), "scheduler-source-owner");
        await Report(fixture, triggerRegistration, selections[1], "1", "Applied", live: true, workload: "workload-b");
        if (adoptJob)
        {
            await Report(fixture, jobRegistration, selections[0], "1", "Applied", live: true);
        }
        PostgreSqlManagementStore store = fixture.CreateSetupStore();
        string trigger = Guid.NewGuid().ToString("D");
        await Applied(Mutate(fixture, context => store.DecideSchedulerTriggerAsync(context,
            new(fixture.ApplicationB, "*", true, new(1, trigger, new("Shared source", ProviderKey, selections[1], true), "Create configured source")),
            Actor, selected, CancellationToken.None)));
        return new(fixture.ApplicationA, trigger, jobRegistration, selections[0], selections[1], store, selected, triggerRegistration);
    }

    private static ManagementSchedulerTaskDraft Draft(Setup setup, string name, IReadOnlyList<ManagementSchedulerInputMapping>? mappings = null)
        => new(name, new(setup.TriggerSettings.ApplicationId, setup.TriggerId), JobKey, new("constant", "customer-set"), mappings ?? [],
            setup.JobSettings, setup.TriggerSettings, Enabled: true);

    private static async Task<ManagementSchedulerTaskPreview> Preview(Setup setup, ManagementSchedulerTaskDraft draft, string? id = null)
    {
        ManagementStoreResult<ManagementSchedulerTaskPreview> result = await setup.Store.PreviewSchedulerTaskAsync(setup.ApplicationId,
            new(1, draft, TaskId: id), setup.Selected, CancellationToken.None);
        Assert.IsTrue(result.IsKnownCommitted, result.Code);
        return result.Value!;
    }

    private static Task Save(ManagementHostFixture fixture, Setup setup, string id, string etag,
        ManagementSchedulerTaskDraft draft, ManagementSchedulerTaskPreview preview, bool create)
        => Applied(Mutate(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
            new(setup.ApplicationId, etag, create, new(1, id, draft, "Save exact desired revision", preview.TriggerETag, preview.DraftDigest)),
            Actor, setup.Selected, CancellationToken.None)));

    private static async Task<ManagementSchedulerTask> Read(Setup setup, string id)
    {
        ManagementStoreResult<ManagementSchedulerTask> result = await setup.Store.ReadSchedulerTaskAsync(setup.ApplicationId, id, CancellationToken.None);
        Assert.IsTrue(result.IsKnownCommitted, result.Code);
        return result.Value!;
    }

    private static Task<SchedulerEffect> State(ManagementHostFixture fixture, Setup setup, ManagementSchedulerTask task, string intent)
        => Mutate(fixture, context => setup.Store.ChangeSchedulerTaskStateAsync(context,
            new(setup.ApplicationId, task.TaskId, task.ETag, new(1, intent, "Native task state")), Actor, setup.Selected, CancellationToken.None));

    private static async Task<SchedulerEffect> Mutate(ManagementHostFixture fixture, Func<ILocalTransactionContext, Task<SchedulerEffect>> effect)
    {
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("management");
        SchedulerEffect result = await effect(owner.Context);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return result;
    }

    private static async Task Applied(Task<SchedulerEffect> operation)
    {
        SchedulerEffect result = await operation;
        Assert.IsNull(result.RejectionCode, result.RejectionCode);
        Assert.IsNotNull(result.Decision);
    }

    private static async Task<string> Register(HttpClient workload, string name)
    {
        string id = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(HttpMethod.Put, "registrations/" + id)
        {
            Content = new ByteArrayContent(ManagementWire.EncodeRequest(ManagementHostFixture.Request(name)))
        };
        request.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage response = await workload.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return id;
    }

    private static async Task Report(ManagementHostFixture fixture, string registration, ManagementSchedulerSettingsSelection selected,
        string sequence, string state, bool live, string workload = "workload-a")
    {
        var applied = new ManagementConfigurationAppliedVersion(selected.ReleaseId, selected.AssignmentGeneration, "1");
        var report = new ManagementConfigurationStatusReport(sequence, DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"),
            [new("shared.settings", "1", state == "PendingRestart" ? "RestartRequired" : "HotReload", state, live,
                new(selected.ReleaseId, selected.AssignmentGeneration), live ? applied : null, applied)]);
        using var request = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registration + "/configuration-status")
        {
            Content = new ByteArrayContent(ManagementConfigurationWire.EncodeRequest(report))
        };
        request.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage response = await fixture.Client(workload).SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string Table(ManagementHostFixture fixture, string table) => $"\"{fixture.Options.Persistence.Schema}\".\"{table}\"";

    private static async Task Sql(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> Scalar(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> Text(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private sealed record Setup(string ApplicationId, string TriggerId, string JobRegistration,
        ManagementSchedulerSettingsSelection JobSettings, ManagementSchedulerSettingsSelection TriggerSettings,
        PostgreSqlManagementStore Store, ManagementSchedulerOptions Selected, string TriggerRegistration);
}
