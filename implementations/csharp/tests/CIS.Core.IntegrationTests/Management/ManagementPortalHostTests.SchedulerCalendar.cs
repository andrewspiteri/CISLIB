using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CIS.Examples.CountryData.Coordination;
using CIS.Management;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Service.Security;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementPortalHostTests
{
    private const string PortalCalendarConfiguration = "management.scheduler.calendar.settings";
    private const string PortalCalendarHost = "ManagementCalendarHost";
    private const string PortalCacheHost = "CountryData";
    private const string PortalCalendarWorkload = "cccccccc-1111-4111-8111-111111111111";
    private const string PortalCalendarClient = "cccccccc-2222-4222-8222-222222222222";
    private const string PortalCalendarNativeSubject = "portal-calendar-owner";
    private static readonly ManagementCapabilityKey PortalForeignProvider = new("managed-b", "triggerProvider", "catalogue", "catalogue.updated", "1");
    private static readonly MessageContract PortalForeignEventContract = new("portal.catalogue.updated", 1);

    [TestMethod]
    public async Task ActualWeeklyCalendarTaskUsesRegisteredCountryCacheSettingsAndNativePreviewSaveActivation()
        => await RunFixtureAsync(browser: true, schedulerCalendar: true);

    private sealed record PortalSchedulerCalendarSeed(string SourceApplicationId, string TriggerId, string TriggerName,
        string CalendarConfigurationId, string CalendarSchemaVersion, ManagementSchedulerSettingsSelection CalendarSettings,
        ManagementCapabilityKey Job, string JobName, ManagementSchedulerSettingsSelection JobSettings, string JobRegistrationId,
        string InvoiceTriggerApplicationId, string InvoiceTriggerId, string InvoiceTriggerName,
        string ForeignTriggerApplicationId, string ForeignTriggerId, string ForeignTriggerName,
        ManagementSchedulerSettingsSelection ForeignSettings, string ForeignRegistrationId,
        string TaskName, string ResourceId, string AdoptionHoldPath,
        [property: JsonIgnore] ManagementRegistrationRequest JobRegistrationRequest,
        [property: JsonIgnore] ManagementRegistrationRequest ForeignRegistrationRequest);

    private sealed record PortalSchedulerCalendarAdoptionProof(string? ReleaseId, long Revision, int ExecutionTimeoutSeconds);

    private static ManagementConfigurationOptions WithPortalCalendarConfiguration(ManagementConfigurationOptions original)
    {
        const string calendar = """{"calendar":{"form":"daily","missedRunPolicy":"skip","delayMs":null,"initialDelayMs":null,"localTime":"09:00:00.0000000","timeZoneId":"Europe/Malta","weekdays":null,"maximumCatchUp":null,"catchUpWindowMs":null,"runImmediately":false,"failurePolicy":"pause"}}""";
        using JsonDocument defaults = JsonDocument.Parse(calendar);
        ManagementConfigurationManifest manifest = original.Manifest with
        {
            Definitions = [.. original.Manifest.Definitions,
                new(CountryCacheRefreshScheduler.ConfigurationId, CountryCacheRefreshScheduler.SchemaVersion,
                    CountryCacheRefreshScheduler.SettingsShape(), "{\"ExecutionTimeoutSeconds\":30}"),
                new(PortalCalendarConfiguration, "1", ManagementSchedulerCalendarProvider.FormSettingsShape, calendar)
                {
                    ObjectDefaults = [new("/members/calendar", defaults.RootElement.GetProperty("calendar").GetRawText())]
                }],
            Bindings = [.. original.Manifest.Bindings,
                new("managed-a", "Development", PortalCacheHost, CountryCacheRefreshScheduler.ConfigurationId, CountryCacheRefreshScheduler.SchemaVersion),
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, PortalCalendarHost, PortalCalendarConfiguration, "1")],
            CommonSources = [.. original.Manifest.CommonSources,
                new(CountryCacheRefreshScheduler.ConfigurationId, CountryCacheRefreshScheduler.SchemaVersion, "Development"),
                new(PortalCalendarConfiguration, "1", EnvironmentOptions.EnvironmentName)]
        };
        return new(JsonSerializer.Serialize(manifest, ManagementConfigurationOptions.Json), original.QuotaBytes);
    }

    private static ManagementSchedulerOptions WithPortalCalendarDeployment(ManagementSchedulerOptions original, string issuer,
        Func<IServiceProvider, CancellationToken, ValueTask<AuthenticateResult>> authenticate)
    {
        ManagementSchedulerOptions editor = PortalSchedulerEditorDeployment(issuer);
        ManagementConfigurationContractReference settings = editor.Definitions.Single(item => item.Key.Kind == "triggerProvider").ConfigurationContract!;
        return new([.. original.Definitions.Concat(editor.Definitions).DistinctBy(item => item.Key),
            CountryCacheRefreshScheduler.Definition("managed-a"),
            ManagementSchedulerCalendarProvider.DefinitionWithForm(new(PortalCalendarConfiguration, "1", ManagementSchedulerCalendarProvider.FormSettingsShape)),
            new(PortalForeignProvider, "Published catalogue events", ["inspect", "createConfigured"],
                configurationContract: settings,
                eventContract: PortalForeignEventContract,
                eventShape: new("object", false, [new("Reason", true, new("string", false))]))],
            original.QuotaBytes, [.. original.WorkloadBindings,
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, issuer, PortalCalendarWorkload, "portal-calendar-entra", "app-default"))])
        {
            CalendarAuthentication = authenticate
        };
    }

    private static SecurityIdentityMapping PortalCalendarMapping(string issuer)
        => new(new(issuer, PortalCalendarWorkload), EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            clientApplicationId: PortalCalendarClient);

    private static ManagementSecurityOptions WithPortalCalendarNativeSecurity(ManagementSecurityOptions original, string issuer)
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
            ClientTrustDomain = original.ClientTrustDomain,
            ClientRootBundleFile = original.ClientRootBundleFile,
            ClientIssuingAuthorityBundleFile = original.ClientIssuingAuthorityBundleFile,
            ClientIntermediateBundleFile = original.ClientIntermediateBundleFile,
            CertificateRevocation = original.CertificateRevocation,
            MaximumShortLivedLifetime = original.MaximumShortLivedLifetime,
            LocalDevelopmentEnvironment = original.LocalDevelopmentEnvironment,
            PolicyVersion = original.PolicyVersion,
            BorrowedNativeKeyScope = original.BorrowedNativeKeyScope,
            NativeKeyJournalDirectory = original.NativeKeyJournalDirectory,
            NativeProvider = original.NativeProvider,
            AdditionalCapabilities = original.AdditionalCapabilities,
            IdentityMappings = [.. original.IdentityMappings, PortalCalendarMapping(issuer),
                new(new(ManagementHostFixture.Issuer, PortalCalendarNativeSubject), EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName)],
            Grants = [.. original.Grants,
                new(ManagementHostFixture.Profile, "management.applications.read", EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    subject: new(ManagementHostFixture.Issuer, "operator-a"),
                    resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: "management.application"),
                new(ManagementHostFixture.Profile, SchedulerAuthority.EventSubmit, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    subject: new(ManagementHostFixture.Issuer, PortalCalendarNativeSubject),
                    resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: SchedulerAuthority.TriggerResource)]
        };

    private static string PortalCalendarToken(RSA signing, string issuer)
        => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = Audience,
            Claims = new Dictionary<string, object>
            {
                ["tid"] = Tenant,
                ["oid"] = PortalCalendarWorkload,
                ["azp"] = PortalCalendarClient,
                ["sub"] = "portal-management-calendar",
                ["ver"] = "2.0",
                ["idtyp"] = "app",
                ["roles"] = new[] { SchedulerRole }
            },
            IssuedAt = DateTime.UtcNow.AddMinutes(-1),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new(new RsaSecurityKey(signing) { KeyId = "rm09-portal-owned-key" }, SecurityAlgorithms.RsaSha256)
        });

    private static async Task<PortalSchedulerCalendarSeed> SeedPortalSchedulerCalendarAsync(ManagementHostFixture fixture,
        HttpClient actor, ManagementConfigurationDefinition invoiceSettings, IReadOnlyList<ManagementConfigurationDefinition> definitions,
        string adoptionHoldPath)
    {
        PortalSchedulerEditorSeed invoice = await SeedPortalSchedulerEditorAsync(fixture, actor, invoiceSettings);
        ManagementConfigurationDefinition publisher = definitions.Single(item => item.Kind == "application"
            && item.ApplicationId == fixture.ApplicationB && item.ConfigurationId == "shared.settings");
        ManagementConfigurationAssignmentMap publisherMap = await ManagementConfigurationDistributionTests.Map(actor, fixture.ApplicationB);
        string publisherPublication = await ManagementConfigurationDistributionTests.PublishValue(actor, publisher.SourceId,
            Guid.NewGuid().ToString("D"), """{"Greeting":"Published catalogue source settings","Enabled":true,"Count":3}""");
        string publisherRelease = (await ManagementConfigurationDistributionTests.CreateRelease(actor, fixture.ApplicationB,
            publisherMap.ETag, Guid.NewGuid().ToString("D"),
            new(1, new("absent"), new("present", publisherPublication), "Pin the publisher's actual catalogue settings"))).Result!.ReleaseId!;
        ManagementConfigurationOperationResult publisherAssigned = await ManagementConfigurationDistributionTests.Assign(actor,
            fixture.ApplicationB, publisherMap.ETag, Guid.NewGuid().ToString("D"),
            new(1, "replace", publisherRelease, [], "Select the publisher's catalogue settings"));
        var publisherSettings = new ManagementSchedulerSettingsSelection(fixture.ApplicationB, "shared.settings", "1",
            publisherRelease, publisherAssigned.Result!.Generation!);
        ManagementConfigurationDefinition calendar = definitions.Single(item => item.Kind == "application" && item.HostApplicationName == PortalCalendarHost);
        ManagementConfigurationDefinition calendarCommon = definitions.Single(item => item.Kind == "common" && item.ConfigurationId == PortalCalendarConfiguration);
        ManagementConfigurationDefinition jobCommon = definitions.Single(item => item.Kind == "common" && item.ConfigurationId == CountryCacheRefreshScheduler.ConfigurationId);
        string jobPublication = await ManagementConfigurationDistributionTests.PublishValue(actor, jobCommon.SourceId,
            Guid.NewGuid().ToString("D"), "{\"ExecutionTimeoutSeconds\":30}");
        ManagementSchedulerSettingsSelection jobSettings = await ManagementSchedulerCalendarProductionTests.CalendarRelease(actor,
            fixture.ApplicationA, CountryCacheRefreshScheduler.ConfigurationId, jobPublication, "-portal");
        string calendarPublication = await ManagementConfigurationDistributionTests.PublishValue(actor, calendarCommon.SourceId,
            Guid.NewGuid().ToString("D"), """{"calendar":{"form":"daily","missedRunPolicy":"skip","localTime":"09:00:00.0000000","timeZoneId":"Europe/Malta","runImmediately":false,"failurePolicy":"pause"}}""");
        ManagementSchedulerSettingsSelection settings = await ManagementSchedulerCalendarProductionTests.CalendarRelease(actor,
            calendar.ApplicationId!, PortalCalendarConfiguration, calendarPublication, "-portal");
        string trigger = Guid.NewGuid().ToString("D");
        const string triggerName = "Central Management calendar";
        const string foreignTriggerName = "Catalogue publication completed";
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            PostgreSqlManagementStore store = fixture.CreateSetupStore();
            SchedulerEffect created = await store.DecideSchedulerTriggerAsync(owner.Context,
                new(calendar.ApplicationId!, "*", true, new(1, trigger,
                    new(triggerName, ManagementSchedulerCalendarProvider.FormKey, settings, true), "Prepare the registered central calendar source")),
                new("user", ManagementHostFixture.Issuer, "operator-a"), fixture.Options.Scheduler!, CancellationToken.None);
            Assert.IsNull(created.RejectionCode);
            // The UUID deliberately matches the local invoice source. Only the
            // complete publisher/Trigger tuple identifies a published source.
            SchedulerEffect foreign = await store.DecideSchedulerTriggerAsync(owner.Context,
                new(fixture.ApplicationB, "*", true, new(1, invoice.TriggerId,
                    new(foreignTriggerName, PortalForeignProvider, publisherSettings, true), "Publish another application's catalogue event source")),
                new("user", ManagementHostFixture.Issuer, "operator-a"), fixture.Options.Scheduler!, CancellationToken.None);
            Assert.IsNull(foreign.RejectionCode);

            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        return new(calendar.ApplicationId!, trigger, triggerName, PortalCalendarConfiguration, "1", settings,
            CountryCacheRefreshScheduler.Key("managed-a"), CountryCacheRefreshScheduler.Job.DisplayName, jobSettings,
            Guid.NewGuid().ToString("D"), fixture.ApplicationA, invoice.TriggerId, invoice.TriggerName,
            fixture.ApplicationB, invoice.TriggerId, foreignTriggerName, publisherSettings, Guid.NewGuid().ToString("D"),
            "Morning cache refresh", CountryCacheRefreshScheduler.ResourceId, adoptionHoldPath,
            ManagementHostFixture.Request("country-cache-calendar-settings-owner"),
            ManagementHostFixture.Request("catalogue-source-settings-owner"));
    }

    private static IReadOnlyList<CapabilityGrant> PortalSchedulerCalendarGrants(string issuer, PortalSchedulerCalendarSeed seed,
        IReadOnlyList<ManagementConfigurationDefinition> definitions)
    {
        var grants = new List<CapabilityGrant> { ReadGrant(issuer, OperatorA, seed.SourceApplicationId) };
        grants.AddRange(PortalSchedulerEditorGrants(issuer, seed.JobSettings.ApplicationId, seed.SourceApplicationId));
        // Source discovery does not require publisher application-list access.
        grants.Add(MetadataGrant(issuer, OperatorA, seed.ForeignTriggerApplicationId, SchedulerAuthority.DefinitionsRead));
        foreach (ManagementSchedulerSettingsSelection settings in new[] { seed.JobSettings, seed.CalendarSettings, seed.ForeignSettings })
        {
            ManagementConfigurationDefinition application = definitions.Single(item => item.Kind == "application"
                && item.ApplicationId == settings.ApplicationId && item.ConfigurationId == settings.ConfigurationId);
            ManagementConfigurationDefinition common = definitions.Single(item => item.Kind == "common" && item.ConfigurationId == settings.ConfigurationId);
            grants.AddRange(ConfigurationGrants(issuer, OperatorA, application, common, write: true, content: true, assignment: true));
        }
        foreach (string capability in new[] { SchedulerAuthority.EventRead, SchedulerAuthority.RunCapturedRead })
        {
            foreach (string type in new[] { SchedulerAuthority.TriggerResource, SchedulerAuthority.TaskResource, SchedulerAuthority.RunResource })
            {
                grants.Add(ResourceGrant(issuer, OperatorA, capability, type, null));
            }
        }
        grants.Add(new(ManagementHostFixture.Profile, SchedulerAuthority.EventSubmit, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            subject: new(issuer, PortalCalendarWorkload), requiredProviderRole: SchedulerRole,
            resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: SchedulerAuthority.TriggerResource));
        grants.Add(new(ManagementHostFixture.Profile, SchedulerAuthority.EventSubmit, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            subject: new(issuer, SchedulerWorkloadB), requiredProviderRole: SchedulerRole,
            resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: SchedulerAuthority.TriggerResource));
        return grants;
    }

    private static async Task<PortalSchedulerCalendarAdoptionProof> ObservePortalSchedulerCalendarAdoptionAsync(ManagementHostFixture fixture,
        RSA signing, string issuer, PortalSchedulerCalendarSeed seed, CancellationToken token)
    {
        int replica = fixture.Origins.Count - 1;
        HttpClient actor = fixture.Client(subject: null, replica: replica, explicitToken: LookupToken(signing, issuer, OperatorA));
        HttpClient workload = fixture.Client(subject: null, replica: replica, explicitToken: PortalSchedulerWorkloadToken(signing, issuer));
        HttpClient publisherActor = fixture.Client(subject: null, replica: replica, explicitToken: LookupToken(signing, issuer, OperatorA));
        HttpClient publisher = fixture.Client(subject: null, replica: replica, explicitToken: PortalSchedulerWorkloadToken(signing, issuer, source: true));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        bool publisherEnabled = false;
        Task<PortalSchedulerCalendarAdoptionProof> jobAdoption = ObservePortalSchedulerSettingsAdoptionAsync<CountryCacheRefreshSettings, PortalSchedulerCalendarAdoptionProof>(fixture,
            actor, workload, seed.JobRegistrationId, seed.JobRegistrationRequest, CountryCacheRefreshScheduler.ConfigurationId,
            CountryCacheRefreshScheduler.SchemaVersion, PortalCacheHost,
            (release, revision, settings) => new(release, revision, settings.ExecutionTimeoutSeconds), stop.Token, CountryCacheRefreshSettings.Validate,
            () =>
            {
                actor.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", LookupToken(signing, issuer, OperatorA));
                workload.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", PortalSchedulerWorkloadToken(signing, issuer));
            }, () => !File.Exists(seed.AdoptionHoldPath));
        Task<PortalSchedulerAdoptionProof> publisherAdoption = ObservePortalSchedulerSettingsAdoptionAsync<PortalSchedulerSettings, PortalSchedulerAdoptionProof>(fixture,
            publisherActor, publisher, seed.ForeignRegistrationId, seed.ForeignRegistrationRequest,
            seed.ForeignSettings.ConfigurationId, seed.ForeignSettings.SchemaVersion, "SecondHost",
            (release, revision, settings) => new(release, revision, settings.Greeting, settings.Count), stop.Token,
            refreshCredentials: () =>
            {
                publisherActor.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", LookupToken(signing, issuer, OperatorA));
                publisher.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", PortalSchedulerWorkloadToken(signing, issuer, source: true));
            }, applicationId: seed.ForeignTriggerApplicationId, afterApplied: async appliedToken =>
            {
                if (!publisherEnabled)
                {
                    // The ordinary source becomes enabled only after its exact
                    // signed B workload has really applied and reported settings.
                    await EnablePortalForeignPublisherAsync(fixture, seed, appliedToken);
                    publisherEnabled = true;
                }
            });
        try
        {
            await Task.WhenAny(jobAdoption, publisherAdoption);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(jobAdoption, publisherAdoption);
        }
        return await jobAdoption;
    }

    private static async Task EnablePortalForeignPublisherAsync(ManagementHostFixture fixture,
        PortalSchedulerCalendarSeed seed, CancellationToken token)
    {
        PostgreSqlManagementStore store = fixture.CreateSetupStore();
        ManagementSchedulerTrigger source = (await store.ReadSchedulerTriggerAsync(seed.ForeignTriggerApplicationId,
            seed.ForeignTriggerId, token)).Value!;
        Assert.AreEqual(seed.ForeignSettings, source.Definition.Configuration);
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("management", token);
        SchedulerEffect enabled = await store.ChangeSchedulerTriggerStateAsync(owner.Context,
            new(seed.ForeignTriggerApplicationId, seed.ForeignTriggerId, source.ETag,
                new(1, "enable", "Enable the catalogue source after its native publisher accepted settings")),
            new("user", ManagementHostFixture.Issuer, "operator-a"), fixture.Options.Scheduler!, token);
        Assert.IsNull(enabled.RejectionCode);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        ManagementSchedulerTrigger current = (await store.ReadSchedulerTriggerAsync(seed.ForeignTriggerApplicationId,
            seed.ForeignTriggerId, token)).Value!;
        Assert.AreEqual("enabled", current.State);
    }

    private static async Task VerifyPortalSchedulerCalendarAsync(ManagementHostFixture fixture, PortalSchedulerCalendarSeed seed,
        JsonElement proof, PortalSchedulerCalendarAdoptionProof adoption)
    {
        string taskId = proof.GetProperty("taskId").GetString()!;
        Assert.IsTrue(Guid.TryParseExact(taskId, "D", out _));
        PostgreSqlManagementStore store = fixture.CreateSetupStore();
        ManagementSchedulerTask task = (await store.ReadSchedulerTaskAsync(fixture.ApplicationA, taskId, CancellationToken.None)).Value!;
        Assert.AreEqual(seed.TaskName, task.Definition.Name);
        Assert.AreEqual(seed.Job, task.Definition.Job);
        Assert.AreEqual(seed.ResourceId, task.Definition.Resource.Constant);
        Assert.AreEqual(seed.SourceApplicationId, task.Definition.Trigger.ApplicationId);
        Assert.AreEqual(seed.TriggerId, task.Definition.Trigger.TriggerId);
        Assert.AreEqual(task.DesiredRevision, task.ActiveRevision);
        Assert.IsNotNull(task.ActiveSnapshot);
        Assert.AreEqual("active", task.State);
        Assert.IsGreaterThan(0L, adoption.Revision);
        Assert.AreEqual(task.ActiveSnapshot.Definition.JobConfiguration.ReleaseId, adoption.ReleaseId);
        Assert.IsTrue(adoption.ExecutionTimeoutSeconds is >= 1 and <= 300);
        ManagementSchedulerTrigger trigger = (await store.ReadSchedulerTriggerAsync(seed.SourceApplicationId, seed.TriggerId, CancellationToken.None)).Value!;
        Assert.AreEqual(ManagementSchedulerCalendarProvider.FormKey, trigger.Definition.Provider);
        Assert.AreEqual(proof.GetProperty("calendarReleaseId").GetString(), trigger.Definition.Configuration!.ReleaseId);
        Assert.AreNotEqual(seed.CalendarSettings.ReleaseId, trigger.Definition.Configuration.ReleaseId);
        Assert.IsNotNull(trigger.Calendar);
        Assert.AreEqual("weekly", trigger.Calendar.Form);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, trigger.Calendar.Weekdays!.ToArray());
        Assert.AreEqual("09:00:00.0000000", trigger.Calendar.LocalTime);
        Assert.AreEqual("Europe/Malta", trigger.Calendar.TimeZoneId);
        Assert.AreEqual("skip", trigger.Calendar.MissedRunPolicy);
        string schema = fixture.Options.Persistence.Schema;
        await using NpgsqlCommand calendar = fixture.Source.CreateCommand($"SELECT calendar_body FROM \"{schema}\".scheduler_calendar WHERE application_id=@app AND trigger_id=@trigger");
        calendar.Parameters.AddWithValue("app", Guid.Parse(seed.SourceApplicationId));
        calendar.Parameters.AddWithValue("trigger", Guid.Parse(seed.TriggerId));
        Assert.IsNotNull(await calendar.ExecuteScalarAsync(), "The genuine calendar owner retained its native source state.");
        await using NpgsqlCommand effects = fixture.Source.CreateCommand($"SELECT count(*) FROM \"{schema}\".scheduler_run WHERE application_id=@app AND task_id=@task");
        effects.Parameters.AddWithValue("app", Guid.Parse(fixture.ApplicationA));
        effects.Parameters.AddWithValue("task", Guid.Parse(taskId));
        Assert.AreEqual(0L, (long)(await effects.ExecuteScalarAsync())!, "Preview, Save and future activation cannot create early execution effects.");
    }
}
