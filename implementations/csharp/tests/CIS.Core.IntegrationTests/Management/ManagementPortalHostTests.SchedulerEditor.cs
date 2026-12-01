using System.Globalization;
using System.Net;
using System.Text.Json;
using CIS.Configuration;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Transactions;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementPortalHostTests
{
    [TestMethod]
    public async Task ActualScheduledTaskEditorPreservesDraftsPublishesSettingsAndRecoversItsOriginalTaskChange()
        => await RunFixtureAsync(browser: true, schedulerEditor: true);

    private sealed record PortalSchedulerEditorSeed(string TriggerId, string TriggerName,
        ManagementCapabilityKey Job, ManagementCapabilityKey AlternateJob, string JobName,
        string BaselineReleaseId, string RegistrationId, ManagementRegistrationRequest RegistrationRequest);

    private static ManagementSchedulerOptions PortalSchedulerEditorDeployment(string workloadIssuer)
    {
        var settings = new ManagementConfigurationContractReference("shared.settings", "1", new("object", false,
            [new("Greeting", true, new("string", false)), new("Enabled", true, new("boolean", false)), new("Count", true, new("integer", false))]));
        var input = new ManagementConfigurationShape("object", false, [new("InvoiceId", true, new("string", false))]);
        var execution = new MessageContract("portal.invoice.execution", 1);
        return new(
        [
            new(new("managed-a", "job", "billing", "invoice.reconcile", "1"), "Invoice reconciliation", ["inspect", "configure", "manual"],
                configurationContract: settings, inputContract: new("portal.invoice.input", 1), inputShape: input,
                executionSupport: new(execution, [execution], [], operationName: "PortalInvoiceReconcile")),
            new(new("managed-a", "job", "billing", "invoice.reconcile", "2"), "Invoice reconciliation v2", ["inspect", "configure", "manual"],
                configurationContract: settings, inputContract: new("portal.invoice.input", 1), inputShape: input,
                executionSupport: new(execution, [execution], [], operationName: "PortalInvoiceReconcile")),
            new(new("managed-a", "triggerProvider", "billing", "invoice.published", "1"), "Published invoice events", ["inspect", "configure", "createConfigured"],
                configurationContract: settings, eventContract: new("portal.invoice.event", 1), eventShape: input)
        ], 8L * 1024 * 1024 * 1024, PortalSchedulerBindings(workloadIssuer));
    }

    private static async Task<PortalSchedulerEditorSeed> SeedPortalSchedulerEditorAsync(ManagementHostFixture fixture,
        HttpClient actor, ManagementConfigurationDefinition application)
    {
        ManagementConfigurationAssignmentMap map = await ManagementConfigurationDistributionTests.Map(actor, fixture.ApplicationA);
        string publication = await ManagementConfigurationDistributionTests.PublishValue(actor, application.SourceId, Guid.NewGuid().ToString("D"),
            """{"Greeting":"Initial Task defaults","Enabled":true,"Count":1}""");
        string release = (await ManagementConfigurationDistributionTests.CreateRelease(actor, fixture.ApplicationA, map.ETag,
            Guid.NewGuid().ToString("D"), new(1, new("absent"), new("present", publication), "Initial editor settings"))).Result!.ReleaseId!;
        ManagementConfigurationOperationResult assigned = await ManagementConfigurationDistributionTests.Assign(actor, fixture.ApplicationA,
            map.ETag, Guid.NewGuid().ToString("D"), new(1, "replace", release, [], "Select initial editor settings"));
        string registration = Guid.NewGuid().ToString("D");
        ManagementRegistrationRequest registrationRequest = ManagementHostFixture.Request("portal-scheduler-owner");
        ManagementSchedulerOptions selected = fixture.Options.Scheduler!;
        ManagementCapabilityKey job = selected.Definitions.Single(item => item.Key.Kind == "job" && item.Key.ExecutionScope == "billing" && item.Key.DefinitionVersion == "1").Key;
        ManagementCapabilityKey alternate = selected.Definitions.Single(item => item.Key.Kind == "job" && item.Key.ExecutionScope == "billing" && item.Key.DefinitionVersion == "2").Key;
        ManagementCapabilityKey provider = selected.Definitions.Single(item => item.Key.Kind == "triggerProvider" && item.Key.ExecutionScope == "billing").Key;
        string trigger = Guid.NewGuid().ToString("D");
        const string triggerName = "Configured invoice source";
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            PostgreSqlManagementStore store = fixture.CreateSetupStore();
            await store.ApplySchedulerCatalogAsync(owner.Context, selected, CancellationToken.None);
            SchedulerEffect effect = await store.DecideSchedulerTriggerAsync(owner.Context,
                new(fixture.ApplicationA, "*", true, new(1, trigger,
                    new(triggerName, provider, new(fixture.ApplicationA, "shared.settings", "1", release, assigned.Result!.Generation!), true), "Initial configured editor source")),
                new("user", ManagementHostFixture.Issuer, "operator-a"), selected, CancellationToken.None);
            Assert.IsNull(effect.RejectionCode);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        return new(trigger, triggerName, job, alternate, "Invoice reconciliation", release, registration, registrationRequest);
    }

    private static async Task VerifyPortalSchedulerEditorSelectorsAsync(ManagementHostFixture fixture, HttpClient actor,
        PortalSchedulerEditorSeed seed)
    {
        // Read through the final signed Entra actor and the real native list APIs.
        // A successful store seed alone does not establish current list authority.
        using HttpResponseMessage triggerResponse = await actor.GetAsync("applications/" + fixture.ApplicationA + "/scheduler/triggers?pageSize=25");
        Assert.AreEqual(HttpStatusCode.OK, triggerResponse.StatusCode, "The final native actor must read its configured source page.");
        ManagementPage<ManagementSchedulerTrigger>? triggers = ManagementSchedulerWire.DecodeResponse<ManagementPage<ManagementSchedulerTrigger>>(
            await triggerResponse.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(triggers);
        Assert.AreEqual(1, triggers.Items.Count(item => item.ApplicationId == fixture.ApplicationA && item.TriggerId == seed.TriggerId),
            $"The actual native source page returned {triggers.Items.Count} rows but must contain the exact seeded source.");

        using HttpResponseMessage jobResponse = await actor.GetAsync("applications/" + fixture.ApplicationA + "/capability-definitions?kind=job&pageSize=25");
        Assert.AreEqual(HttpStatusCode.OK, jobResponse.StatusCode, "The final native actor must read its registered Job page.");
        ManagementPage<ManagementCapabilityDefinition>? jobs = ManagementSchedulerWire.DecodeResponse<ManagementPage<ManagementCapabilityDefinition>>(
            await jobResponse.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(jobs);
        Assert.AreEqual(1, jobs.Items.Count(item => item.Key == seed.Job),
            $"The actual native Job page returned {jobs.Items.Count} rows but must contain the exact selected Job version.");
        Assert.AreEqual(1, jobs.Items.Count(item => item.Key == seed.AlternateJob),
            "The independently selectable second Job version must also be present without inferring it from inventory.");
    }

    private static async Task ReportPortalSchedulerAdoptionAsync(HttpClient workload, string registration,
        ManagementRegistrationRequest registrationRequest, string release, string generation, string sequence, string state, CancellationToken token = default,
        string configurationId = "shared.settings", string schemaVersion = "1")
    {
        using (HttpResponseMessage renewed = await ManagementServiceTests.Put(workload, "registrations/" + registration,
            registrationRequest))
        {
            Assert.AreEqual(HttpStatusCode.OK, renewed.StatusCode, await renewed.Content.ReadAsStringAsync(token));
        }
        var applied = new ManagementConfigurationAppliedVersion(release, generation, sequence);
        var report = new ManagementConfigurationStatusReport(sequence, DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
            [new(configurationId, schemaVersion, "HotReload", state, true, new(release, generation), applied, applied)]);
        using var request = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registration + "/configuration-status")
        {
            Content = new ByteArrayContent(ManagementConfigurationWire.EncodeRequest(report))
        };
        request.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage observed = await workload.SendAsync(request, token);
        Assert.AreEqual(HttpStatusCode.OK, observed.StatusCode, await observed.Content.ReadAsStringAsync(token));
    }

    private sealed record PortalSchedulerAdoptionProof(string? ReleaseId, long Revision, string Greeting, int Count);

    private sealed class PortalSchedulerSettings : ConfigurationObject
    {
        public PortalSchedulerSettings()
        {
        }
        public string Greeting { get; set; } = "PORTAL_PRIVATE_DEFAULT";
        public bool Enabled { get; set; } = true;
        public int Count
        {
            get; set;
        }
    }

    private static Task<PortalSchedulerAdoptionProof> ObservePortalSchedulerAdoptionAsync(ManagementHostFixture fixture,
        HttpClient actor, HttpClient workload, PortalSchedulerEditorSeed seed, CancellationToken token)
        => ObservePortalSchedulerSettingsAdoptionAsync<PortalSchedulerSettings, PortalSchedulerAdoptionProof>(fixture, actor, workload,
            seed.RegistrationId, seed.RegistrationRequest, "shared.settings", "1", "FirstHost",
            (release, revision, settings) => new(release, revision, settings.Greeting, settings.Count), token);

    private static async Task<TProof> ObservePortalSchedulerSettingsAdoptionAsync<TSettings, TProof>(ManagementHostFixture fixture,
        HttpClient actor, HttpClient workload, string registrationId, ManagementRegistrationRequest registrationRequest,
        string configurationId, string schemaVersion, string hostApplicationName, Func<string?, long, TSettings, TProof> proof,
        CancellationToken token, Action<TSettings>? validator = null, Action? refreshCredentials = null,
        Func<bool>? canAdopt = null, string? applicationId = null,
        Func<CancellationToken, Task>? afterApplied = null) where TSettings : ConfigurationObject
    {
        string ownerApplicationId = applicationId ?? fixture.ApplicationA;
        ConfigurationCatalog catalog = ConfigurationCatalog.Create([typeof(TSettings)], new ConfigurationOptions(hostApplicationName)
        {
            Validators = validator is null ? new Dictionary<Type, Action<IConfigurationObject>>()
                : new Dictionary<Type, Action<IConfigurationObject>> { [typeof(TSettings)] = value => validator((TSettings)value) }
        });
        ConfigurationEntry entry = catalog.Entries.Single();
        var pipeline = new ConfigurationValuePipeline();
        string? last = null;
        DateTimeOffset renewedAt = DateTimeOffset.MinValue;
        DateTimeOffset reportedAt = DateTimeOffset.MinValue;
        string? acceptedRelease = null;
        int sequence = 1;
        using var interval = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await interval.WaitForNextTickAsync(token))
            {
                if (DateTimeOffset.UtcNow - renewedAt > TimeSpan.FromSeconds(5))
                {
                    refreshCredentials?.Invoke();
                }
                using HttpResponseMessage mapResponse = await actor.GetAsync("applications/" + ownerApplicationId + "/configuration/"
                    + configurationId + "/assignments?schemaVersion=" + schemaVersion, token);
                Assert.AreEqual(HttpStatusCode.OK, mapResponse.StatusCode, await mapResponse.Content.ReadAsStringAsync(token));
                ManagementConfigurationAssignmentMap map = await ManagementConfigurationCatalogTests.Decode<ManagementConfigurationAssignmentMap>(mapResponse);
                if (DateTimeOffset.UtcNow - renewedAt > TimeSpan.FromSeconds(5))
                {
                    using HttpResponseMessage renewed = await ManagementServiceTests.Put(workload, "registrations/" + registrationId,
                        registrationRequest);
                    Assert.AreEqual(HttpStatusCode.OK, renewed.StatusCode);
                    renewedAt = DateTimeOffset.UtcNow;
                }
                if (map.DefaultReleaseId is null || map.Generation is null
                    || map.Generation == last && DateTimeOffset.UtcNow - reportedAt < TimeSpan.FromSeconds(5))
                {
                    continue;
                }
                using HttpResponseMessage controlResponse = await workload.GetAsync("registrations/" + registrationId + "/control?attemptId=" + Guid.NewGuid().ToString("D"), token);
                Assert.AreEqual(HttpStatusCode.OK, controlResponse.StatusCode);
                ManagementControlConfirmation control = ManagementWire.DecodeResponse<ManagementControlConfirmation>(await controlResponse.Content.ReadAsByteArrayAsync(token))!;
                using HttpResponseMessage response = await workload.GetAsync("registrations/" + registrationId + "/configuration/" + configurationId + "?schemaVersion=" + schemaVersion, token);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(token));
                ManagementConfigurationSnapshotRead decoded = ManagementConfigurationWire.DecodeSnapshot(await response.Content.ReadAsByteArrayAsync(token),
                    new(control.AuthorityId, ownerApplicationId, "Development", registrationId, configurationId, schemaVersion, hostApplicationName));
                Assert.IsNotNull(decoded.Snapshot, decoded.FailureCode);
                ManagementConfigurationSnapshot snapshot = decoded.Snapshot;
                if (canAdopt?.Invoke() == false)
                {
                    // A test-owned hold delays actual application, never its native
                    // registration/control reads or an invented Applied observation.
                    continue;
                }
                using JsonDocument? lower = snapshot.CommonSource.PayloadJson is null ? null : JsonDocument.Parse(snapshot.CommonSource.PayloadJson);
                using JsonDocument? upper = snapshot.ApplicationSource.PayloadJson is null ? null : JsonDocument.Parse(snapshot.ApplicationSource.PayloadJson);
                // Actual native paired content is validated, applied to one real Configuration root,
                // and read through its actual reader before that owner reports Applied.
                bool changed = pipeline.Apply(entry, pipeline.Prepare(entry, lower?.RootElement, upper?.RootElement), token, () => false, initial: last is null);
                Assert.IsNotNull(entry.AcceptedChecksum);
                acceptedRelease = snapshot.Desired.ReleaseId;
                await ReportPortalSchedulerAdoptionAsync(workload, registrationId, registrationRequest, snapshot.Desired.ReleaseId, snapshot.Desired.Generation,
                    (++sequence).ToString(CultureInfo.InvariantCulture), last is null || changed ? "Applied" : "AppliedUnchanged", token, configurationId, schemaVersion);
                last = snapshot.Desired.Generation;
                reportedAt = DateTimeOffset.UtcNow;
                if (afterApplied is not null)
                {
                    await afterApplied(token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        var root = (TSettings)entry.Instance;
        return catalog.Reader.Read(root, settings => proof(acceptedRelease, entry.Revision, settings));
    }

    private static async Task VerifyPortalSchedulerEditorAsync(ManagementHostFixture fixture, PortalSchedulerEditorSeed seed, JsonElement proof,
        PortalSchedulerAdoptionProof adoption)
    {
        string taskId = proof.GetProperty("taskId").GetString()!, original = proof.GetProperty("recoveredOriginal").GetString()!;
        Assert.IsTrue(Guid.TryParseExact(taskId, "D", out _));
        Assert.IsTrue(Guid.TryParseExact(original, "D", out _));
        PostgreSqlManagementStore store = fixture.CreateSetupStore();
        ManagementSchedulerTask task = (await store.ReadSchedulerTaskAsync(fixture.ApplicationA, taskId, CancellationToken.None)).Value!;
        Assert.AreEqual("Portal invoice Task", task.Definition.Name);
        Assert.AreEqual(seed.Job, task.Definition.Job);
        Assert.AreEqual(seed.TriggerId, task.Definition.Trigger.TriggerId);
        Assert.AreNotEqual(seed.BaselineReleaseId, adoption.ReleaseId);
        Assert.AreEqual("Applied typed Task defaults", adoption.Greeting);
        Assert.AreEqual(2, adoption.Count);
        Assert.IsGreaterThan(0L, adoption.Revision, "The actual Configuration pipeline committed the changed typed root before Applied was reported.");
        Assert.AreEqual("3", task.DesiredRevision);
        Assert.AreEqual("1", task.ActiveRevision, "A saved desired revision does not replace the accepted active capture.");
        Assert.AreEqual("invoices-local-draft", task.Definition.Resource.Constant);
        Assert.AreEqual("invoices", task.ActiveSnapshot!.Definition.Resource.Constant);
        Assert.AreEqual("\"PORTAL-EXACT-INVOICE\"", task.Definition.InputMappings.Single().ConstantJson);
        Assert.AreEqual("\"PORTAL-EXACT-INVOICE\"", task.ActiveSnapshot!.Definition.InputMappings.Single().ConstantJson);
        await using (NpgsqlCommand registration = fixture.Source.CreateCommand($"SELECT issuer,subject,application_id FROM \"{fixture.Options.Persistence.Schema}\".management_registration WHERE registration_id=@registration"))
        {
            registration.Parameters.AddWithValue("registration", Guid.Parse(seed.RegistrationId));
            await using NpgsqlDataReader owner = await registration.ExecuteReaderAsync();
            Assert.IsTrue(await owner.ReadAsync());
            Assert.AreEqual(fixture.Options.Scheduler!.WorkloadBindings.Single(binding => binding.Application == "managed-a").Identity.Issuer, owner.GetString(0));
            Assert.AreEqual(SchedulerWorkloadA, owner.GetString(1));
            Assert.AreEqual(Guid.Parse(fixture.ApplicationA), owner.GetGuid(2));
        }
        await using NpgsqlCommand read = fixture.Source.CreateCommand($"SELECT body,business_attempts_used FROM \"{fixture.Options.Persistence.Schema}\".scheduler_run WHERE application_id=@app AND task_id=@task");
        read.Parameters.AddWithValue("app", Guid.Parse(fixture.ApplicationA));
        read.Parameters.AddWithValue("task", Guid.Parse(taskId));
        await using NpgsqlDataReader rows = await read.ExecuteReaderAsync();
        Assert.IsTrue(await rows.ReadAsync());
        ManagementSchedulerRun run = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(rows.GetFieldValue<byte[]>(0))!;
        Assert.AreEqual("0", run.AttemptCount, "Administrative Run now does not manufacture a native worker attempt.");
        Assert.AreEqual(0, rows.GetInt32(1));
        Assert.IsFalse(await rows.ReadAsync(), "One manual original creates one durable pending run.");
        await rows.DisposeAsync();
        await using NpgsqlCommand journal = fixture.Source.CreateCommand($"SELECT count(*) FROM \"{fixture.Options.OperationsSchema}\".operation_journal WHERE idempotency_key=@key AND finalized AND result_payload IS NOT NULL AND error_code IS NULL");
        journal.Parameters.AddWithValue("key", original);
        Assert.AreEqual(1L, (long)(await journal.ExecuteScalarAsync())!, "Lost Task delivery is recovered from its one original native journal fact.");
    }
}
