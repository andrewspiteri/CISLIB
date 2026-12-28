using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using CIS.Coordination.PostgreSql;
using CIS.Examples.CountryData;
using CIS.Examples.CountryData.Coordination;
using CIS.Management;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Scheduler;
using CIS.Management.Service.Security;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Messaging.RabbitMQ;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Security.Hosting;
using CIS.TestSupport;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using CIS.Tests.IntegrationTests.Messaging;
using CIS.Tests.MessagingCrashFixture;
using CIS.Tests.UnitTests.RestClient;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RabbitMQ.Client;
using Bootstrap = CIS.Tests.IntegrationTests.Management.ManagementConfigurationBootstrapTests;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationCatalogTests;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerCalendarProductionTests
{
    [TestMethod]
    public async Task MaintainedCountryDataRecipeUsesCentralCalendarAndPublicCustomSourceWithGuardedCheckpointContinuation()
    {
        await using RestHttpLocalServer countries = await RestHttpLocalServer.StartAsync(async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("""{"error":false,"data":[{"name":"Malta","Iso2":"MT","Iso3":"MLT"}]}""", context.RequestAborted);
        });
        ManagementHostFixture? selectedFixture = null;
        var roots = new List<IServiceProvider>();
        ManagementConfigurationShape calendarShape = CalendarSettingsShape("daily");
        var definitions = new[]
        {
            CountryScheduler.JobDefinition("managed-a"), CountryScheduler.CustomSourceDefinition("managed-a"),
            ManagementSchedulerCalendarProvider.Definition(new("calendar.settings", "1", calendarShape))
        };
        var scheduler = new ManagementSchedulerOptions(definitions, 8L * 1024 * 1024 * 1024,
        [new("managed-a", "Development", new("managed-a", "Development", Bootstrap.NativeIssuer, Bootstrap.ObjectId,
            "country-dormancy-native", "app-default")),
            new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, ManagementHostFixture.Issuer,
                    "calendar-owner", "country-calendar-native", "app-default"))])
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
                return await CalendarAuthenticate(root, selectedFixture!, "calendar-owner", token);
            }
        };
        var dailyDefault = new ManagementSchedulerCalendar("daily", "runLatestOnce", LocalTime: "09:00:00.0000000", TimeZoneId: "UTC");
        var manifest = new ManagementConfigurationManifest(1,
        [new(CountryScheduler.ConfigurationId, "1", CountryScheduler.SettingsContract().Shape,
            "{\"BatchSize\":7,\"CheckpointBeforeCompletion\":true}"),
            new("calendar.settings", "1", calendarShape, CalendarPayload(dailyDefault))
            {
                ObjectDefaults = [new("/members/calendar", JsonSerializer.Serialize(dailyDefault, CalendarJson))]
            }],
        [new("managed-a", "Development", typeof(CountryApplication).Assembly.GetName().Name!, CountryScheduler.ConfigurationId, "1"),
            new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, "CalendarAuthorityHost", "calendar.settings", "1")],
        [new(CountryScheduler.ConfigurationId, "1", "Development"), new("calendar.settings", "1", EnvironmentOptions.EnvironmentName)],
        [new(Bootstrap.NativeIssuer, Bootstrap.ObjectId, "managed-a", "Development", "canary")]);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1, start: false,
            configuration: new(JsonSerializer.Serialize(manifest, ManagementConfigurationOptions.Json), 32L * 1024 * 1024), scheduler: scheduler);
        selectedFixture = fixture;
        await fixture.StartReplicaAsync(selectSecurity: original => CountrySchedulerServer(CalendarSecurity(Bootstrap.WorkloadServer(original))));
        HttpClient editor = fixture.Client("operator-a");
        await Apply(editor, await Catalog(editor), "country-scheduler-catalog");
        ManagementPage<ManagementConfigurationDefinition> installed = await Definitions(editor);
        string sourceApp = installed.Items.Single(row => row.HostApplicationName == "CalendarAuthorityHost").ApplicationId!;
        string businessSource = installed.Items.Single(row => row.Kind == "common" && row.ConfigurationId == CountryScheduler.ConfigurationId).SourceId;
        string businessPublication = await ManagementConfigurationDistributionTests.PublishValue(editor, businessSource, "country-scheduler-values",
            "{\"BatchSize\":7,\"CheckpointBeforeCompletion\":true}");
        ManagementSchedulerSettingsSelection business = await CalendarRelease(editor, fixture.ApplicationA,
            CountryScheduler.ConfigurationId, businessPublication);
        // The child performs actual native bootstrap and applies these business values before
        // any Task is activated. No controlled Applied report is substituted for adoption.
        await using CountrySchedulerChild child = await CountrySchedulerChild.StartAsync(fixture, countries.Address, business);
        await child.ReadyAsync();
        DateTimeOffset due = (await CalendarDatabaseNow(fixture)).AddSeconds(8);
        var calendar = new ManagementSchedulerCalendar("daily", "runLatestOnce",
            LocalTime: due.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture), TimeZoneId: "UTC");
        string source = installed.Items.Single(row => row.Kind == "common" && row.ConfigurationId == "calendar.settings").SourceId;
        string publication = await ManagementConfigurationDistributionTests.PublishValue(editor, source, "country-calendar-values", CalendarPayload(calendar));
        ManagementSchedulerSettingsSelection sourceSettings = await CalendarRelease(editor, sourceApp, "calendar.settings", publication);
        string calendarTrigger = Guid.NewGuid().ToString("D");
        string requestedTrigger = Guid.NewGuid().ToString("D");
        string calendarTask = Guid.NewGuid().ToString("D");
        string requestedTask = Guid.NewGuid().ToString("D");
        Assert.AreEqual(200, (await CountrySchedulerCallAsync(fixture, backend => backend.CreateSchedulerTriggerAsync(sourceApp, "country-calendar-create",
            new(1, calendarTrigger, new("CountryData daily source", ManagementSchedulerCalendarProvider.Key, sourceSettings), "Select native calendar")))).Status);
        Assert.AreEqual(200, (await CountrySchedulerCallAsync(fixture, backend => backend.CreateSchedulerTriggerAsync(fixture.ApplicationA, "country-request-create",
            new(1, requestedTrigger, new("CountryData requested source", CountryScheduler.CustomSourceKey("managed-a"), business), "Select application custom source")))).Status);
        foreach (var (application, trigger) in new[] { (sourceApp, calendarTrigger), (fixture.ApplicationA, requestedTrigger) })
        {
            ManagementSchedulerTrigger value = (await CountrySchedulerCallAsync(fixture,
                backend => backend.ReadSchedulerTriggerAsync(application, trigger))).Value!;
            Assert.AreEqual(200, (await CountrySchedulerCallAsync(fixture, backend => backend.ChangeSchedulerTriggerStateAsync(application, trigger,
                "country-enable-" + trigger, value.ETag, new(1, "enable", "Enable the genuine selected source")))).Status);
        }
        var tasks = CountryScheduler.Tasks("managed-a", new(sourceApp, calendarTrigger), new(fixture.ApplicationA, requestedTrigger),
            business, sourceSettings, business, "customer-partition", "UTC");
        foreach (var (taskId, draft, key) in new[]
        {
            (calendarTask, tasks.Calendar, "country-calendar-task"), (requestedTask, tasks.Requested, "country-request-task")
        })
        {
            ManagementSchedulerTaskPreview preview = (await CountrySchedulerCallAsync(fixture,
                backend => backend.PreviewSchedulerTaskAsync(fixture.ApplicationA, new(1, draft)))).Value
                ?? throw new AssertFailedException("The maintained whole Task must have a valid native preview.");
            Assert.IsTrue(preview.Valid, string.Join(',', preview.Issues.Select(row => row.Code)));
            Assert.AreEqual(200, (await CountrySchedulerCallAsync(fixture, backend => backend.CreateSchedulerTaskAsync(fixture.ApplicationA, key,
                new(1, taskId, draft, "Save whole maintained Task", preview.TriggerETag, preview.DraftDigest)))).Status);
        }
        foreach (string taskId in new[] { calendarTask, requestedTask })
        {
            ManagementSchedulerTask value = (await CountrySchedulerCallAsync(fixture,
                backend => backend.ReadSchedulerTaskAsync(fixture.ApplicationA, taskId))).Value!;
            Assert.AreEqual(200, (await CountrySchedulerCallAsync(fixture, backend => backend.ChangeSchedulerTaskStateAsync(fixture.ApplicationA, taskId,
                "country-activate-" + taskId, value.ETag, new(1, "activate", "Activate exact retained native settings")))).Status);
        }
        await child.SourcesAsync(new(calendarTask, requestedTask, requestedTrigger));
        CountrySchedulerResult completed = await child.ResultAsync();
        Assert.AreEqual(2, completed.Prefixes);
        Assert.AreEqual(2, completed.Completions);
        Assert.AreEqual(7, completed.CapturedBatchSize);
        Assert.IsTrue(completed.ActualSettingsAdopted);
        Assert.AreEqual(business.ReleaseId, completed.AcceptedReleaseId);
        Assert.AreEqual(business.AssignmentGeneration, completed.AcceptedGeneration);
        Assert.IsTrue(completed.NativeScopesJoined);
        Assert.AreEqual(2, completed.RunIds.Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(5, completed.OriginalAttemptIds.Concat(completed.ContinuationAttemptIds)
            .Append(completed.RefusedCheckpointAttemptId).Distinct(StringComparer.Ordinal).Count());
        var actualTasks = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < completed.RunIds.Length; index++)
        {
            string run = completed.RunIds[index];
            using HttpResponseMessage response = await editor.GetAsync($"applications/{fixture.ApplicationA}/scheduler/runs/{run}");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            ManagementSchedulerRunDetail detail = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunDetail>(await response.Content.ReadAsByteArrayAsync())!;
            Assert.AreEqual("succeeded", detail.Run.State);
            Assert.HasCount(index == 0 ? 3 : 2, detail.Attempts);
            Assert.IsTrue(detail.Attempts.All(row => row.CallbackEntered == true && row.CallbackSettled == true && row.CleanupSucceeded == true));
            Assert.AreEqual("execution", detail.Attempts[0].Role);
            Assert.IsTrue(detail.Attempts.Skip(1).All(row => row.Role == "continuation"));
            Assert.AreEqual(completed.OriginalAttemptIds[index], detail.Attempts[0].AttemptId);
            Assert.AreEqual(completed.ContinuationAttemptIds[index], detail.Attempts[^1].AttemptId);
            if (index == 0)
            {
                Assert.AreEqual(completed.RefusedCheckpointAttemptId, detail.Attempts[1].AttemptId);
                Assert.AreEqual("unknown", detail.Attempts[1].BusinessCompletion);
            }
            Assert.IsNotNull(detail.OriginalEffectProvenance);
            Assert.AreEqual(detail.Attempts[^1].AttemptId, detail.OriginalEffectProvenance.AttemptId);
            Assert.AreEqual(detail.Attempts[^1].Build, detail.OriginalEffectProvenance.Build);
            Assert.AreEqual(Bootstrap.ObjectId, detail.Attempts[0].Executor.Subject);
            Assert.AreEqual(completed.RegistrationId, detail.Attempts[0].RegistrationId);
            Assert.AreEqual(CountryScheduler.JobKey("managed-a"), detail.Run.Job);
            Assert.IsNotNull(detail.Capsule);
            Assert.AreEqual(CountryScheduler.ExecutionContract, detail.Capsule.ExecutionContract);
            Assert.AreEqual(CountryScheduler.CheckpointContract, detail.Capsule.CheckpointContract);
            Assert.AreEqual(CountryScheduler.ResultContract, detail.Capsule.OriginalResultContract);
            Assert.AreEqual(business, detail.Capsule.JobSettings.Selection);
            Assert.AreEqual(run, detail.Capsule.OriginalOperation.Key);
            Assert.AreEqual(CountryMaintenanceJobs.CustomerJob, detail.Capsule.OriginalOperation.OperationName);
            Assert.IsTrue(actualTasks.Add(detail.Run.TaskId));
            Assert.AreEqual(index == 0 ? calendarTask : requestedTask, detail.Run.TaskId);
            Assert.AreEqual(index == 0 ? new(sourceApp, calendarTrigger) : new ManagementSchedulerTriggerReference(fixture.ApplicationA, requestedTrigger), detail.Run.Trigger);
        }
        CollectionAssert.AreEquivalent(new[] { calendarTask, requestedTask }, actualTasks.ToArray());
        await child.AssertDurableEffectsAsync();
    }

    private static async Task<T> CountrySchedulerCallAsync<T>(ManagementHostFixture fixture,
        Func<IManagementSchedulerBackend, Task<T>> call)
    {
        // Match a real request: this scoped target is intentionally immutable, and
        // its complete native authentication/transaction owner belongs to one call.
        await using SecurityHostContextScope owner = await CalendarScope(fixture.Services(), fixture, "operator-a");
        return await call(owner.Services.GetRequiredService<IManagementSchedulerBackend>());
    }

    private static ManagementSecurityOptions CountrySchedulerServer(ManagementSecurityOptions original)
    {
        var grants = original.Grants.ToList();
        foreach (string capability in SchedulerAuthority.Capabilities)
        {
            foreach (string type in new[] { SchedulerAuthority.TriggerResource, SchedulerAuthority.TaskResource, SchedulerAuthority.RunResource,
                SchedulerAuthority.JobResource, "management.application", "management.registration" })
            {
                grants.Add(new(original.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    subject: new(Bootstrap.NativeIssuer, Bootstrap.ObjectId), resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: type));
            }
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
            IdentityMappings = original.IdentityMappings,
            NativeProvider = original.NativeProvider,
            Grants = grants
        };
    }

    private sealed class CountrySchedulerChild(PrivateContainerDirectory files, PostgresMessageFixture database,
        CancellationTokenSource stop, Task<ProcessResult> process, OwnedRabbitService broker, string routeExchange) : IAsyncDisposable
    {
        internal static async Task<CountrySchedulerChild> StartAsync(ManagementHostFixture fixture, string countries,
            ManagementSchedulerSettingsSelection settings)
        {
            var files = new PrivateContainerDirectory();
            var stop = new CancellationTokenSource();
            PostgresMessageFixture? database = null;
            OwnedRabbitService? routeOwner = null;
            string? routeExchange = null;
            try
            {
                database = await PostgresMessageFixture.CreateAsync();
                Guid authority = Guid.NewGuid();
                await database.SqlAsync(PostgreSqlOperationSchema.GetInstallationSql(database.Schema + "_op"));
                await database.SqlAsync(PostgreSqlCoordinationSchema.GetInstallationSql(authority, database.Schema));
                await database.SqlAsync($"CREATE TABLE {database.Table("country_scheduler_effect")}(stage text NOT NULL,cutoff date NOT NULL,batch integer NOT NULL)");
                string descriptor = Path.Combine(files.Path, "country-scheduler.json");
                await PrivateContainerDirectory.WriteNewAsync(descriptor, JsonSerializer.SerializeToUtf8Bytes(
                    new CountrySchedulerInput(1, fixture.Origins[0] + fixture.Options.BasePath, countries, database.Schema, authority,
                        fixture.ApplicationA, settings.ReleaseId, settings.AssignmentGeneration)));
                await PrivateContainerDirectory.WriteNewAsync(Path.Combine(files.Path, "postgres.txt"), Encoding.UTF8.GetBytes(database.ConnectionString));
                await PrivateContainerDirectory.WriteNewAsync(Path.Combine(files.Path, "workload-token.txt"), Encoding.UTF8.GetBytes(
                    fixture.Token(Bootstrap.ObjectId, issuer: Bootstrap.NativeIssuer)));
                await PrivateContainerDirectory.WriteNewAsync(Path.Combine(files.Path, "scheduler-signing-public.pem"), Encoding.UTF8.GetBytes(fixture.SchedulerProcessSigningPublicKey));
                await PrivateContainerDirectory.WriteNewAsync(Path.Combine(files.Path, "management-ca.pem"), await File.ReadAllBytesAsync(fixture.ServerAuthorityFile));
                OwnedRabbitService server = await IntegrationServices.GetRabbitAsync();
                RabbitFixturePrincipal producer = server.CaptureInformation().Principals["other"];
                var owned = fixture.Options.Delivery!.CreateBrokerOptions();
                var setup = fixture.Options.Delivery.CreateBrokerOptions();
                RabbitFixturePrincipal installer = server.CaptureInformation().Principals["setup"];
                setup.UserName = installer.User;
                setup.Password = installer.Password;
                routeOwner = server;
                routeExchange = RabbitMqTopology.GetRouteExchange(setup.Capture(), CountryScheduler.OutcomeRoute);
                await RabbitMqTopology.InstallAsync(setup, new(new MessagingOptions(),
                    routes: [new MessageRouteDefinition<ManagementSchedulerOutcomeIntent>(CountryScheduler.OutcomeRoute,
                        MessageKind.Event, new ManagementSchedulerOutcomeIntentCodec())],
                    stores: [new("Messaging", CountryMaintenanceJobs.Database)]));
                await PrivateContainerDirectory.WriteNewAsync(Path.Combine(files.Path, "rabbit.json"), JsonSerializer.SerializeToUtf8Bytes(
                    new RuleEngineCountryDataBroker(owned.HostName, owned.Port, owned.ServerName, owned.VirtualHost,
                        owned.Namespace, owned.SubjectIssuer, producer.User, producer.Password)));
                await PrivateContainerDirectory.WriteNewAsync(Path.Combine(files.Path, "rabbit-ca.pem"), Encoding.UTF8.GetBytes(server.RootPem));
                Task<ProcessResult> running = ProcessRunner.RunAsync("dotnet", ["exec", "--fx-version", "10.0.12", "--roll-forward", "Disable",
                    MessageRpcProcessFixture.Binary, "scheduler-country-data", descriptor], files.Path, TimeSpan.FromSeconds(120),
                    new Dictionary<string, string?> { ["CORE_SERVICE_NAME"] = "managed-a", ["CORE_ENVIRONMENT"] = "Development" },
                    maximumCapturedBytesPerStream: 65_536, cancellationToken: stop.Token);
                return new(files, database, stop, running, server, routeExchange);
            }
            catch
            {
                stop.Dispose();
                try
                {
                    files.Dispose();
                }
                finally
                {
                    try
                    {
                        if (database is not null)
                        {
                            try
                            {
                                await database.SqlAsync($"DROP SCHEMA IF EXISTS \"{database.Schema}_op\" CASCADE");
                            }
                            finally
                            {
                                await database.DisposeAsync();
                            }
                        }
                    }
                    finally
                    {
                        if (routeOwner is not null && routeExchange is not null)
                        {
                            await DeleteCountryRouteAsync(routeOwner, routeExchange);
                        }
                    }
                }
                throw;
            }
        }

        internal async Task ReadyAsync()
        {
            await RabbitMqMessageFixture.UntilAsync(async () =>
            {
                if (process.IsCompleted)
                {
                    Assert.Fail("The actual CountryApplication exited before native adoption. " + (await process).StandardError);
                }
                return File.Exists(Path.Combine(files.Path, "country-ready.json"));
            }, TimeSpan.FromSeconds(45));
        }
        internal Task SourcesAsync(CountrySchedulerSources sources)
            => PrivateContainerDirectory.WriteNewAsync(Path.Combine(files.Path, "country-sources.json"), JsonSerializer.SerializeToUtf8Bytes(sources));
        internal async Task<CountrySchedulerResult> ResultAsync()
        {
            ProcessResult ended = await process;
            Assert.AreEqual(0, ended.ExitCode, ended.StandardError);
            Assert.IsTrue(ended.OutputDrained);
            CountrySchedulerResult result = JsonSerializer.Deserialize<CountrySchedulerResult>(await File.ReadAllBytesAsync(
                Path.Combine(files.Path, "country-result.json"))) ?? throw new AssertFailedException("The actual consumer must return its owned result.");
            Assert.AreEqual(ended.ProcessId, result.ProcessId);
            return result;
        }
        internal async Task AssertDurableEffectsAsync()
        {
            await using var effects = database.Source.CreateCommand($"SELECT stage,count(*),min(batch),max(batch) FROM {database.Table("country_scheduler_effect")} GROUP BY stage ORDER BY stage");
            await using NpgsqlDataReader rows = await effects.ExecuteReaderAsync();
            Assert.IsTrue(await rows.ReadAsync());
            Assert.AreEqual("complete", rows.GetString(0));
            Assert.AreEqual(2L, rows.GetInt64(1));
            Assert.AreEqual(7, rows.GetInt32(2));
            Assert.AreEqual(7, rows.GetInt32(3));
            Assert.IsTrue(await rows.ReadAsync());
            Assert.AreEqual("prefix", rows.GetString(0));
            Assert.AreEqual(2L, rows.GetInt64(1));
            Assert.IsFalse(await rows.ReadAsync());
            await rows.DisposeAsync();
            await using var journal = database.Source.CreateCommand($"SELECT count(*) FROM \"{database.Schema}_op\".operation_journal WHERE finalized AND result_payload IS NOT NULL");
            Assert.AreEqual(4L, (long)(await journal.ExecuteScalarAsync())!);
            await using var outbox = database.Source.CreateCommand($"SELECT count(*) FROM {database.Table("outbox")} WHERE purpose=0");
            Assert.AreEqual(4L, (long)(await outbox.ExecuteScalarAsync())!);
        }
        public async ValueTask DisposeAsync()
        {
            if (!process.IsCompleted)
            {
                await stop.CancelAsync();
            }
            try
            {
                ProcessResult joined = await process;
                if (!joined.OutputDrained)
                {
                    throw new InvalidOperationException("CountryData output is not joined; retain its private inputs and database custody at " + files.Path);
                }
            }
            catch (ProcessTimeoutException failure) when (failure.CleanupCompleted && failure.Result.OutputDrained) { }
            catch (ProcessOutputLimitException failure) when (failure.Result.OutputDrained) { }
            catch (System.ComponentModel.Win32Exception) { } // No child was started.
            // Unknown exit/cleanup faults propagate before this point. Keep the actual
            // data source, lease and private handoff while that process is unjoined.
            stop.Dispose();
            try
            {
                try
                {
                    await database.SqlAsync($"DROP SCHEMA IF EXISTS \"{database.Schema}_op\" CASCADE");
                }
                finally
                {
                    await database.DisposeAsync();
                }
            }
            finally
            {
                await DeleteCountryRouteAsync(broker, routeExchange);
            }
            files.Dispose();
        }

        private static async Task DeleteCountryRouteAsync(OwnedRabbitService server, string exchange)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            RabbitFixturePrincipal installer = server.CaptureInformation().Principals["setup"];
            await using IConnection connection = await server.CreateConnectionFactory(installer).CreateConnectionAsync(deadline.Token);
            await using IChannel channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token);
            await channel.ExchangeDeleteAsync(exchange, ifUnused: true, cancellationToken: deadline.Token);
        }
    }
}
