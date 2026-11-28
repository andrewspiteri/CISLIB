using System.Data.Common;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Azure.Core.Pipeline;
using CIS.Configuration;
using CIS.Coordination;
using CIS.Coordination.Hosting;
using CIS.Coordination.PostgreSql;
using CIS.Examples.CountryData;
using CIS.Examples.CountryData.Coordination;
using CIS.Hosting;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Hosting;
using CIS.Messaging;
using CIS.Messaging.Hosting;
using CIS.Messaging.PostgreSql;
using CIS.Messaging.RabbitMQ;
using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Operations.PostgreSql;
using CIS.RestClient.Http;
using CIS.Security;
using CIS.Security.Hosting;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace CIS.Tests.MessagingCrashFixture;

internal static partial class Program
{
    private const string CountrySchedulerProfile = "country-scheduler-worker";

    private static async Task RunCountrySchedulerAsync(string descriptor)
    {
        string phase = "handoff";
        try
        {
            await RunCountrySchedulerCoreAsync(descriptor, next => phase = next);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("CountryData Scheduler phase " + phase + " failed: " + error.GetType().Name);
            throw;
        }
    }

    private static async Task RunCountrySchedulerCoreAsync(string descriptor, Action<string> phase)
    {
        string directory = Path.GetDirectoryName(descriptor)!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        CancellationToken token = deadline.Token;
        CountrySchedulerInput input = await ReadCountryJsonAsync<CountrySchedulerInput>(descriptor);
        Schema(input.Schema);
        if (input.Version != 1 || input.CoordinationAuthority == Guid.Empty || !OwnUuid(input.ApplicationId)
            || !CountryLoopback(input.ManagementUrl, true) || !CountryLoopback(input.CountrySourceUrl, false))
        {
            throw new InvalidDataException("Use one bounded owned native CountryData scenario.");
        }
        LocalApplicationIdentity identity = LocalApplicationIdentity.Capture();
        string bearer = await CountryTextAsync(directory, "workload-token.txt");
        using RSA signing = RSA.Create();
        signing.ImportFromPem(await CountryTextAsync(directory, "scheduler-signing-public.pem"));
        using X509Certificate2 root = X509Certificate2.CreateFromPem(await CountryTextAsync(directory, "management-ca.pem"));
        var trust = new RestHttpServerTrust([root], X509RevocationMode.NoCheck);
        var connection = new NpgsqlConnectionStringBuilder(await CountryTextAsync(directory, "postgres.txt"));
        if (connection.Host is not ("localhost" or "127.0.0.1" or "::1") || !connection.Pooling
            || connection.MaxPoolSize is < 1 or > 6 || connection.Enlist || connection.ApplicationName != input.Schema)
        {
            throw new InvalidDataException("Select only the parent-owned original transaction database.");
        }
        RuleEngineCountryDataBroker broker = await ReadCountryJsonAsync<RuleEngineCountryDataBroker>(Path.Combine(directory, "rabbit.json"));
        var rabbit = new RabbitMqOptions
        {
            HostName = broker.Host,
            Port = broker.Port,
            ServerName = broker.ServerName,
            VirtualHost = broker.VirtualHost,
            Namespace = broker.Namespace,
            SubjectIssuer = broker.SubjectIssuer,
            SecurityProfile = CountryBrokerProfile,
            UserName = broker.User,
            Password = broker.Password,
            TrustedRootCertificatePem = await CountryTextAsync(directory, "rabbit-ca.pem"),
            ValidateTopologyEquivalence = false,
            EndpointNamespaces = [new(identity.Application, identity.Environment, "management")]
        };
        var management = new ManagementClientOptions("country-scheduler-management") { BaseUrl = input.ManagementUrl };
        var configuration = new ManagementConfigurationClientOptions("country-scheduler-configuration") { BaseUrl = input.ManagementUrl };
        var scheduler = new ManagementSchedulerClientOptions("country-scheduler-native") { BaseUrl = input.ManagementUrl };
        using var exchange = new CountryWorkloadExchange(bearer);
        using var sdk = new HttpClient(exchange);
        string assertion = Path.Combine(directory, "country-assertion.txt");
        await File.WriteAllTextAsync(assertion, "owned.fixture.country.assertion", token);
        var central = new CISApplicationCentralConfigurationOptions(management, configuration,
            new(management.RestClientName)
            {
                ReportingInterval = TimeSpan.FromMilliseconds(100),
                ControlCheckInterval = TimeSpan.FromSeconds(5)
            },
            async cancellation => (await CountryNativePreparation.CreateAsync(management, configuration, rabbit, identity,
                trust, assertion, new HttpClientTransport(sdk), cancellation, scheduler,
                policy => CountrySchedulerPolicy(policy, identity), services =>
                {
                    services.AddAuthentication().AddJwtBearer(CountrySchedulerProfile, options =>
                    {
                        options.MapInboundClaims = false;
                        options.TokenValidationParameters = new()
                        {
                            ValidIssuer = CountryIssuer,
                            ValidAudience = "management-native-service",
                            IssuerSigningKey = new RsaSecurityKey(signing),
                            RequireSignedTokens = true,
                            ValidateIssuerSigningKey = true,
                            ValidateIssuer = true,
                            ValidateAudience = true,
                            ValidateLifetime = true,
                            ClockSkew = TimeSpan.Zero,
                            ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
                        };
                    });
                    services.AddCisSecurityProjection(CountrySchedulerProfile, _ => new SchedulerProjection());
                })).Descriptor)
        {
            Environment = identity.Environment,
            ExpectedCohortId = "canary",
            Timeout = TimeSpan.FromSeconds(30)
        };
        await using NpgsqlDataSource data = NpgsqlDataSource.Create(connection.ConnectionString);
        var probe = new CountrySchedulerWork(input.Schema);
        var assembly = typeof(CountryApplication).Assembly;
        string file = Path.GetFileName(assembly.Location);
        File.Copy(assembly.Location, Path.Combine(directory, file));
        string inventory = Path.Combine(directory, "country.types.json");
        await File.WriteAllBytesAsync(inventory, JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            hostAssembly = assembly.FullName,
            assemblies = new[] { new { assemblyName = assembly.FullName, relativePath = file } }
        }), token);
        phase("compose");
        await using CISApplication app = CountryApplication.CreateService([], builder =>
        {
            builder.WebHost!.UseKestrel().UseUrls("http://127.0.0.1:0");
            builder.LoggingEnabled = false;
            builder.Host.Logging.ClearProviders();
            builder.TypeManager = new(assembly)
            {
                AssemblyManifestPath = inventory
            };
            builder.Configuration = new(assembly.GetName().Name!)
            {
                Factories = new Dictionary<Type, Func<IConfigurationObject>>
                {
                    [typeof(CountrySettings)] = () => new CountrySettings { SourceUrl = input.CountrySourceUrl }
                }
            };
            builder.Services.AddCisAdoNetDatabase(CountryMaintenanceJobs.Database, _ => data,
                new()
                {
                    SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
                });
            builder.Services.AddSingleton<IOperationJournal>(new PostgreSqlOperationJournal(new()
            {
                Schema = input.Schema + "_op"
            }));
            builder.Services.AddCisOperations();
            builder.Services.AddCisOperation(CountryDormancyOperations.Original(_ => new CountrySchedulerOperationScope()));
            builder.Services.AddCisOperation(CountryDormancyOperations.Prefix(_ => new CountrySchedulerOperationScope()));
            builder.Services.AddSingleton<ICoordinationProvider>(services => new PostgreSqlCoordinationProvider(
                services.GetRequiredService<ILocalTransactionFactory>(), CountryMaintenanceJobs.Database,
                new()
                {
                    AuthorityId = input.CoordinationAuthority,
                    Schema = input.Schema
                }));
            builder.Services.AddSingleton<ICoordinationTargetResolver>(new CountrySchedulerTarget());
            builder.Services.AddCisCoordination(new()
            {
                LeaseDuration = TimeSpan.FromSeconds(5),
                RenewalInterval = TimeSpan.FromMilliseconds(100),
                RequestTimeout = TimeSpan.FromSeconds(1),
                SafetyMargin = TimeSpan.FromSeconds(1),
                AcquisitionRecoveryTimeout = TimeSpan.FromSeconds(1),
                RecoveryObservationDelay = TimeSpan.FromMilliseconds(20),
                RenewalRetryDelay = TimeSpan.FromMilliseconds(50)
            });
            builder.Services.AddSingleton<ICustomerDormancyWork>(probe);
            builder.Services.AddSingleton<IJobExecutionScopeFactory>(services => new CountrySchedulerScopes(services, bearer, probe));
            builder.Services.AddSingleton<IMessagingStore>(new PostgreSqlMessagingStore(new()
            {
                Schema = input.Schema
            }));
            builder.Services.AddCisMessageStore(new("Messaging", CountryMaintenanceJobs.Database));
            builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, BrokerOnlyScheme>("cis-rabbitmq", _ => { });
            builder.Services.AddCisRabbitMqMessaging(rabbit);
            CountryScheduler.Configure(builder, central, scheduler, TimeSpan.FromMilliseconds(100), enabled: true);
        });
        phase("start");
        await app.StartAsync(token);
        ManagementRegistration registration = app.Services.GetRequiredService<ManagementRegistration>();
        ConfigurationRuntime settings = app.Services.GetRequiredService<ConfigurationRuntime>();
        await WaitForCountryAsync(() => Task.FromResult(registration.CaptureStatus().Admission?.AdmissionAllowed == true
            && settings.CaptureStatus().Entries.Single(row => row.ConfigurationType == typeof(CustomerDormancySettings))
                .Acceptance is { HasIntactAcceptedState: true, LastAccepted: { } accepted }
            && accepted.Desired.ReleaseId == input.SettingsReleaseId && accepted.Desired.AssignmentGeneration == input.SettingsGeneration), token);
        ConfigurationAcceptanceStatus acceptance = settings.CaptureStatus().Entries.Single(row =>
            row.ConfigurationType == typeof(CustomerDormancySettings)).Acceptance!;
        ConfigurationDesiredIdentity acceptedSettings = acceptance.LastAccepted!.Desired;
        bool adopted = acceptance.HasIntactAcceptedState && acceptedSettings.ReleaseId == input.SettingsReleaseId
            && acceptedSettings.AssignmentGeneration == input.SettingsGeneration;
        await MarkerAsync(Path.Combine(directory, "country-ready.json"), new
        {
            registration.CaptureStatus().RegistrationId
        });
        await WaitForCountryAsync(() => Task.FromResult(File.Exists(Path.Combine(directory, "country-sources.json"))), token);
        CountrySchedulerSources sources = await ReadCountryJsonAsync<CountrySchedulerSources>(Path.Combine(directory, "country-sources.json"));
        var client = app.Services.GetRequiredKeyedService<IManagementSchedulerClient>(scheduler.RestClientName);
        var worker = app.Services.GetRequiredKeyedService<IManagementSchedulerWorkerClient>(scheduler.RestClientName);
        var source = app.Services.GetRequiredService<ManagementSchedulerJobRunSource>();
        phase("custom-event");
        var submitted = await CountryScheduler.SubmitAsync(client, input.ApplicationId, sources.RequestedTriggerId,
            Guid.NewGuid().ToString("D"), DateTimeOffset.UtcNow, new("customer-partition", new(2026, 11, 28)), token);
        if (!submitted.Exchange.Success || submitted.Exchange.Value is null)
        {
            throw new InvalidOperationException("The actual public application source did not confirm its original event.");
        }
        phase("prefixes");
        var capsules = new List<ManagementSchedulerRunCapsule>(2);
        foreach (string task in new[] { sources.CalendarTaskId, sources.RequestedTaskId })
        {
            ManagementSchedulerRun? run = null;
            await WaitForCountryAsync(async () =>
            {
                var read = await client.GetRunsAsync(input.ApplicationId, new(TaskId: task), new(10), cancellationToken: token);
                run = read.Exchange.Value?.Items.SingleOrDefault();
                return read.Exchange.Success && run?.State == "outcomeUnknown";
            }, token);
            var captured = await worker.GetRunCapsuleAsync(registration.CaptureStatus().RegistrationId, run!.RunId, cancellationToken: token);
            capsules.Add(captured.Exchange.Success && captured.Exchange.Value is { } value ? value
                : throw new InvalidOperationException("The exact original native capsule must remain readable."));
        }
        phase("explicit-continuation");
        var originals = new List<string>(2);
        var continuations = new List<string>(2);
        string? refusedCheckpointAttempt = null;
        foreach (ManagementSchedulerRunCapsule capsule in capsules)
        {
            var scopes = app.Services.GetRequiredService<IJobExecutionScopeFactory>();
            AdmittedJobRun admitted;
            await using (IJobExecutionScope scope = await scopes.CreateAsync(new(capsule.Job.ExecutionScope,
                capsule.Job.DefinitionId, capsule.ResourceId, JobExecutionMode.Scheduled), token))
            {
                var handler = scope.Services.GetRequiredService<CustomerDormancyJob>();
                admitted = await handler.CreateContinuationAsync(client, source, capsule, token);
                if (refusedCheckpointAttempt is null)
                {
                    OperationLookup<CustomerDormancyCheckpoint> actual = await scope.Services.GetRequiredService<IDurableOperationService>()
                        .GetResultAsync<CustomerDormancyCheckpoint>(new(CountryScheduler.CheckpointOperation,
                            capsule.OriginalOperation.RequestedScope, capsule.OriginalOperation.Key), token);
                    CustomerDormancyCheckpoint retained = actual.Disposition == OperationLookupDisposition.Found && actual.Decision?.Value is { } found
                        ? found : throw new InvalidOperationException("The negative witness needs the genuine committed prefix.");
                    AdmittedJobRun mismatched = source.CreateContinuation(capsule, capsule.Job, new(capsule.RunId,
                        capsule.OriginalOperation, CountryScheduler.CheckpointContract, retained.OriginalAttemptId,
                        retained.Cursor, new string('0', 64)));
                    ScheduledJobResult refused = await DispatchCountryUntilOwnedAsync(app, mismatched, token);
                    if (refused.Outcome != ScheduledJobOutcome.Indeterminate || refused.ReasonCode != "customer.checkpoint_unconfirmed"
                        || probe.Completions != 0)
                    {
                        throw new InvalidOperationException("An admitted but false checkpoint digest must refuse before final business work.");
                    }
                    await using NpgsqlCommand noFinalEffect = data.CreateCommand($"SELECT count(*) FROM \"{input.Schema}\".country_scheduler_effect WHERE stage='complete'");
                    if ((long)(await noFinalEffect.ExecuteScalarAsync(token))! != 0)
                    {
                        throw new InvalidOperationException("Checkpoint mismatch must leave the original final effect absent.");
                    }
                    refusedCheckpointAttempt = source.GetAttempt(mismatched).AttemptId;
                }
            }
            ScheduledJobResult result = await DispatchCountryUntilOwnedAsync(app, admitted, token);
            if (result.Outcome != ScheduledJobOutcome.Completed || result.Completion?.Outcome != TransactionOutcome.Committed)
            {
                throw new InvalidOperationException("The explicit guarded continuation must commit the original business result: " + result.Outcome + "/" + result.ReasonCode);
            }
            originals.Add(source.GetAttempt(admitted).AdmissionCommand?.Checkpoint?.OriginalAttemptId
                ?? throw new InvalidOperationException("The actual continuation must retain its admitted original prefix attempt."));
            continuations.Add(source.GetAttempt(admitted).AttemptId);
        }
        phase("stop");
        await app.StopAsync(token);
        await MarkerAsync(Path.Combine(directory, "country-result.json"), new CountrySchedulerResult(System.Environment.ProcessId,
            identity.InstanceId, registration.CaptureStatus().RegistrationId, capsules.Select(row => row.RunId).ToArray(),
            originals.ToArray(), continuations.ToArray(), probe.Prefixes, probe.Completions, probe.CapturedBatchSize,
            adopted, probe.CreatedScopes == probe.DisposedScopes, acceptedSettings.ReleaseId, acceptedSettings.AssignmentGeneration,
            refusedCheckpointAttempt ?? throw new InvalidOperationException("The focused checkpoint refusal must actually execute.")));
    }

    private static async Task<ScheduledJobResult> DispatchCountryUntilOwnedAsync(CISApplication app, AdmittedJobRun admitted, CancellationToken token)
    {
        while (true)
        {
            ScheduledJobResult result = await app.Services.GetRequiredService<ScheduledJobDispatcher>().DispatchAsync(admitted, token);
            if (result.Outcome != ScheduledJobOutcome.Busy)
            {
                return result;
            }
            await Task.Delay(100, token);
        }
    }

    private static void CountrySchedulerPolicy(SecurityOptions policy, LocalApplicationIdentity identity)
    {
        var subject = new SecuritySubject(CountryIssuer, CountryObjectId);
        policy.Profiles.Add(new(CountrySchedulerProfile, SecurityProfileKind.Native, SecurityProfileRoles.Inbound,
            authenticationScheme: CountrySchedulerProfile, identityMappings: [new(subject, identity.Application, identity.Environment)]));
        CoordinationKey key = new(identity.Environment, CountryMaintenanceJobs.CustomerScope, CountryMaintenanceJobs.CustomerJob, "customer-partition");
        foreach (string capability in new[] { "customer.mark.dormant", "customer.dormancy.read", "country.scheduler.acquire" })
        {
            policy.Capabilities.Add(capability);
            bool acquire = capability == "country.scheduler.acquire";
            policy.Grants.Add(new(CountrySchedulerProfile, capability, identity.Application, identity.Environment, subject: subject,
                resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: acquire ? "coordination-duty" : "customer-partition",
                resourceIdentifier: acquire ? key.GetResourceIdentifier() : "customer-partition"));
            if (!acquire)
            {
                // Jobs authorizes the complete selected duty, Operations authorizes the separately resolved business object.
                policy.Grants.Add(new(CountrySchedulerProfile, capability, identity.Application, identity.Environment, subject: subject,
                    resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: "coordination-duty", resourceIdentifier: key.GetResourceIdentifier()));
            }
        }
    }

    private sealed class CountrySchedulerTarget : ICoordinationTargetResolver
    {
        public ValueTask<CoordinationTarget?> ResolveAsync(CoordinationRequest request, LocalApplicationIdentity application, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<CoordinationTarget?>(request.ExecutionScope == CountryMaintenanceJobs.CustomerScope
                && request.DutyId == CountryMaintenanceJobs.CustomerJob && request.ResourceId == "customer-partition"
                ? CoordinationTarget.ForDuty(new(application.Environment, request.ExecutionScope, request.DutyId, request.ResourceId),
                    application.Application, ["country.scheduler.acquire"]) : null);
    }

    private sealed class CountrySchedulerOperationScope : IOperationScopeResolver
    {
        public ValueTask<OperationScope> ResolveAsync(string operationName, string requestedScope, CallerContext? caller, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(requestedScope == CountryMaintenanceJobs.CustomerScope
                ? new OperationScope("country-customers", "customer-partition", "customer-partition")
                : throw new ArgumentException("Select only the actual bounded customer responsibility."));
    }

    private sealed class CountrySchedulerScopes(IServiceProvider root, string bearer, CountrySchedulerWork probe) : IJobExecutionScopeFactory
    {
        public async ValueTask<IJobExecutionScope> CreateAsync(JobScopeRequest request, CancellationToken cancellationToken = default)
        {
            await using AsyncServiceScope native = root.CreateAsyncScope();
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = native.ServiceProvider, RequestAborted = cancellationToken };
            http.Request.Headers.Authorization = "Bearer " + bearer;
            AuthenticateResult result = await native.ServiceProvider.GetRequiredService<IAuthenticationService>().AuthenticateAsync(http, CountrySchedulerProfile);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException("The independent actual CountryData workload must authenticate.", result.Failure);
            }
            SecurityHostContextScope scope = await SecurityHostContextScope.CreateAsync(root, CountrySchedulerProfile, result, cancellationToken);
            Interlocked.Increment(ref probe.CreatedScopes);
            return new CountrySchedulerScope(scope, probe);
        }
    }

    private sealed class CountrySchedulerScope(SecurityHostContextScope inner, CountrySchedulerWork probe) : IJobExecutionScope
    {
        public IServiceProvider Services => inner.Services;
        public async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            Interlocked.Increment(ref probe.DisposedScopes);
        }
    }

    private sealed class CountrySchedulerWork(string schema) : ICustomerDormancySchedulerWork
    {
        internal int Prefixes;
        internal int Completions;
        internal int CapturedBatchSize;
        internal int CreatedScopes;
        internal int DisposedScopes;
        public Task<CustomerDormancyResult> ApplyAsync(ILocalTransactionContext context, CustomerDormancyInput input,
            MessageOperationReference originalOperation, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("This native branch proves the selected maintained recipe only.");
        public async Task<(string Cursor, int ChangedCustomers)> ApplyPrefixAsync(ILocalTransactionContext context,
            CustomerDormancyInput input, CustomerDormancySettings settings, CancellationToken token)
        {
            CapturedBatchSize = settings.BatchSize;
            await Write(context, "prefix", input, settings.BatchSize, token);
            Interlocked.Increment(ref Prefixes);
            return ("customers:7", settings.BatchSize);
        }
        public async Task<CustomerDormancyResult> CompleteAsync(ILocalTransactionContext context, CustomerDormancyInput input,
            CustomerDormancySettings settings, CustomerDormancyCheckpoint? checkpoint, CancellationToken token)
        {
            if (checkpoint is not { Cursor: "customers:7", ChangedCustomers: 7 } || settings.BatchSize != 7)
            {
                throw new InvalidOperationException("The actual continuation must use its retained prefix and detached captured settings.");
            }
            await Write(context, "complete", input, settings.BatchSize, token);
            Interlocked.Increment(ref Completions);
            return new(checkpoint.ChangedCustomers);
        }
        private Task Write(ILocalTransactionContext context, string stage, CustomerDormancyInput input, int batch, CancellationToken token)
            => context.UseAdoNetAsync(async (connection, transaction, cancellation) =>
            {
                await using DbCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"INSERT INTO \"{schema}\".country_scheduler_effect(stage,cutoff,batch) VALUES(@stage,@cutoff,@batch)";
                foreach (var pair in new (string, object)[] { ("stage", stage), ("cutoff", input.InactiveBefore), ("batch", batch) })
                {
                    DbParameter value = command.CreateParameter();
                    value.ParameterName = pair.Item1;
                    value.Value = pair.Item2;
                    command.Parameters.Add(value);
                }
                await command.ExecuteNonQueryAsync(cancellation);
            }, token);
    }
}
