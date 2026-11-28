using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CIS.Management;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Service.Security;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Security;
using CIS.Security.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationCatalogTests;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationDistributionTests;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerCalendarProductionTests
{
    private static readonly JsonSerializerOptions CalendarJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly ManagementConfigurationShape CalendarShape = new("object", false,
    [new("calendar", true, new("object", false,
    [new("form", true, new("string", false)), new("missedRunPolicy", true, new("string", false)),
        new("delayMs", false, new("string", false)), new("localTime", false, new("string", false)), new("timeZoneId", false, new("string", false)),
        new("weekdays", false, new("array", false, Element: new("integer", false))), new("maximumCatchUp", false, new("integer", false)),
        new("catchUpWindowMs", false, new("string", false)), new("initialDelayMs", false, new("string", false)),
        new("runImmediately", false, new("boolean", false)), new("failurePolicy", false, new("string", false))]))]);
    private static readonly ManagementConfigurationShape JobSettingsShape = new("object", false,
        [new("Greeting", true, new("string", false)), new("Enabled", true, new("boolean", false))]);
    private static readonly ManagementCapabilityKey CalendarJobKey = new("managed-a", "job", "alpha", "calendar-job", "1");

    private sealed record CalendarSetup(ManagementHostFixture Fixture, ManagementSchedulerOptions Selected, IReadOnlyList<IServiceProvider> Roots,
        string SourceApplicationId, string TriggerId, ManagementSchedulerTask Task, DateTimeOffset DueUtc, ManagementSchedulerSettingsSelection Settings);

    private static async Task<CalendarSetup> CalendarSetupAsync(string policy = "runLatestOnce", string form = "daily", int idleDefinitions = 0,
        ManagementJobExecutionSupport? support = null, string delayMs = "250", int dueAfterSeconds = 8, bool automaticWakeups = false,
        string failurePolicy = "pause")
    {
        ManagementHostFixture? fixture = null;
        var roots = new List<IServiceProvider>();
        ManagementConfigurationShape calendarShape = CalendarSettingsShape(form);
        var defaultCalendar = form == "fixedDelay"
            ? new ManagementSchedulerCalendar("fixedDelay", "skip", DelayMs: delayMs, FailurePolicy: failurePolicy)
            : new ManagementSchedulerCalendar(form, policy, LocalTime: "09:00:00.0000000", TimeZoneId: "UTC",
                Weekdays: form == "weekly" ? [0] : null);
        ManagementCapabilityDefinition calendar = ManagementSchedulerCalendarProvider.Definition(new("calendar.settings", "1", calendarShape));
        var execution = new MessageContract("calendar.native.execution", 1);
        var definitions = new List<ManagementCapabilityDefinition>
        {
            calendar,
            new(CalendarJobKey, "Native calendar Job", ["inspect", "configure", "manual"],
                configurationContract: new("shared.settings", "1", JobSettingsShape), inputContract: new("calendar.native.input", 1),
                inputShape: new("object", false, [new("Date", true, new("string", false))]),
                executionSupport: support ?? new(execution, [execution], [], operationName: "CalendarNativeJob"))
        };
        for (int index = 0; index < idleDefinitions; index++)
        {
            definitions.Add(new(new(EnvironmentOptions.ApplicationName, "job", "idle", "idle-" + index.ToString(CultureInfo.InvariantCulture), "1"),
                "Passive calendar inventory", ["inspect"]));
        }
        var selected = new ManagementSchedulerOptions(definitions, 8L * 1024 * 1024 * 1024,
        [new("managed-a", "Development", new("managed-a", "Development", ManagementHostFixture.Issuer, "workload-a", "calendar-job-binding", "app-default")),
            new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, ManagementHostFixture.Issuer, "calendar-owner", "calendar-source-binding", "app-default"))])
        {
            CalendarAuthentication = async (root, token) =>
            {
                lock (roots)
                {
                    if (!roots.Contains(root))
                    {
                        roots.Add(root);
                    }
                }
                return await CalendarAuthenticate(root, fixture!, "calendar-owner", token);
            }
        };
        var manifest = new ManagementConfigurationManifest(1,
            [new("shared.settings", "1", JobSettingsShape, "{\"Greeting\":\"Calendar job\",\"Enabled\":true}"),
                new("calendar.settings", "1", calendarShape, CalendarPayload(defaultCalendar))
                {
                    ObjectDefaults = [new("/members/calendar", JsonSerializer.Serialize(defaultCalendar, CalendarJson))]
                }],
            [new("managed-a", "Development", "CalendarJobHost", "shared.settings", "1"),
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, "CalendarAuthorityHost", "calendar.settings", "1")],
            [new("shared.settings", "1", "Development"), new("calendar.settings", "1", EnvironmentOptions.EnvironmentName)], []);
        fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: new(JsonSerializer.Serialize(manifest, ManagementConfigurationOptions.Json), 32L * 1024 * 1024), scheduler: selected);
        try
        {
            await fixture.StartReplicaAsync(selectSecurity: CalendarSecurity);
            await fixture.StartReplicaAsync(selectSecurity: CalendarSecurity);
            if (!automaticWakeups)
            {
                // Join only the selected calendar owners. Native service calls below remain
                // real; this fixture makes no claim that those calls are Heartbeat wakeups.
                foreach (IServiceProvider root in roots)
                {
                    await root.GetRequiredService<ManagementSchedulerCalendarRuntime>().DisposeAsync();
                }
            }
            HttpClient editor = fixture.Client("operator-a");
            await Apply(editor, await Catalog(editor), "calendar-native-catalog");
            ManagementPage<ManagementConfigurationDefinition> installed = await Definitions(editor);
            string sourceApp = installed.Items.Single(item => item.HostApplicationName == "CalendarAuthorityHost").ApplicationId!;
            string jobCommon = installed.Items.Single(item => item.Kind == "common" && item.ConfigurationId == "shared.settings").SourceId;
            string jobPublication = await PublishValue(editor, jobCommon, "calendar-job-values", "{\"Greeting\":\"Native calendar job\",\"Enabled\":true}");
            ManagementSchedulerSettingsSelection jobSettings = await CalendarRelease(editor, fixture.ApplicationA, "shared.settings", jobPublication);
            await CalendarAdopt(fixture.Client("workload-a"), jobSettings);
            DateTimeOffset now = await CalendarDatabaseNow(fixture);
            DateTimeOffset due = now.AddSeconds(dueAfterSeconds).AddTicks(1);
            ManagementSchedulerCalendar schedule = form == "fixedDelay"
                ? new("fixedDelay", "skip", DelayMs: delayMs, FailurePolicy: failurePolicy)
                : new(form, policy, LocalTime: due.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture), TimeZoneId: "UTC",
                    Weekdays: form == "weekly" ? [(int)due.DayOfWeek] : null);
            string common = installed.Items.Single(item => item.Kind == "common" && item.ConfigurationId == "calendar.settings").SourceId;
            string publication = await PublishValue(editor, common, "calendar-source-values", CalendarPayload(schedule));
            ManagementSchedulerSettingsSelection settings = await CalendarRelease(editor, sourceApp, "calendar.settings", publication);
            string trigger = Guid.NewGuid().ToString("D");
            ManagementSchedulerTask task;
            await using (SecurityHostContextScope owner = await CalendarScope(roots[0], fixture, "operator-a"))
            {
                IManagementSchedulerBackend backend = owner.Services.GetRequiredService<IManagementSchedulerBackend>();
                ManagementSchedulerResponse created = await backend.CreateSchedulerTriggerAsync(sourceApp, "calendar-create-source",
                    new(1, trigger, new("Native Management calendar", ManagementSchedulerCalendarProvider.Key, settings), "Prepare native calendar"));
                Assert.AreEqual(200, created.Status, created.Code);
            }
            await using (SecurityHostContextScope owner = await CalendarScope(roots[0], fixture, "operator-a"))
            {
                IManagementSchedulerBackend backend = owner.Services.GetRequiredService<IManagementSchedulerBackend>();
                string taskId = Guid.NewGuid().ToString("D");
                var draft = new ManagementSchedulerTaskDraft("Native calendar target", new(sourceApp, trigger), CalendarJobKey,
                    new("constant", "account-alpha"), [new("/Date", "constant", ConstantJson: "\"original calendar input\"")], jobSettings,
                    settings, Enabled: true);
                ManagementSchedulerTaskPreview preview = (await backend.PreviewSchedulerTaskAsync(fixture.ApplicationA, new(1, draft))).Value!;
                ManagementSchedulerResponse saved = await backend.CreateSchedulerTaskAsync(fixture.ApplicationA, "calendar-create-task",
                    new(1, taskId, draft, "Prepare the exact calendar target", preview.TriggerETag, preview.DraftDigest));
                Assert.AreEqual(200, saved.Status, saved.Code);
            }
            await using (SecurityHostContextScope enable = await CalendarScope(roots[0], fixture, "operator-a"))
            {
                IManagementSchedulerBackend backend = enable.Services.GetRequiredService<IManagementSchedulerBackend>();
                ManagementSchedulerTrigger value = (await backend.ReadSchedulerTriggerAsync(sourceApp, trigger)).Value!;
                ManagementSchedulerResponse enabled = await backend.ChangeSchedulerTriggerStateAsync(sourceApp, trigger, "calendar-enable-source",
                    value.ETag, new(1, "enable", "Record the authoritative activation boundary"));
                Assert.AreEqual(200, enabled.Status, enabled.Code);
            }
            await using (SecurityHostContextScope activate = await CalendarScope(roots[0], fixture, "operator-a"))
            {
                IManagementSchedulerBackend backend = activate.Services.GetRequiredService<IManagementSchedulerBackend>();
                task = (await backend.ReadSchedulerTasksAsync(fixture.ApplicationA, null, 10)).Value!.Single();
                ManagementSchedulerResponse active = await backend.ChangeSchedulerTaskStateAsync(fixture.ApplicationA, task.TaskId,
                    "calendar-activate-task", task.ETag, new(1, "activate", "Adopt the exact native calendar target"));
                Assert.AreEqual(200, active.Status, active.Code);
                task = (await backend.ReadSchedulerTaskAsync(fixture.ApplicationA, task.TaskId)).Value!;
            }
            return new(fixture, selected, roots, sourceApp, trigger, task, due, settings);
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    internal static async Task<ManagementSchedulerSettingsSelection> CalendarRelease(HttpClient editor, string application,
        string configuration, string publication, string suffix = "")
    {
        string prefix = "applications/" + application + "/configuration/" + configuration + "/";
        using HttpResponseMessage mapResponse = await editor.GetAsync(prefix + "assignments?schemaVersion=1");
        Assert.AreEqual(System.Net.HttpStatusCode.OK, mapResponse.StatusCode, await mapResponse.Content.ReadAsStringAsync());
        ManagementConfigurationAssignmentMap map = await Decode<ManagementConfigurationAssignmentMap>(mapResponse);
        using HttpResponseMessage created = await CalendarConfigurationWrite(editor, HttpMethod.Post, prefix + "releases?schemaVersion=1",
            map.ETag, "calendar-release-" + configuration + suffix,
            new ManagementConfigurationReleaseCommand(1, new("present", publication), new("absent"), "Select exact calendar test settings"));
        string release = (await Decode<ManagementConfigurationOperationResult>(created)).Result!.ReleaseId!;
        using HttpResponseMessage assignment = await CalendarConfigurationWrite(editor, HttpMethod.Put, prefix + "assignments?schemaVersion=1",
            map.ETag, "calendar-assign-" + configuration + suffix,
            new ManagementConfigurationAssignmentCommand(1, "replace", release, [], "Select native calendar settings"));
        ManagementConfigurationOperationResult assigned = await Decode<ManagementConfigurationOperationResult>(assignment);
        return new(application, configuration, "1", release, assigned.Result!.Generation!);
    }

    private static async Task<HttpResponseMessage> CalendarConfigurationWrite<T>(HttpClient editor, HttpMethod method,
        string path, string etag, string key, T command) where T : class
    {
        using var request = new HttpRequestMessage(method, path) { Content = new ByteArrayContent(ManagementConfigurationWire.EncodeRequest(command)) };
        request.Headers.Add("Idempotency-Key", key);
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.Content.Headers.ContentType = new("application/json");
        HttpResponseMessage response = await editor.SendAsync(request);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return response;
    }

    internal static async Task<AuthenticateResult> CalendarAuthenticate(IServiceProvider root, ManagementHostFixture fixture,
        string subject, CancellationToken token, string? bearerToken = null)
    {
        await using AsyncServiceScope native = root.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = native.ServiceProvider, RequestAborted = token };
        context.Request.Headers.Authorization = "Bearer " + (bearerToken ?? fixture.Token(subject));
        AuthenticateResult result = await native.ServiceProvider.GetRequiredService<IAuthenticationService>()
            .AuthenticateAsync(context, ManagementHostFixture.Profile);
        Assert.IsTrue(result.Succeeded, result.Failure?.Message);
        return result;
    }

    private static async Task<SecurityHostContextScope> CalendarScope(IServiceProvider root, ManagementHostFixture fixture, string subject)
        => await SecurityHostContextScope.CreateAsync(root, ManagementHostFixture.Profile,
            await CalendarAuthenticate(root, fixture, subject, CancellationToken.None));

    private static ManagementSecurityOptions CalendarSecurity(ManagementSecurityOptions original)
    {
        var mappings = original.IdentityMappings.Concat(new[]
        {
            new SecurityIdentityMapping(new(ManagementHostFixture.Issuer, "calendar-owner"), EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName),
            new SecurityIdentityMapping(new(ManagementHostFixture.Issuer, "calendar-rogue"), EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName)
        }).ToArray();
        var grants = original.Grants.ToList();
        foreach (string capability in SchedulerAuthority.Capabilities)
        {
            foreach (string type in new[] { SchedulerAuthority.TriggerResource, SchedulerAuthority.TaskResource, SchedulerAuthority.RunResource, "management.application" })
            {
                grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    subject: new(ManagementHostFixture.Issuer, "operator-a"), resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: type));
            }
        }
        grants.Add(new(ManagementHostFixture.Profile, SchedulerAuthority.EventSubmit, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            subject: new(ManagementHostFixture.Issuer, "calendar-owner"), resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: SchedulerAuthority.TriggerResource));
        foreach (string capability in new[] { SchedulerAuthority.WorkerAdmit, SchedulerAuthority.WorkerReport, SchedulerAuthority.WorkerReconcile })
        {
            grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                subject: new(ManagementHostFixture.Issuer, "workload-a"), resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: SchedulerAuthority.RunResource));
        }
        return new()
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
            IdentityMappings = mappings,
            NativeProvider = original.NativeProvider,
            Grants = grants
        };
    }

    private static async Task CalendarAdopt(HttpClient client, ManagementSchedulerSettingsSelection settings)
    {
        string registration = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registration)
        {
            Content = new ByteArrayContent(ManagementWire.EncodeRequest(ManagementHostFixture.Request("native-calendar-job")))
        };
        request.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage accepted = await client.SendAsync(request);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, accepted.StatusCode, await accepted.Content.ReadAsStringAsync());
        var version = new ManagementConfigurationAppliedVersion(settings.ReleaseId, settings.AssignmentGeneration, "1");
        var report = new ManagementConfigurationStatusReport("1", ManagementSchedulerCalendarProvider.Timestamp(DateTimeOffset.UtcNow),
            [new("shared.settings", "1", "HotReload", "Applied", true, new(settings.ReleaseId, settings.AssignmentGeneration), version, version)]);
        using var status = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registration + "/configuration-status")
        {
            Content = new ByteArrayContent(ManagementConfigurationWire.EncodeRequest(report))
        };
        status.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage observed = await client.SendAsync(status);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, observed.StatusCode, await observed.Content.ReadAsStringAsync());
    }

    private static string CalendarPayload(ManagementSchedulerCalendar value) => JsonSerializer.Serialize(new { calendar = value }, CalendarJson);

    private static ManagementConfigurationShape CalendarSettingsShape(string form)
    {
        // This native fixture declares the component's actual selected form family. Complete
        // child defaults therefore contain no fields belonging to a different discriminator.
        var fields = new List<ManagementConfigurationMember>
        {
            new("form", true, new("string", false)),
            new("missedRunPolicy", true, new("string", false))
        };
        if (form == "fixedDelay")
        {
            fields.Add(new("delayMs", true, new("string", false)));
        }
        else
        {
            fields.Add(new("localTime", true, new("string", false)));
            fields.Add(new("timeZoneId", true, new("string", false)));
            if (form == "weekly")
            {
                fields.Add(new("weekdays", true, new("array", false, Element: new("integer", false))));
            }
        }
        fields.Add(new("runImmediately", true, new("boolean", false)));
        fields.Add(new("failurePolicy", true, new("string", false)));
        return new("object", false, [new("calendar", true, new("object", false, fields))]);
    }

    private static async Task<DateTimeOffset> CalendarDatabaseNow(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand("SELECT clock_timestamp()");
        return new((DateTime)(await command.ExecuteScalarAsync())!);
    }
}
