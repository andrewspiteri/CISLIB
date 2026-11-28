using System.Globalization;
using System.Net;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Service.Security;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationCatalogTests;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationDistributionTests;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    private static readonly ManagementConfigurationShape SettingsShape = new("object", false,
        [new("Greeting", true, new("string", false)), new("Enabled", true, new("boolean", false))]);
    private static readonly ManagementCapabilityKey ProviderKey = new("managed-b", "triggerProvider", "maintenance", "admission-source", "1");
    private static readonly ManagementCapabilityKey JobKey = new("managed-a", "job", "maintenance", "admission-job", "1");
    private static readonly MessageContract EventContract = new("admission.event", 1);
    private static readonly ManagementSchedulerActor Editor = new("user", ManagementHostFixture.Issuer, "operator-a");

    private static ManagementSchedulerOptions Deployment(long quota = 8L * 1024 * 1024 * 1024,
        ManagementConfigurationShape? input = null, ManagementConfigurationShape? payload = null)
    {
        var configuration = new ManagementConfigurationContractReference("shared.settings", "1", SettingsShape);
        var execution = new MessageContract("admission.execution", 1);
        return ManagementSchedulerPersistenceTests.Deployment(
        [
            new(ProviderKey, "Admission source", ["inspect", "createConfigured", "configure"], configurationContract: configuration,
                eventContract: EventContract, eventShape: payload ?? new("object", false, [new("Value", true, new("string", false))])),
            new(JobKey, "Admission Job", ["inspect", "configure", "manual"], configurationContract: configuration,
                inputContract: new("admission.input", 1), inputShape: input ?? new("object", false, [new("Value", true, new("string", false))]),
                executionSupport: new(execution, [execution], [], operationName: "AdmittedJob"))
        ], quota);
    }

    private static async Task<AdmissionSetup> Prepare(ManagementHostFixture fixture, ManagementSchedulerOptions selected,
        int replicas = 2)
    {
        for (int replica = 0; replica < replicas; replica++)
        {
            await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
                original.Grants.Concat(AdmissionGrants()).ToArray()));
        }
        HttpClient editor = fixture.Client("operator-a");
        await Apply(editor, await Catalog(editor), "admission-configuration-catalog");
        string source = (await Definitions(editor)).Items.Single(item => item.Kind == "common").SourceId;
        string publication = await PublishValue(editor, source, "admission-source-values", "{\"Greeting\":\"Captured admission settings\"}");
        var settings = new List<ManagementSchedulerSettingsSelection>();
        foreach (string application in new[] { fixture.ApplicationA, fixture.ApplicationB })
        {
            ManagementConfigurationAssignmentMap map = await Map(editor, application);
            string release = (await CreateRelease(editor, application, map.ETag, "admission-release-" + application,
                new(1, new("present", publication), new("absent"), "Capture admission settings"))).Result!.ReleaseId!;
            ManagementConfigurationOperationResult assigned = await Assign(editor, application, map.ETag, "admission-assignment-" + application,
                new(1, "replace", release, [], "Select admission settings"));
            settings.Add(new(application, "shared.settings", "1", release, assigned.Result!.Generation!));
        }
        await Adopt(fixture.Client("workload-a"), settings[0]);
        await Adopt(fixture.Client("workload-b"), settings[1]);
        PostgreSqlManagementStore store = fixture.CreateSetupStore();
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            await store.ApplySchedulerCatalogAsync(owner.Context, selected, CancellationToken.None);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        string triggerId = Guid.NewGuid().ToString("D");
        await Effect(fixture, context => store.DecideSchedulerTriggerAsync(context,
            new(fixture.ApplicationB, "*", true, new(1, triggerId,
                new("Authenticated admission source", ProviderKey, settings[1], true), "Provision test source")),
            Editor, selected, CancellationToken.None));
        return new(store, selected, triggerId, settings[0], settings[1]);
    }

    private static IReadOnlyList<CapabilityGrant> AdmissionGrants()
    {
        var grants = new List<CapabilityGrant>();
        foreach (string subject in new[] { "workload-a", "workload-b", "operator-b" })
        {
            foreach (string capability in new[] { "management.scheduler.events.submit", "management.scheduler.receipts.read" })
            {
                grants.Add(Grant(subject, capability, SchedulerAuthority.TriggerResource));
            }
        }
        foreach (string capability in SchedulerAuthority.Capabilities)
        {
            grants.Add(Grant("operator-a", capability, SchedulerAuthority.TriggerResource));
            grants.Add(Grant("operator-a", capability, SchedulerAuthority.TaskResource));
            grants.Add(Grant("operator-a", capability, "management.scheduler.run"));
        }
        // This operator can request work but cannot edit its configuration or inspect its result.
        grants.Add(Grant("operator-b", "management.scheduler.tasks.run", SchedulerAuthority.TaskResource));
        grants.Add(Grant("operator-b", SchedulerAuthority.OperationsRead, SchedulerAuthority.TaskResource));
        return grants;
    }

    private static CapabilityGrant Grant(string subject, string capability, string resourceType)
        => new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            subject: new(ManagementHostFixture.Issuer, subject), resourceSelection: CapabilityResourceSelection.AllOfType,
            resourceType: resourceType);

    private static ManagementSecurityOptions NativeGrants(ManagementSecurityOptions original, IReadOnlyList<CapabilityGrant> grants,
        IReadOnlyList<SecurityIdentityMapping>? mappings = null)
        => new()
        {
            Mode = original.Mode,
            Profile = original.Profile,
            AuthenticationScheme = original.AuthenticationScheme,
            BusinessAddress = original.BusinessAddress,
            BusinessPort = original.BusinessPort,
            OperationalPort = original.OperationalPort,
            ServerCertificateFile = original.ServerCertificateFile,
            ServerPrivateKeyFile = original.ServerPrivateKeyFile,
            ServerTrustBundleFile = original.ServerTrustBundleFile,
            CertificateRevocation = original.CertificateRevocation,
            BorrowedNativeKeyScope = original.BorrowedNativeKeyScope,
            PolicyVersion = original.PolicyVersion,
            IdentityMappings = mappings ?? original.IdentityMappings,
            NativeProvider = original.NativeProvider,
            Grants = grants
        };

    private static async Task Adopt(HttpClient workload, ManagementSchedulerSettingsSelection settings)
    {
        string registrationId = Guid.NewGuid().ToString("D");
        using (var request = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registrationId)
        {
            Content = new ByteArrayContent(ManagementWire.EncodeRequest(ManagementHostFixture.Request("admission-owner")))
        })
        {
            request.Content.Headers.ContentType = new("application/json");
            using HttpResponseMessage response = await workload.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        var applied = new ManagementConfigurationAppliedVersion(settings.ReleaseId, settings.AssignmentGeneration, "1");
        var report = new ManagementConfigurationStatusReport("1", Timestamp(),
            [new("shared.settings", "1", "HotReload", "Applied", true,
                new(settings.ReleaseId, settings.AssignmentGeneration), applied, applied)]);
        using var status = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registrationId + "/configuration-status")
        {
            Content = new ByteArrayContent(ManagementConfigurationWire.EncodeRequest(report))
        };
        status.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage observed = await workload.SendAsync(status);
        Assert.AreEqual(HttpStatusCode.OK, observed.StatusCode, await observed.Content.ReadAsStringAsync());
    }

    private static async Task<ManagementSchedulerTask> AddTask(ManagementHostFixture fixture, AdmissionSetup setup,
        IReadOnlyList<ManagementSchedulerInputMapping>? mappings = null, bool activate = true,
        ManagementSchedulerResourceMapping? resource = null, ManagementCapabilityKey? jobKey = null, string? name = null)
    {
        string taskId = Guid.NewGuid().ToString("D");
        var draft = new ManagementSchedulerTaskDraft(name ?? "Exact admission target", new(fixture.ApplicationB, setup.TriggerId), jobKey ?? JobKey,
            resource ?? new("constant", "customer-set"), mappings ?? [new("/Value", "field", SourcePath: "/Value")],
            setup.JobSettings, setup.TriggerSettings, Enabled: true);
        ManagementStoreResult<ManagementSchedulerTaskPreview> preview = await setup.Store.PreviewSchedulerTaskAsync(fixture.ApplicationA,
            new(1, draft), setup.Selected, CancellationToken.None);
        Assert.IsTrue(preview.IsKnownCommitted, preview.Code);
        Assert.IsTrue(preview.Value!.Valid, string.Join(',', preview.Value.Issues.Select(issue => issue.Code)));
        await Effect(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
            new(fixture.ApplicationA, "*", true, new(1, taskId, draft, "Create exact target", preview.Value.TriggerETag, preview.Value.DraftDigest)),
            Editor, setup.Selected, CancellationToken.None));
        ManagementSchedulerTask task = (await setup.Store.ReadSchedulerTaskAsync(fixture.ApplicationA, taskId, CancellationToken.None)).Value!;
        if (activate)
        {
            await Effect(fixture, context => setup.Store.ChangeSchedulerTaskStateAsync(context,
                new(fixture.ApplicationA, taskId, task.ETag, new(1, "activate", "Activate exact target")), Editor, setup.Selected, CancellationToken.None));
            task = (await setup.Store.ReadSchedulerTaskAsync(fixture.ApplicationA, taskId, CancellationToken.None)).Value!;
        }
        return task;
    }

    private static async Task<SchedulerEffect> Effect(ManagementHostFixture fixture, Func<ILocalTransactionContext, Task<SchedulerEffect>> mutate)
    {
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("management");
        SchedulerEffect effect = await mutate(owner.Context);
        Assert.IsNotNull(effect.Decision, effect.RejectionCode);
        Assert.IsNull(effect.RejectionCode);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return effect;
    }

    private static string Timestamp() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private sealed record AdmissionSetup(PostgreSqlManagementStore Store, ManagementSchedulerOptions Selected, string TriggerId,
        ManagementSchedulerSettingsSelection JobSettings, ManagementSchedulerSettingsSelection TriggerSettings);
}
