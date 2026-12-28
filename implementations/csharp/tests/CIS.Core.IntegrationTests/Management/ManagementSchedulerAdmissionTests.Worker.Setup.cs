using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;
using CIS.Management.Service.Configuration;
using CIS.Management.Service;
using CIS.Configuration;
using CIS.Coordination;
using CIS.Coordination.PostgreSql;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Service.Security;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Security;
using CIS.Security.Hosting;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationCatalogTests;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationDistributionTests;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    private const string NativeWorkerSubject = "scheduler-native-worker";
    private const string NativeWorkerDeniedSubject = "scheduler-native-denied";
    private static readonly ManagementCapabilityKey NativeWorkerJob = new(EnvironmentOptions.ApplicationName,
        "job", "alpha", "native-worker", "1");
    private static readonly MessageContract NativeWorkerExecution = new("native.worker.execution", 1);

    private static async Task<WorkerSetup> PrepareNativeWorker(bool holdAdmission = false, bool holdCallback = false,
        bool holdCleanup = false, bool sibling = false, ManagedWorkAdmission? managedAdmission = null,
        bool unboundSource = false, Func<JobHandlerBinding, JobHandlerBinding>? selectBinding = null,
        Func<ManagementHostFixture, Task<ManagementServiceOptions>>? selectServiceOptions = null,
        MessageContract? checkpointContract = null, int idleJobCount = 0, bool createInitialOccurrence = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(idleJobCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(idleJobCount, 200);
        ManagementHostFixture? fixture = null;
        IHost? clients = null;
        JobRuntime? jobs = null;
        var probe = new NativeWorkerProbe
        {
            HoldCallback = holdCallback,
            HoldCleanup = holdCleanup,
            HoldCleanupAfterEntry = managedAdmission is not null
        };
        CoordinationRuntime? nativeOwnership = null;
        try
        {
            var operation = new OperationDefinition<DebitInput, DebitReceipt>("NativeWorkerDebit", "management",
                new("debit-input", 1), new DebitNormalizer(), new DebitCodec(), _ => new DebitScopeResolver(), new()
                {
                    ExecuteCapabilities = ["debit.submit", "debit.read"],
                    LookupCapabilities = ["debit.read"]
                });
            var semantics = new JobExecutionContract(NativeWorkerExecution, [NativeWorkerExecution], [NativeWorkerExecution],
                checkpointContract: checkpointContract, operationName: operation.Name)
            {
                OriginalResultContract = new(operation.ResultContract.Identifier, operation.ResultContract.Version)
            };
            var configuration = new ManagementConfigurationContractReference("shared.settings", "1", SettingsShape);
            var definitions = new List<ManagementCapabilityDefinition>
            {
                new(ProviderKey, "Native worker source", ["inspect", "createConfigured", "configure"],
                    configurationContract: configuration, eventContract: EventContract,
                    eventShape: new("object", false, [new("Value", true, new("string", false))])),
                new(NativeWorkerJob, "Native worker Job", ["inspect", "configure", "manual"],
                    configurationContract: configuration, inputContract: new("admission.input", 1),
                    inputShape: new("object", false, [new("Value", true, new("string", false))]),
                    executionSupport: ManagementJobExecutionSupport.FromJobExecutionContract(semantics, operation))
            };
            for (int index = 0; index < idleJobCount; index++)
            {
                definitions.Add(new(NativeIdleJob(index), "Idle native worker Job", ["inspect", "configure", "manual"],
                    configurationContract: configuration, inputContract: new("admission.input", 1),
                    inputShape: new("object", false, [new("Value", true, new("string", false))]),
                    executionSupport: ManagementJobExecutionSupport.FromJobExecutionContract(semantics, operation)));
            }
            var selected = new ManagementSchedulerOptions(definitions, 8L * 1024 * 1024 * 1024,
            [
                new("managed-b", "Development", new("managed-b", "Development", ManagementHostFixture.Issuer,
                    "workload-b", "scheduler-fixture-b", "app-default")),
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, ManagementHostFixture.Issuer,
                        NativeWorkerSubject, "native-worker-binding", "app-default"))
            ]);
            var manifest = new ManagementConfigurationManifest(1,
                [new("shared.settings", "1", SettingsShape, "{\"Greeting\":\"native default\",\"Enabled\":true}")],
                [new("managed-b", "Development", "SourceHost", "shared.settings", "1"),
                    new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, "NativeWorkerHost", "shared.settings", "1")],
                [new("shared.settings", "1", "Development")], []);
            fixture = await ManagementHostFixture.CreateAsync(start: false,
                configuration: new(JsonSerializer.Serialize(manifest, ManagementConfigurationOptions.Json), 32L * 1024 * 1024), scheduler: selected);
            probe.Fixture = fixture;
            Guid coordinationAuthority = Guid.NewGuid();
            // Explicitly provision the existing RM-05 schema on the exact original Management
            // database/factory. Sharing a server with a differently named database is insufficient.
            await using (ILocalTransaction install = await fixture.Transactions.BeginAsync("management"))
            {
                await install.Context.UseAdoNetAsync(async (connection, transaction, token) =>
                {
                    await using DbCommand command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = PostgreSqlCoordinationSchema.GetInstallationSql(coordinationAuthority, fixture.Options.Persistence.Schema);
                    await command.ExecuteNonQueryAsync(token);
                });
                Assert.AreEqual(TransactionOutcome.Committed, (await install.CommitAsync()).Outcome);
            }
            var authority = new PostgreSqlCoordinationProvider(fixture.Transactions, "management", new()
            {
                AuthorityId = coordinationAuthority,
                Schema = fixture.Options.Persistence.Schema
            });
            var ownership = new CoordinationRuntime(authority, managedAdmission is null ? new() : new()
            {
                LeaseDuration = TimeSpan.FromSeconds(5),
                RenewalInterval = TimeSpan.FromMilliseconds(100),
                RequestTimeout = TimeSpan.FromSeconds(1),
                SafetyMargin = TimeSpan.FromSeconds(1),
                AcquisitionRecoveryTimeout = TimeSpan.FromSeconds(1),
                RecoveryObservationDelay = TimeSpan.FromMilliseconds(20),
                RenewalRetryDelay = TimeSpan.FromMilliseconds(50)
            });
            nativeOwnership = ownership;
            var liveCatalog = ConfigurationCatalog.Create([typeof(NativeWorkerSettings)], new ConfigurationOptions("NativeWorkerLive"));
            probe.LiveEntry = liveCatalog.Entries.Single();
            probe.LiveReader = liveCatalog.Reader;
            ManagementServiceOptions? serviceOptions = selectServiceOptions is null ? null : await selectServiceOptions(fixture);
            await fixture.StartReplicaAsync(selectSecurity: original => NativeWorkerSecurity(original, managedAdmission is not null), configure: builder =>
            {
                // This fixture-owned business root uses its real mapper/reader. The facade
                // retains its sole global Configuration owner/reader; no central enrollment is claimed.
                builder.Services.AddSingleton((NativeWorkerSettings)probe.LiveEntry.Instance);
                builder.Services.AddSingleton(probe);
                builder.Services.AddSingleton(ownership);
                builder.Services.AddSingleton<ICoordinationGuard>(authority);
                builder.Services.AddSingleton<ICoordinationTargetResolver>(new NativeWorkerTargetResolver());
                builder.Services.AddScoped<ICoordinationService>(services => new CoordinationService(ownership,
                    services.GetRequiredService<ICoordinationTargetResolver>(), services.GetRequiredService<ICapabilityAuthorizer>(),
                    LocalApplicationIdentity.Capture()));
                builder.Services.AddScoped<NativeWorkerMarker>();
                builder.Services.AddScoped<NativeWorkerHandler>();
                if (managedAdmission is not null)
                {
                    builder.Services.AddScoped<NativeManagedContinuousHandler>();
                }
                builder.Services.AddCisOperation(operation);
            }, serviceOptions: serviceOptions);
            HttpClient editor = fixture.Client("operator-a");
            string workerRegistration = Guid.NewGuid().ToString("D");
            using (var register = new HttpRequestMessage(HttpMethod.Put, "registrations/" + workerRegistration)
            {
                Content = new ByteArrayContent(ManagementWire.EncodeRequest(ManagementHostFixture.Request("native-worker-process")))
            })
            {
                register.Content.Headers.ContentType = new("application/json");
                using HttpResponseMessage response = await fixture.Client(NativeWorkerSubject).SendAsync(register);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
                probe.ApplicationId = ManagementWire.DecodeResponse<ManagementRegistrationReceipt>(await response.Content.ReadAsByteArrayAsync())!.ApplicationId;
            }
            await Apply(editor, await Catalog(editor), "native-worker-config-catalog");
            string common = (await Definitions(editor)).Items.Single(item => item.Kind == "common").SourceId;
            string publication = await PublishValue(editor, common, "native-worker-old-settings", "{\"Greeting\":\"captured old values\"}");
            var settings = new List<ManagementSchedulerSettingsSelection>();
            foreach (string application in new[] { probe.ApplicationId, fixture.ApplicationB })
            {
                ManagementConfigurationAssignmentMap map = await Map(editor, application);
                string release = (await CreateRelease(editor, application, map.ETag, "native-worker-release-" + application,
                    new(1, new("present", publication), new("absent"), "Capture original worker settings"))).Result!.ReleaseId!;
                var assigned = await Assign(editor, application, map.ETag, "native-worker-assign-" + application,
                    new(1, "replace", release, [], "Accept original worker settings"));
                settings.Add(new(application, "shared.settings", "1", release, assigned.Result!.Generation!));
            }
            await Adopt(fixture.Client(NativeWorkerSubject), settings[0]);
            await Adopt(fixture.Client("workload-b"), settings[1]);
            workerRegistration = await HistoryRegistration(fixture, NativeWorkerSubject);
            PostgreSqlManagementStore store = fixture.CreateSetupStore();
            await using (ILocalTransaction catalog = await fixture.Transactions.BeginAsync("management"))
            {
                await store.ApplySchedulerCatalogAsync(catalog.Context, selected, CancellationToken.None);
                Assert.AreEqual(TransactionOutcome.Committed, (await catalog.CommitAsync()).Outcome);
            }
            string trigger = Guid.NewGuid().ToString("D");
            await Effect(fixture, context => store.DecideSchedulerTriggerAsync(context,
                new(fixture.ApplicationB, "*", true, new(1, trigger,
                    new("Native worker source", ProviderKey, settings[1], true), "Create native worker source")),
                Editor, selected, CancellationToken.None));
            var admission = new AdmissionSetup(store, selected, trigger, settings[0], settings[1]);
            await NativeWorkerTask(fixture, admission, probe.ApplicationId, "account-alpha");
            if (sibling)
            {
                await NativeWorkerTask(fixture, admission, probe.ApplicationId, "account-beta");
            }
            for (int offset = 0; offset < idleJobCount; offset += 50)
            {
                // Each real source remains below the existing 64-Task fan-out bound. Its
                // retained settings and active Tasks follow the same normal native setup.
                await Adopt(fixture.Client(NativeWorkerSubject), settings[0]);
                await Adopt(fixture.Client("workload-b"), settings[1]);
                string idleTrigger = Guid.NewGuid().ToString("D");
                await Effect(fixture, context => store.DecideSchedulerTriggerAsync(context,
                    new(fixture.ApplicationB, "*", true, new(1, idleTrigger,
                        new("Idle native source " + (offset / 50).ToString(CultureInfo.InvariantCulture), ProviderKey, settings[1], true),
                        "Create idle native source")), Editor, selected, CancellationToken.None));
                var idleAdmission = admission with
                {
                    TriggerId = idleTrigger
                };
                for (int index = offset; index < Math.Min(offset + 50, idleJobCount); index++)
                {
                    await NativeWorkerTask(fixture, idleAdmission, probe.ApplicationId, "idle-resource-" + index.ToString(CultureInfo.InvariantCulture),
                        NativeIdleJob(index));
                }
            }
            if (idleJobCount > 0)
            {
                workerRegistration = await HistoryRegistration(fixture, NativeWorkerSubject);
            }
            if (createInitialOccurrence)
            {
                using HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, admission,
                    new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"native input\"}"));
                await Receipt(response);
            }
            await using (var create = fixture.Source.CreateCommand($"CREATE TABLE {AdmissionLimitTable(fixture, "native_worker_effect")}(run_id uuid PRIMARY KEY,amount integer NOT NULL)"))
            {
                await create.ExecuteNonQueryAsync();
            }
            HostApplicationBuilder clientBuilder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], DisableDefaults = true });
            clientBuilder.Logging.ClearProviders();
            fixture.RegisterBoundSchedulerClient(clientBuilder.Services, NativeWorkerSubject, "native-scheduler-worker");
            if (managedAdmission is not null)
            {
                fixture.RegisterBoundClient(clientBuilder.Services, NativeWorkerSubject, "native-worker-registration");
            }
            clients = clientBuilder.Build();
            await clients.StartAsync();
            IManagementSchedulerWorkerClient actual = clients.Services.GetRequiredService<IManagementSchedulerWorkerClient>();
            var held = new NativeWorkerClient(actual, holdAdmission);
            ManagementSchedulerJobRunSource source = unboundSource
                ? ManagementSchedulerJobRunSource.CreateUnbound(held, "1.0.0")
                : new(held, workerRegistration, "1.0.0");
            var definition = new JobDefinition(NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId,
                "Native worker", "native", [JobExecutionMode.Scheduled], ["native.jobs.execute"]);
            JobHandlerBinding binding = JobHandlerBinding.Scheduled<NativeWorkerInput, NativeWorkerHandler>(definition, new NativeWorkerCodec())
                .WithExecutionContract(semantics).WithCapturedSettings<NativeWorkerSettings>("1");
            JobHandlerBinding compatibleBinding = binding;
            binding = selectBinding?.Invoke(binding) ?? binding;
            var bindings = new List<JobHandlerBinding> { binding };
            var configuredJobs = new List<JobSettings>
            {
                new(NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId, new(JobExecutionMode.Scheduled), enabled: true)
            };
            for (int index = 0; index < idleJobCount; index++)
            {
                ManagementCapabilityKey key = NativeIdleJob(index);
                var idleDefinition = new JobDefinition(key.ExecutionScope, key.DefinitionId, "Idle native worker", "native",
                    [JobExecutionMode.Scheduled], ["native.jobs.execute"]);
                bindings.Add(JobHandlerBinding.Scheduled<NativeWorkerInput, NativeWorkerHandler>(idleDefinition, new NativeWorkerCodec())
                    .WithExecutionContract(semantics).WithCapturedSettings<NativeWorkerSettings>("1"));
                configuredJobs.Add(new(key.ExecutionScope, key.DefinitionId, new(JobExecutionMode.Scheduled), enabled: true));
            }
            var limits = new JobRuntimeLimits(maximumInvocations: 1);
            var catalogDefinition = new JobCatalog([new(NativeWorkerJob.ExecutionScope, "native", "Native")], bindings, limits);
            var local = new JobConfigurationSnapshot(1, true, jobs: configuredJobs, limits: limits);
            var gate = new CIS.CommonTesting.ManualManagedWorkAdmission();
            gate.Set(new(ManagedWorkAdmissionState.Ready, true, 1));
            jobs = new(catalogDefinition, new NativeWorkerScopes(fixture, NativeWorkerSubject, probe), local, source, null, null,
                (IManagedWorkAdmission?)managedAdmission ?? gate);
            await ownership.StartAsync();
            await jobs.StartAsync();
            return new(fixture, ownership, clients, jobs, source, held, probe, gate, binding,
                (await Capsules(fixture)).OrderBy(item => item.ResourceId, StringComparer.Ordinal).ToArray())
            {
                Catalog = catalogDefinition,
                CompatibleBinding = compatibleBinding,
                CoordinationAuthority = coordinationAuthority
            };
        }
        catch (Exception failure)
        {
            if (failure is CoreConfigurationException configurationFailure)
            {
                Console.WriteLine("WORK161 Configuration issues: " + string.Join("; ", configurationFailure.Issues.Take(16)
                    .Select(issue => issue.Code + "/" + issue.Key + ": " + issue.Explanation)));
            }
            probe.CallbackRelease.TrySetResult();
            probe.CleanupRelease.TrySetResult();
            probe.ContinuousRelease.TrySetResult();
            probe.ContinuousSecondRelease.TrySetResult();
            if (jobs is not null)
            {
                await jobs.DisposeAsync();
            }
            if (clients is not null)
            {
                await clients.StopAsync();
                clients.Dispose();
            }
            if (nativeOwnership is not null)
            {
                await nativeOwnership.DisposeAsync();
            }
            if (fixture is not null)
            {
                await fixture.DisposeAsync();
            }
            throw;
        }
    }

    private static ManagementCapabilityKey NativeIdleJob(int index)
        => new(EnvironmentOptions.ApplicationName, "job", NativeWorkerJob.ExecutionScope,
            "native-worker-idle-" + index.ToString("D3", CultureInfo.InvariantCulture), "1");

    private static async Task NativeWorkerTask(ManagementHostFixture fixture, AdmissionSetup setup, string applicationId, string resource,
        ManagementCapabilityKey? job = null)
    {
        string id = Guid.NewGuid().ToString("D");
        var draft = new ManagementSchedulerTaskDraft("Native exact worker", new(fixture.ApplicationB, setup.TriggerId), job ?? NativeWorkerJob,
            new("constant", resource), [new("/Value", "field", SourcePath: "/Value")], setup.JobSettings, setup.TriggerSettings, Enabled: true);
        ManagementSchedulerTaskPreview preview = (await setup.Store.PreviewSchedulerTaskAsync(applicationId, new(1, draft), setup.Selected, CancellationToken.None)).Value!;
        Assert.IsTrue(preview.Valid, string.Join(',', preview.Issues.Select(issue => issue.Code)));
        await Effect(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
            new(applicationId, "*", true, new(1, id, draft, "Create native worker", preview.TriggerETag, preview.DraftDigest)), Editor, setup.Selected, CancellationToken.None));
        ManagementSchedulerTask task = (await setup.Store.ReadSchedulerTaskAsync(applicationId, id, CancellationToken.None)).Value!;
        await Effect(fixture, context => setup.Store.ChangeSchedulerTaskStateAsync(context,
            new(applicationId, id, task.ETag, new(1, "activate", "Activate native exact worker")), Editor, setup.Selected, CancellationToken.None));
    }

    private static ManagementSecurityOptions NativeWorkerSecurity(ManagementSecurityOptions original, bool managedWorker = false,
        bool originalResolver = false)
    {
        var grants = original.Grants.Concat(AdmissionGrants()).ToList();
        var identity = new SecuritySubject(ManagementHostFixture.Issuer, NativeWorkerSubject);
        grants.Add(new(ManagementHostFixture.Profile, "management.registrations.write", EnvironmentOptions.ApplicationName,
            EnvironmentOptions.EnvironmentName, subject: identity));
        foreach (string capability in new[] { SchedulerAuthority.WorkerAdmit, SchedulerAuthority.WorkerReport, SchedulerAuthority.WorkerRead,
            SchedulerAuthority.WorkerLateReport })
        {
            grants.Add(Grant(NativeWorkerSubject, capability, SchedulerAuthority.RunResource));
        }
        if (originalResolver)
        {
            grants.Add(Grant(NativeWorkerSubject, SchedulerAuthority.WorkerReconcile, SchedulerAuthority.RunResource));
        }
        CoordinationKey key = new(EnvironmentOptions.EnvironmentName, NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId, "account-alpha");
        foreach (string capability in new[] { "native.jobs.execute", "native.coordination.acquire" })
        {
            grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                subject: identity, resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: "coordination-duty",
                resourceIdentifier: key.GetResourceIdentifier()));
        }
        foreach (string capability in new[] { "debit.submit", "debit.read" })
        {
            grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                subject: identity, resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: "account", resourceIdentifier: "account-alpha"));
        }
        if (managedWorker)
        {
            grants.Add(Grant(NativeWorkerSubject, SchedulerAuthority.WorkerRead, "management.registration"));
            CoordinationKey continuous = new(EnvironmentOptions.EnvironmentName, NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId, "account-beta");
            foreach (string capability in new[] { "native.jobs.execute", "native.coordination.acquire" })
            {
                grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    subject: identity, resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: "coordination-duty",
                    resourceIdentifier: continuous.GetResourceIdentifier()));
            }
            foreach (string capability in new[] { "debit.submit", "debit.read" })
            {
                grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    subject: identity, resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: "account", resourceIdentifier: "account-beta"));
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
            NativeProvider = original.NativeProvider,
            IdentityMappings = original.IdentityMappings.Concat(new[]
            {
                new SecurityIdentityMapping(identity, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName),
                new SecurityIdentityMapping(new(ManagementHostFixture.Issuer, NativeWorkerDeniedSubject), EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName)
            }).ToArray(),
            Grants = grants,
            AdditionalCapabilities = original.AdditionalCapabilities.Concat(new[]
            {
                "native.jobs.execute", "native.coordination.acquire", "debit.submit", "debit.read"
            }).Distinct(StringComparer.Ordinal).ToArray()
        };
    }
}
