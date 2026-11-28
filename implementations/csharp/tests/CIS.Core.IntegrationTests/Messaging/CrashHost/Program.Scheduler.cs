using System.Buffers.Binary;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CIS.CommonTesting;
using CIS.Configuration;
using CIS.Coordination;
using CIS.Coordination.PostgreSql;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Hosting;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Messaging.Hosting;
using CIS.Messaging.PostgreSql;
using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Operations.PostgreSql;
using CIS.RestClient;
using CIS.RestClient.Hosting;
using CIS.RestClient.Http;
using CIS.Security;
using CIS.Security.Hosting;
using CIS.Startup.Hosting;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace CIS.Tests.MessagingCrashFixture;

internal static partial class Program
{
    private const string SchedulerProfile = "scheduler-process-native";
#if SCHEDULER_ARTIFACT_B
    private const string SchedulerArtifact = "B";
#else
    private const string SchedulerArtifact = "A";
#endif

    static partial void SelectSchedulerCommand(string[] args, ref Task? command)
    {
        if (args is ["scheduler-native", string descriptor])
        {
            command = RunSchedulerAsync(Absolute(descriptor));
        }
    }

    private static async Task RunSchedulerAsync(string descriptor)
    {
        string directory = Path.GetDirectoryName(descriptor)!;
        if (new FileInfo(descriptor).Length is < 1 or > 524288)
        {
            throw new InvalidDataException("The one private Scheduler input must remain bounded.");
        }
        var input = JsonSerializer.Deserialize<SchedulerProcessInput>(await File.ReadAllBytesAsync(descriptor), Json)
            ?? throw new InvalidDataException("Missing Scheduler input.");
        if (input.Version != 1 || input.Mode is not ("hold" or "handoff" or "commit-hold" or "checkpoint" or "continuation" or "continuation-cap" or "unsupported" or "recover" or "normal")
            || !Uri.TryCreate(input.ManagementUrl, UriKind.Absolute, out Uri? managementUri) || managementUri.Scheme != "https"
            || !managementUri.IsLoopback || !ManagementWire.IsUuid(input.RegistrationId) || input.CoordinationAuthority == Guid.Empty
            || new[] { input.DataSchema, input.OperationsSchema, input.OutboxSchema }.Any(schema => schema.Length > 63
                || !schema.StartsWith("rm07_", StringComparison.Ordinal) || schema.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
        {
            throw new InvalidDataException("Use the exact parent-owned native Scheduler scenario.");
        }
        foreach (string path in new[] { input.MarkerPath, input.ResultPath, input.StopPath, input.ReleasePath,
            input.CleanupReleasePath, input.CheckpointPath })
        {
            OwnedPath(directory, path);
        }
        ManagementSchedulerRunCapsule capsule = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(
            ManagementSchedulerWire.EncodeResponse(input.Capsule))!;
        LocalApplicationIdentity local = LocalApplicationIdentity.Capture();
        if (capsule.ExecutionIdentity.Application != local.Application || capsule.ExecutionIdentity.Environment != local.Environment
            || capsule.ExecutionIdentity.Subject != input.Subject || capsule.ExecutionIdentity.Issuer != input.Issuer)
        {
            throw new InvalidDataException("The private descriptor cannot replace this process's genuine workload identity.");
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        string bearer = (await ReadSchedulerText(directory, "scheduler-token.txt")).Trim();
        using RSA publicKey = RSA.Create();
        publicKey.ImportFromPem(await ReadSchedulerText(directory, "scheduler-signing-public.pem"));
        using X509Certificate2 trustedRoot = X509Certificate2.CreateFromPem(await ReadSchedulerText(directory, "scheduler-ca.pem"));
        var connectionOptions = new NpgsqlConnectionStringBuilder((await ReadSchedulerText(directory, "scheduler-postgres.txt")).Trim());
        if (connectionOptions.Host is not ("127.0.0.1" or "localhost" or "::1") || connectionOptions.Enlist || !connectionOptions.Pooling
            || connectionOptions.MaxPoolSize is < 1 or > 6)
        {
            throw new InvalidDataException("Use the parent-owned isolated PostgreSQL service.");
        }
        await using NpgsqlDataSource data = NpgsqlDataSource.Create(connectionOptions.ConnectionString);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Services.AddCisAdoNetDatabase("management", _ => data, new()
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
        builder.Services.AddSingleton<IOperationJournal>(new PostgreSqlOperationJournal(new()
        {
            Schema = input.OperationsSchema
        }));
        builder.Services.AddCisOperations();
        OperationDefinition<SchedulerDebit, SchedulerReceipt> operation = SchedulerOperation();
        builder.Services.AddCisOperation(operation);
        builder.Services.AddAuthentication().AddJwtBearer(SchedulerProfile, options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new()
            {
                ValidIssuer = input.Issuer,
                ValidAudience = input.Audience,
                IssuerSigningKey = new RsaSecurityKey(publicKey),
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
            };
        });
        var security = new SecurityOptions();
        var subject = new SecuritySubject(input.Issuer, input.Subject);
        security.Profiles.Add(new(SchedulerProfile, SecurityProfileKind.Native, SecurityProfileRoles.Inbound,
            authenticationScheme: SchedulerProfile, identityMappings: [new(subject, local.Application, local.Environment)]));
        CoordinationKey duty = new(local.Environment, capsule.Job.ExecutionScope, capsule.Job.DefinitionId, capsule.ResourceId);
        bool continuousHandoff = input.Mode is "hold" or "handoff";
        CoordinationKey[] duties = continuousHandoff ? [duty, SchedulerContinuousKey(capsule)] : [duty];
        foreach (string capability in new[] { "scheduler.process.execute", "scheduler.process.acquire", "debit.submit", "debit.read" })
        {
            security.Capabilities.Add(capability);
            bool business = capability.StartsWith("debit.", StringComparison.Ordinal);
            foreach (string resource in business ? new[] { "account-alpha" } : duties.Select(key => key.GetResourceIdentifier()))
            {
                security.Grants.Add(new(SchedulerProfile, capability, local.Application, local.Environment, subject: subject,
                    resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: business ? "account" : "coordination-duty",
                    resourceIdentifier: resource));
            }
        }
        builder.Services.AddCisSecurity(security);
        builder.Services.AddCisSecurityProjection(SchedulerProfile, _ => new SchedulerProjection());
        var schedulerOptions = new ManagementSchedulerClientOptions("scheduler-process") { BaseUrl = input.ManagementUrl };
        var rest = new RestClientOptions(schedulerOptions.RestClientName) { LogCalls = false }.ConfigureCisManagementSchedulerRestClient(schedulerOptions);
        RestHttpTransport? transport = null;
        builder.Services.AddCisSecurityBoundRestClient(rest, new RestSecurityBinding(schedulerOptions.RestClientName, subject, "scheduler-process-policy",
            RestSecurityCredentialKind.RequestAuthentication, [managementUri.GetLeftPart(UriPartial.Authority)]), _ => (authentication, token) =>
        {
            token.ThrowIfCancellationRequested();
            authentication.Headers.Set("Authorization", "Bearer " + bearer);
            return Task.CompletedTask;
        }, (root, selected) => transport = RestHttpTransport.CreateSecurityBound(selected,
            root.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), serverTrust: new([trustedRoot], X509RevocationMode.NoCheck)));
        builder.Services.AddCisManagementSchedulerClient(schedulerOptions);
        var probe = new SchedulerProcessProbe(input, data);
        builder.Services.AddSingleton(probe);
        builder.Services.AddScoped<SchedulerProcessHandler>();
        builder.Services.AddScoped<SchedulerProcessScopeMarker>();
        builder.Services.AddScoped<SchedulerContinuousHandler>();
        builder.Services.AddScoped<SchedulerContinuousScopeMarker>();
        builder.Services.AddSingleton<ICoordinationTargetResolver>(new SchedulerProcessTarget(duties));
        builder.Services.AddCisStartup();
        IHost host = builder.Build();
        ILocalTransactionFactory transactions = host.Services.GetRequiredService<ILocalTransactionFactory>();
        // Public-only staging composition on the exact same original transaction factory.
        // No publisher/transport is resolved or started in this process: its committed
        // outbox is deliberately recovered by the surviving owner after forced death.
        var staging = new ServiceCollection();
        staging.AddSingleton(transactions);
        staging.AddSingleton<IMessagingStore>(new PostgreSqlMessagingStore(new()
        {
            Schema = input.OutboxSchema
        }));
        staging.ConfigureCisMessaging(new MessagingOptions());
        staging.AddCisMessageRoute(new MessageRouteDefinition<ManagementSchedulerOutcomeIntent>("events", MessageKind.Event,
            new ManagementSchedulerOutcomeIntentCodec()));
        staging.AddCisMessageStore(new("Messaging", "management"));
        staging.AddCisMessaging();
        await using ServiceProvider stagedOwner = staging.BuildServiceProvider();
        probe.Outbox = stagedOwner.GetRequiredService<IMessageOutbox>();
        var authority = new PostgreSqlCoordinationProvider(transactions, "management", new()
        {
            AuthorityId = input.CoordinationAuthority,
            Schema = input.DataSchema
        });
        await using var ownership = new CoordinationRuntime(authority, new()
        {
            LeaseDuration = TimeSpan.FromSeconds(5),
            RenewalInterval = TimeSpan.FromMilliseconds(100),
            RequestTimeout = TimeSpan.FromSeconds(1),
            SafetyMargin = TimeSpan.FromSeconds(1),
            AcquisitionRecoveryTimeout = TimeSpan.FromSeconds(1),
            RecoveryObservationDelay = TimeSpan.FromMilliseconds(20),
            RenewalRetryDelay = TimeSpan.FromMilliseconds(50)
        });
        // One provider owns the actual scope services; no detached CallerContext is accepted.
        probe.Authority = authority;
        probe.Ownership = ownership;
        probe.Transactions = transactions;
        probe.Client = host.Services.GetRequiredService<IManagementSchedulerWorkerClient>();
        IManagementSchedulerWorkerClient reports = input.Mode is "checkpoint" or "commit-hold" or "continuation-cap"
            ? new SchedulerLoseEnteredReport(probe.Client) : probe.Client;
        var source = new ManagementSchedulerJobRunSource(reports, input.RegistrationId,
            SchedulerArtifact == "A" ? "1.0.0" : "2.0.0");
        var current = input.Mode == "unsupported" ? new MessageContract("native.worker.execution", 2) : capsule.ExecutionContract;
        var semantics = new JobExecutionContract(current, [current], [current],
            checkpointContract: input.Mode == "unsupported" ? new("scheduler.checkpoint", 2) : capsule.CheckpointContract,
            operationName: operation.Name)
        {
            OriginalResultContract = new("debit-receipt", 1)
        };
        JobHandlerBinding binding = JobHandlerBinding.Scheduled<SchedulerJobInput, SchedulerProcessHandler>(
            new(capsule.Job.ExecutionScope, capsule.Job.DefinitionId, "Process Scheduler worker", "process",
                [JobExecutionMode.Scheduled], ["scheduler.process.execute"]), new SchedulerJobCodec())
            .WithExecutionContract(semantics).WithCapturedSettings<SchedulerSettings>("1");
        var scopes = new SchedulerProcessScopes(host.Services, bearer, probe);
        await ownership.StartAsync(deadline.Token);
        await host.StartAsync(deadline.Token);
        try
        {
            using var http = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, certificate, chain, errors) =>
                {
                    // Use the same explicit test root as the actual native Scheduler client.
                    if (certificate is null)
                    {
                        return false;
                    }
                    using var validation = new X509Chain();
                    validation.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    validation.ChainPolicy.CustomTrustStore.Add(trustedRoot);
                    validation.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    return (errors & (System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch
                        | System.Net.Security.SslPolicyErrors.RemoteCertificateNotAvailable)) == 0 && validation.Build(certificate);
                }
            });
            http.DefaultRequestHeaders.Authorization = new("Bearer", bearer);
            using var register = new ByteArrayContent(ManagementWire.EncodeRequest(new ManagementRegistrationRequest(1,
                "scheduler-artifact-" + SchedulerArtifact + ":" + local.InstanceId, DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"),
                SchedulerArtifact == "A" ? "1.0.0" : "2.0.0")));
            register.Headers.ContentType = new("application/json");
            using HttpResponseMessage registration = await http.PutAsync(input.ManagementUrl.TrimEnd('/') + "/management/v1/registrations/" + input.RegistrationId,
                register, deadline.Token);
            registration.EnsureSuccessStatusCode();
            JobWorkerBuildIdentity build = JobWorkerBuildIdentity.Capture(SchedulerArtifact == "A" ? "1.0.0" : "2.0.0", typeof(SchedulerProcessHandler));
            if (input.Mode == "recover")
            {
                await using IJobExecutionScope scope = await scopes.CreateAsync(new(capsule.Job.ExecutionScope, capsule.Job.DefinitionId,
                    capsule.ResourceId, JobExecutionMode.Scheduled), deadline.Token);
                OperationLookup<SchedulerReceipt> found = await scope.Services.GetRequiredService<IDurableOperationService>()
                    .GetResultAsync<SchedulerReceipt>(new(capsule.OriginalOperation.OperationName, capsule.OriginalOperation.RequestedScope,
                        capsule.OriginalOperation.Key), deadline.Token);
                if (found.Disposition != OperationLookupDisposition.Found)
                {
                    throw new InvalidOperationException("The original business result is not established.");
                }
                var resolver = host.Services.GetRequiredService<IManagementSchedulerReconciliationClient>();
                var reconciliation = await resolver.ReconcileRunAsync(capsule.ApplicationId, capsule.RunId,
                    new(1, Guid.NewGuid().ToString("D"), input.RegistrationId, capsule.ExecutionContract,
                        new(build.ApplicationVersion, build.BuildId, build.HandlerId), capsule.OriginalOperation,
                        found.Decision!.Value!.Identifier.ToString("D"), capsule.OriginalResultContract!,
                        DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"), "succeeded"), cancellationToken: deadline.Token);
                if (!reconciliation.Exchange.Success || reconciliation.Exchange.Value?.Disposition is not ("settled" or "unchanged"))
                {
                    throw new InvalidOperationException("Native original-result reconciliation was not secured.");
                }
                await SchedulerProcessResultAsync(input, build, "Recovered", null, found.Decision.Value.Identifier.ToString("D"), null, "Committed", true);
                return;
            }
            if (!binding.SupportsCapturedExecution(new("admission.input", 1), capsule.ExecutionContract,
                capsule.JobSettings.Selection.SchemaVersion, capsule.OriginalResultContract,
                input.Mode is "continuation" or "unsupported" ? JobAttemptRole.Continuation : JobAttemptRole.Execution,
                input.Mode is "continuation" or "unsupported" ? capsule.CheckpointContract : null))
            {
                await SchedulerProcessResultAsync(input, build, "Unsupported", null, null, null, null, true);
                return;
            }
            ManagementSchedulerCheckpointReference? checkpoint = input.Mode == "continuation"
                ? JsonSerializer.Deserialize<ManagementSchedulerCheckpointReference>(await File.ReadAllBytesAsync(input.CheckpointPath), Json) : null;
            if (checkpoint is not null)
            {
                await using IJobExecutionScope lookupScope = await scopes.CreateAsync(new(capsule.Job.ExecutionScope, capsule.Job.DefinitionId,
                    capsule.ResourceId, JobExecutionMode.Scheduled), deadline.Token);
                OperationLookup<SchedulerReceipt> lookup = await lookupScope.Services.GetRequiredService<IDurableOperationService>()
                    .GetResultAsync<SchedulerReceipt>(new(capsule.OriginalOperation.OperationName, capsule.OriginalOperation.RequestedScope,
                        capsule.OriginalOperation.Key), deadline.Token);
                if (lookup.Disposition != OperationLookupDisposition.NotFound)
                {
                    throw new InvalidOperationException("The checkpoint consumer must resolve an established or uncertain original before continuation.");
                }
                // NotFound alone grants nothing. This named consumer's committed prefix-1
                // boundary and exact contract are additionally checked under the new native
                // ownership guard before any continuation effect below.
            }
            var bindings = new List<JobHandlerBinding> { binding };
            var settings = new List<JobSettings>
            {
                new(capsule.Job.ExecutionScope, capsule.Job.DefinitionId, new(JobExecutionMode.Scheduled), enabled: true)
            };
            if (continuousHandoff)
            {
                bindings.Add(SchedulerContinuousBinding(capsule));
                settings.Add(new(capsule.Job.ExecutionScope, SchedulerContinuousId(capsule),
                    new(JobExecutionMode.Continuous, idleDelay: TimeSpan.FromSeconds(30), acquisitionRetryDelay: TimeSpan.FromMilliseconds(100)), enabled: true));
                // This is an explicit local test policy. It does not stand in for RM07
                // bootstrap, which has its independent native WORK-162 qualification.
                probe.ManagedGate = new ManualManagedWorkAdmission();
                probe.ManagedGate.Set(new(ManagedWorkAdmissionState.Ready, true, 1));
            }
            await using var jobs = new JobRuntime(new JobCatalog([new(capsule.Job.ExecutionScope, "process", "Process")], bindings), scopes,
                new(1, true, jobs: settings, limits: continuousHandoff ? new JobRuntimeLimits(maximumInvocations: 2) : null),
                source, null, null, probe.ManagedGate);
            await jobs.StartAsync(deadline.Token);
            ContinuousJobRunner? continuous = null;
            if (continuousHandoff)
            {
                continuous = new(jobs);
                if (await continuous.StartAsync(capsule.Job.ExecutionScope, SchedulerContinuousId(capsule), capsule.ResourceId, deadline.Token)
                    != ContinuousJobStartOutcome.Started)
                {
                    throw new InvalidOperationException("The actual continuous duty did not start its bounded lifetime.");
                }
                await WaitSchedulerContinuousAsync(jobs, probe, input.Mode == "hold" ? JobLocalState.Idle : JobLocalState.Standby, deadline.Token);
            }
            if (input.Mode == "continuation-cap")
            {
                await ExerciseSchedulerContinuationCeilingAsync(input, source, jobs, probe, build, deadline.Token);
                return;
            }
            AdmittedJobRun admitted = checkpoint is null ? source.CreateRun(capsule, capsule.Job) : source.CreateContinuation(capsule, capsule.Job, checkpoint);
            probe.Entry = source.GetAttempt(admitted);
            Task<ScheduledJobResult> running = input.Mode is "continuation" or "checkpoint"
                ? DispatchAfterActualSchedulerLeaseReleaseAsync(jobs, admitted, probe.Entry, deadline.Token)
                : new ScheduledJobDispatcher(jobs).DispatchAsync(admitted, deadline.Token);
            if (input.Mode == "handoff")
            {
                ScheduledJobResult standby = await running;
                if (standby.Outcome != ScheduledJobOutcome.Busy || probe.Entry.AdmissionCommand is not null)
                {
                    throw new InvalidOperationException("B must observe the real finite owner before any native attempt is created.");
                }
                JobRuntimeSnapshot observedStandby = probe.ContinuousStandby
                    ?? throw new InvalidOperationException("B requires its actual observed native standby owner.");
                CoordinationOwnerObservation observedOwner = observedStandby.ObservedOwner
                    ?? throw new InvalidOperationException("B's standby must come from the real native owner observation.");
                await MarkerAsync(input.MarkerPath, new
                {
                    Phase = "handoff-standby",
                    State = observedStandby.State.ToString(),
                    OwnerInstanceId = observedOwner.InstanceId,
                    OwnerGeneration = observedOwner.Generation,
                    ProcessId = System.Environment.ProcessId,
                    InstanceId = local.InstanceId,
                    FiniteOutcome = standby.Outcome.ToString()
                });
                await WaitSchedulerContinuousAsync(jobs, probe, JobLocalState.Idle, deadline.Token);
                probe.ContinuousStateAtControlClose = SchedulerContinuousSnapshot(jobs, capsule).State.ToString();
                probe.ManagedGate!.Set(new(ManagedWorkAdmissionState.ContinuingOnly, false, 2));
                await continuous!.StopAsync(capsule.Job.ExecutionScope, SchedulerContinuousId(capsule), capsule.ResourceId, deadline.Token);
                await SchedulerProcessResultAsync(input, build, standby.Outcome.ToString(), null, null, null, null, !probe.Entry.HasUnconfirmedReports,
                    continuous: CaptureSchedulerContinuous(probe));
                return;
            }
            if (input.Mode is "hold" or "commit-hold")
            {
                await WaitSchedulerFile(input.StopPath, running, deadline.Token);
                if (input.Mode == "hold")
                {
                    JobRuntimeSnapshot idle = SchedulerContinuousSnapshot(jobs, capsule);
                    if (idle.State != JobLocalState.Idle || probe.ContinuousCalls != 1 || jobs.CaptureStatus().ActiveContinuousInvocations != 0)
                    {
                        throw new InvalidOperationException("A must close admission between its actual finite continuous iterations.");
                    }
                    probe.ContinuousStateAtControlClose = idle.State.ToString();
                    probe.ManagedGate!.Set(new(ManagedWorkAdmissionState.ContinuingOnly, false, 2));
                    ScheduledJobResult denied = await new ScheduledJobDispatcher(jobs).DispatchAsync(source.CreateRun(capsule, capsule.Job), deadline.Token);
                    probe.AdmissionAfterControlClose = denied.Outcome.ToString();
                    if (denied.Outcome != ScheduledJobOutcome.Deferred)
                    {
                        throw new InvalidOperationException("A's closed local policy must refuse a fresh finite admission.");
                    }
                }
                Task drain = jobs.DisposeAsync().AsTask();
                await MarkerAsync(input.MarkerPath, new
                {
                    Phase = "draining",
                    ProcessId = System.Environment.ProcessId,
                    InstanceId = local.InstanceId
                });
                await drain;
            }
            ScheduledJobResult result = await running;
            await SchedulerProcessResultAsync(input, build, result.Outcome.ToString(), probe.Entry.AdmissionCommand is null ? null : probe.Entry.AttemptId, null,
                probe.Generation, result.Completion?.Outcome.ToString(), !probe.Entry.HasUnconfirmedReports, result.ReasonCode,
                continuous: CaptureSchedulerContinuous(probe), callbackFailure: probe.CallbackFailure);
        }
        finally
        {
            // The started renewal owner must drain while its original native
            // transaction/security dependencies and transport are still available.
            try
            {
                await ownership.DisposeAsync();
            }
            finally
            {
                try
                {
                    await host.StopAsync(CancellationToken.None);
                }
                finally
                {
                    try
                    {
                        await ((IAsyncDisposable)host).DisposeAsync();
                    }
                    finally
                    {
                        if (transport is not null)
                        {
                            await transport.DisposeAsync();
                        }
                    }
                }
            }
        }
    }

    private static async Task<ScheduledJobResult> DispatchAfterActualSchedulerLeaseReleaseAsync(JobRuntime jobs,
        AdmittedJobRun admitted, ManagementSchedulerJobAttemptEntry entry, CancellationToken token)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            ScheduledJobResult result = await new ScheduledJobDispatcher(jobs).DispatchAsync(admitted, waiting.Token);
            if (result.Outcome != ScheduledJobOutcome.Busy || entry.AdmissionCommand is not null)
            {
                return result;
            }
            // Real successful RM05 acquisition, never elapsed time or process death,
            // grants entry. Busy here has not created any central attempt or callback.
            await Task.Delay(100, waiting.Token);
        }
    }

    private static async Task ExerciseSchedulerContinuationCeilingAsync(SchedulerProcessInput input,
        ManagementSchedulerJobRunSource source, JobRuntime jobs, SchedulerProcessProbe probe,
        JobWorkerBuildIdentity build, CancellationToken token)
    {
        // These are actual guarded invocations, not fabricated central counters. The
        // explicitly requested continuation remains separate from ordinary retry policy.
        for (int invocation = 0; invocation <= 16; invocation++)
        {
            ManagementSchedulerCheckpointReference? checkpoint = invocation == 0 ? null
                : JsonSerializer.Deserialize<ManagementSchedulerCheckpointReference>(await File.ReadAllBytesAsync(input.CheckpointPath, token), Json);
            AdmittedJobRun admitted = checkpoint is null ? source.CreateRun(input.Capsule, input.Capsule.Job)
                : source.CreateContinuation(input.Capsule, input.Capsule.Job, checkpoint);
            probe.Entry = source.GetAttempt(admitted);
            ScheduledJobResult result = await new ScheduledJobDispatcher(jobs).DispatchAsync(admitted, token);
            if (invocation == 16)
            {
                if (result.Outcome != ScheduledJobOutcome.Deferred || result.ReasonCode != "management.scheduler.capacity_exceeded")
                {
                    throw new InvalidOperationException("The seventeenth actual continuation was not refused before callback entry.");
                }
                await SchedulerProcessResultAsync(input, build, result.Outcome.ToString(), null, null,
                    probe.Generation, null, !probe.Entry.HasUnconfirmedReports, result.ReasonCode, probe.Entry.AdmissionCommand);
                return;
            }
            ManagementSchedulerAttemptReport? actualCleanup = probe.Entry.SettlementReport;
            if (result.Outcome != ScheduledJobOutcome.Indeterminate || actualCleanup?.CallbackSettled != true
                || actualCleanup.CleanupSucceeded != true || actualCleanup.BusinessCompletion != "unknown"
                || actualCleanup.CallbackEntered != true || !probe.Entry.HasUnconfirmedReports)
            {
                throw new InvalidOperationException("Each preceding invocation must commit its guarded checkpoint and settle its actual callback.");
            }
            // The real Jobs callback and its scope have finished. Publish that exact
            // physical settlement through the genuine native client, retaining legacy
            // omission of entry knowledge rather than converting unknown into false.
            ManagementSchedulerAttemptReport legacyCleanup = actualCleanup with
            {
                CallbackEntered = null
            };
            ManagementSchedulerCallResult<ManagementReportReceipt> observed = await probe.Client.ReportAttemptAsync(input.Capsule.ApplicationId,
                input.Capsule.RunId, probe.Entry.AttemptId, legacyCleanup, cancellationToken: token);
            if (!observed.Exchange.Success || observed.Exchange.Value is not
                {
                    Disposition: "accepted", SubmittedSequence: "4",
                    AcceptedSequence: "4", Stream: "scheduler-attempt"
                } receipt || receipt.RegistrationId != probe.Entry.RegistrationId)
            {
                throw new InvalidOperationException("The actual original cleanup remains unconfirmed; no next continuation is permitted.");
            }
        }
    }

    private static Task<byte[]> ReadSchedulerFile(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        OwnedPath(directory, path);
        return ReadBoundedAsync(path);
    }
    private static async Task<string> ReadSchedulerText(string directory, string name) => Encoding.UTF8.GetString(await ReadSchedulerFile(directory, name));
    private static async Task WaitSchedulerFile(string path, Task? operation, CancellationToken token)
    {
        while (!File.Exists(path))
        {
            if (operation?.IsCompleted == true)
            {
                await operation;
                throw new InvalidOperationException("The child ended before its owned signal.");
            }
            await Task.Delay(20, token);
        }
    }
    private static async Task SchedulerProcessResultAsync(SchedulerProcessInput input, JobWorkerBuildIdentity build, string outcome,
        string? attempt, string? original, string? generation, string? completion, bool settled, string? reason = null,
        ManagementSchedulerAttemptCommand? refusedAdmission = null, SchedulerContinuousProcessResult? continuous = null,
        string? callbackFailure = null)
        => await MarkerAsync(input.ResultPath, new SchedulerProcessResult(System.Environment.ProcessId, LocalApplicationIdentity.Capture().InstanceId,
            SchedulerArtifact, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(typeof(Program).Assembly.Location))),
            build.BuildId, build.HandlerId, input.RegistrationId, outcome, attempt, original, generation, completion, settled, reason, refusedAdmission, continuous, callbackFailure));

    private sealed partial class SchedulerProcessProbe(SchedulerProcessInput input, NpgsqlDataSource data)
    {
        internal SchedulerProcessInput Input = input;
        internal NpgsqlDataSource Data = data;
        internal PostgreSqlCoordinationProvider Authority = null!;
        internal CoordinationRuntime Ownership = null!;
        internal ILocalTransactionFactory Transactions = null!;
        internal IManagementSchedulerWorkerClient Client = null!;
        internal IMessageOutbox Outbox = null!;
        internal ManagementSchedulerJobAttemptEntry Entry = null!;
        internal string? Generation;
        internal string? CallbackFailure;
    }

    private sealed class SchedulerLoseEnteredReport(IManagementSchedulerWorkerClient actual) : IManagementSchedulerWorkerClient
    {
        public Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>> GetReadyRunsAsync(string registrationId,
            ManagementPageRequest? page = null, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => actual.GetReadyRunsAsync(registrationId, page, options, cancellationToken);

        public Task<ManagementSchedulerCallResult<ManagementSchedulerRunCapsule>> GetRunCapsuleAsync(string registrationId,
            string runId, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => actual.GetRunCapsuleAsync(registrationId, runId, options, cancellationToken);

        public Task<ManagementSchedulerCallResult<ManagementSchedulerAttemptAdmission>> AdmitAttemptAsync(string applicationId,
            string runId, ManagementSchedulerAttemptCommand command, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => actual.AdmitAttemptAsync(applicationId, runId, command, options, cancellationToken);

        public Task<ManagementSchedulerCallResult<ManagementReportReceipt>> ReportAttemptAsync(string applicationId,
            string runId, string attemptId, ManagementSchedulerAttemptReport report, ManagementCallOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (report.Phase == "entered")
            {
                throw new IOException("Controlled loss before native entry dispatch; the actual entry remains in committed outgoing intent.");
            }
            return actual.ReportAttemptAsync(applicationId, runId, attemptId, report, options, cancellationToken);
        }
    }
    private sealed class SchedulerSettings : ConfigurationObject
    {
        public SchedulerSettings()
        {
        }

        public string Greeting { get; set; } = "";
        public bool Enabled
        {
            get; set;
        }
    }
    private sealed record SchedulerJobInput(string Value);
    private sealed class SchedulerJobCodec : IMessageCodec<SchedulerJobInput>
    {
        public MessageContract Contract => new("admission.input", 1);
        public byte[] Encode(SchedulerJobInput value) => JsonSerializer.SerializeToUtf8Bytes(value);
        public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out SchedulerJobInput? value)
        {
            value = contract == Contract ? JsonSerializer.Deserialize<SchedulerJobInput>(json.Span) : null;
            return value is not null;
        }
    }
    private sealed record SchedulerDebit(string Account, int Amount, bool Accepted);
    private sealed record SchedulerReceipt(Guid Identifier, int Amount);
    private static OperationDefinition<SchedulerDebit, SchedulerReceipt> SchedulerOperation() => new("NativeWorkerDebit", "management",
        new("debit-input", 1), new SchedulerNormalizer(), new SchedulerResultCodec(), _ => new SchedulerOperationScope(),
        new()
        {
            ExecuteCapabilities = ["debit.submit", "debit.read"],
            LookupCapabilities = ["debit.read"]
        });
    private sealed class SchedulerNormalizer : IOperationRequestNormalizer<SchedulerDebit>
    {
        public NormalizedOperationInput<SchedulerDebit> Normalize(SchedulerDebit input, OperationScope scope)
            => new(new(scope.ResourceIdentifier, input.Amount, true), [new(new("debit-input", 1), OperationCanonicalValue.Sequence(
                [OperationCanonicalValue.Text(scope.Scope), OperationCanonicalValue.Text(scope.ResourceIdentifier),
                    OperationCanonicalValue.Integer(input.Amount), OperationCanonicalValue.Boolean(true)]))]);
    }
    private sealed class SchedulerResultCodec : IOperationResultCodec<SchedulerReceipt>
    {
        public OperationContract CurrentContract => new("debit-receipt", 1);
        public IReadOnlyList<OperationContract> ReadableContracts => [CurrentContract];
        public byte[] Encode(SchedulerReceipt? value)
        {
            ArgumentNullException.ThrowIfNull(value);
            byte[] bytes = new byte[20];
            value.Identifier.TryWriteBytes(bytes);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), value.Amount);
            return bytes;
        }
        public bool TryDecode(OperationContract contract, ReadOnlyMemory<byte> json, out SchedulerReceipt? value)
        {
            value = contract == CurrentContract && json.Length == 20
                ? new(new Guid(json.Span[..16]), BinaryPrimitives.ReadInt32BigEndian(json.Span[16..])) : null;
            return value is not null;
        }
    }
    private sealed class SchedulerOperationScope : IOperationScopeResolver
    {
        public ValueTask<OperationScope> ResolveAsync(string operationName, string requestedScope, CallerContext? caller, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(requestedScope == "alpha" ? new OperationScope("tenant-alpha", "account", "account-alpha") : throw new ArgumentException("Unrelated business scope."));
    }
    private sealed class SchedulerProcessTarget(IReadOnlyList<CoordinationKey> keys) : ICoordinationTargetResolver
    {
        public ValueTask<CoordinationTarget?> ResolveAsync(CoordinationRequest request, LocalApplicationIdentity application, CancellationToken cancellationToken = default)
        {
            CoordinationKey? key = keys.SingleOrDefault(item => request.ExecutionScope == item.ExecutionScope
                && request.DutyId == item.DutyId && request.ResourceId == item.ResourceId);
            return ValueTask.FromResult(key is not null ? CoordinationTarget.ForDuty(key, application.Application, ["scheduler.process.acquire"]) : null);
        }
    }
    private sealed class SchedulerProjection : ISecurityIdentityProjector
    {
        public ValueTask<SecurityProjectionResult> ProjectAsync(HttpContext context, AuthenticateResult authentication, CancellationToken cancellationToken = default)
        {
            var principal = authentication.Principal!;
            string Claim(string name) => principal.FindAll(name).Select(value => value.Value).Single();
            return ValueTask.FromResult(SecurityProjectionResult.Authenticated(new(new(Claim("iss"), Claim("sub")), SecurityActorKind.Application,
                new(DateTimeOffset.UtcNow, DateTimeOffset.FromUnixTimeSeconds(long.Parse(Claim("exp"), CultureInfo.InvariantCulture))), "jwt")));
        }
    }
    private sealed class SchedulerProcessScopes(IServiceProvider root, string bearer, SchedulerProcessProbe probe) : IJobExecutionScopeFactory
    {
        public async ValueTask<IJobExecutionScope> CreateAsync(JobScopeRequest request, CancellationToken cancellationToken = default)
        {
            await using AsyncServiceScope native = root.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = native.ServiceProvider };
            http.Request.Headers.Authorization = "Bearer " + bearer;
            AuthenticateResult authentication = await native.ServiceProvider.GetRequiredService<IAuthenticationService>().AuthenticateAsync(http, SchedulerProfile);
            if (!authentication.Succeeded)
            {
                throw new InvalidOperationException("Actual process JWT authentication failed.", authentication.Failure);
            }
            SecurityHostContextScope scope = await SecurityHostContextScope.CreateAsync(root, SchedulerProfile, authentication, cancellationToken);
            return new SchedulerProcessScope(scope, probe);
        }
    }
    private sealed class SchedulerProcessScope(SecurityHostContextScope scope, SchedulerProcessProbe probe) : IJobExecutionScope
    {
        public IServiceProvider Services => new SchedulerProcessServices(scope.Services, probe);
        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
    private sealed class SchedulerProcessServices(IServiceProvider root, SchedulerProcessProbe probe) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(ICoordinationGuard) ? probe.Authority
            : type == typeof(ICoordinationService) ? new CoordinationService(probe.Ownership, root.GetRequiredService<ICoordinationTargetResolver>(),
                root.GetRequiredService<ICapabilityAuthorizer>(), LocalApplicationIdentity.Capture()) : root.GetService(type);
    }
    private sealed class SchedulerProcessScopeMarker(SchedulerProcessProbe probe) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (probe.Input.Mode == "hold" && probe.Entry.EnteredReport is not null)
            {
                await ObserveSchedulerFiniteRenewalAsync(probe);
                await MarkerAsync(probe.Input.MarkerPath, new
                {
                    Phase = "cleanup-held"
                });
                await WaitSchedulerFile(probe.Input.CleanupReleasePath, null, CancellationToken.None);
            }
        }
    }
    private sealed class SchedulerProcessHandler(SchedulerProcessProbe probe, SchedulerProcessScopeMarker marker,
        IDurableOperationService operations) : IScheduledJobHandler<SchedulerJobInput>
    {
        public async Task<ScheduledJobResult> ExecuteAsync(JobExecutionContext context, SchedulerJobInput value, CancellationToken cancellationToken = default)
        {
            try
            {
                return await ExecuteCoreAsync(context, value, cancellationToken);
            }
            catch (Exception error)
            {
                var failures = new List<string>(4);
                for (Exception? current = error; current is not null && failures.Count < 4; current = current.InnerException)
                {
                    string methods = string.Join(",", new System.Diagnostics.StackTrace(current, false).GetFrames()
                        .Select(frame => frame.GetMethod()).Where(method => method?.DeclaringType?.Namespace is { } name
                            && (name == "CIS.Tests.MessagingCrashFixture" || name == "CIS.Operations"
                                || name == "CIS.Transactions" || name == "CIS.Coordination" || name == "CIS.Management"))
                        .Take(4).Select(method => method?.DeclaringType?.Name + "." + method?.Name));
                    failures.Add(current.GetType().Name + ":" + (current is PostgresException postgres ? postgres.SqlState : "none") + ":" + methods);
                }
                string diagnostic = string.Join(";", failures);
                probe.CallbackFailure = diagnostic.Length > 1024 ? diagnostic[..1024] : diagnostic;
                throw;
            }
        }

        private async Task<ScheduledJobResult> ExecuteCoreAsync(JobExecutionContext context, SchedulerJobInput value, CancellationToken cancellationToken)
        {
            _ = marker;
            probe.FiniteLease = context.Lease;
            probe.Generation = context.Lease.Grant.Generation.ToString(CultureInfo.InvariantCulture);
            await MarkerAsync(probe.Input.MarkerPath, new
            {
                Phase = "entered",
                probe.Entry.AttemptId,
                Generation = probe.Generation,
                InstanceId = LocalApplicationIdentity.Capture().InstanceId,
                ProcessId = System.Environment.ProcessId
            });
            if (probe.Input.Mode == "hold")
            {
                await WaitSchedulerFile(probe.Input.ReleasePath, null, CancellationToken.None);
            }
            if (probe.Input.Mode is "checkpoint" or "continuation-cap")
            {
                await using ILocalTransaction checkpoint = await probe.Transactions.BeginAsync("management");
                (await probe.Authority.ValidateAsync(checkpoint.Context, context.Lease.Grant)).ThrowIfRejected();
                if (probe.Entry.Role == JobAttemptRole.Continuation)
                {
                    await ValidateSchedulerCheckpointAsync(checkpoint.Context, probe, cancellationToken);
                }
                byte[] boundary = Encoding.UTF8.GetBytes("prefix-1:" + context.AdmittedRun!.OccurrenceId);
                string digest = Convert.ToHexStringLower(SHA256.HashData(boundary));
                await checkpoint.Context.UseAdoNetAsync(async (connection, transaction, token) =>
                {
                    await using var write = connection.CreateCommand();
                    write.Transaction = transaction;
                    write.CommandText = $"""
                        INSERT INTO "{probe.Input.DataSchema}".scheduler_consumer_checkpoint(run_id,attempt_id,body,digest)
                        VALUES(@run,@attempt,@body,@digest)
                        """ + (probe.Entry.Role == JobAttemptRole.Continuation
                            ? " ON CONFLICT(run_id) DO UPDATE SET attempt_id=EXCLUDED.attempt_id,body=EXCLUDED.body,digest=EXCLUDED.digest"
                            : "");
                    foreach (var pair in new (string, object)[] { ("run", Guid.Parse(probe.Input.Capsule.RunId)), ("attempt", Guid.Parse(probe.Entry.AttemptId)), ("body", boundary), ("digest", digest) })
                    {
                        var parameter = write.CreateParameter();
                        parameter.ParameterName = pair.Item1;
                        parameter.Value = pair.Item2;
                        write.Parameters.Add(parameter);
                    }
                    await write.ExecuteNonQueryAsync(token);
                });
                MessageStageResult stagedProgress = await probe.Entry.StageProgressAsync(context, checkpoint.Context, probe.Outbox,
                    "events", new("1", "2", "The guarded prefix-1 checkpoint is committed independently of final business completion"),
                    cancellationToken: cancellationToken);
                if (stagedProgress.Disposition != MessageStageDisposition.Staged)
                {
                    throw new InvalidOperationException("Original checkpoint progress responsibility was not staged.");
                }
                if ((await checkpoint.CommitAsync()).Outcome != TransactionOutcome.Committed)
                {
                    throw new InvalidOperationException("Checkpoint commit is unknown.");
                }
                await MarkerAsync(probe.Input.CheckpointPath, new ManagementSchedulerCheckpointReference(probe.Input.Capsule.RunId,
                    probe.Input.Capsule.OriginalOperation, probe.Input.Capsule.CheckpointContract!, probe.Entry.AttemptId, "prefix-1", digest));
                if (probe.Input.Mode == "checkpoint")
                {
                    await MarkerAsync(probe.Input.MarkerPath, new
                    {
                        Phase = "checkpoint-committed",
                        probe.Entry.AttemptId,
                        Generation = probe.Generation,
                        ProcessId = System.Environment.ProcessId,
                        InstanceId = LocalApplicationIdentity.Capture().InstanceId
                    });
                    await Task.Delay(Timeout.InfiniteTimeSpan);
                }
                return new(ScheduledJobOutcome.Indeterminate, "consumer.safe_checkpoint");
            }
            await using ILocalTransaction original = await probe.Transactions.BeginAsync("management");
            if (probe.Input.Mode == "continuation")
            {
                (await probe.Authority.ValidateAsync(original.Context, context.Lease.Grant)).ThrowIfRejected();
                await ValidateSchedulerCheckpointAsync(original.Context, probe, cancellationToken);
            }
            var operation = context.AdmittedRun!.Operation;
            OperationExecution<SchedulerReceipt> result = await operations.ExecuteAsync<SchedulerDebit, SchedulerReceipt>(original.Context,
                new(operation.OperationName, operation.RequestedScope, operation.Key, new(context.ResourceId, value.Value.Length, true)),
                async (transaction, debit, token) =>
                {
                    (await probe.Authority.ValidateAsync(transaction, context.Lease.Grant, token)).ThrowIfRejected();
                    await transaction.UseAdoNetAsync(async (connection, native, next) =>
                    {
                        await using var write = connection.CreateCommand();
                        write.Transaction = native;
                        write.CommandText = $"INSERT INTO \"{probe.Input.DataSchema}\".native_worker_effect(run_id,amount) VALUES(@run,@amount)";
                        foreach (var pair in new (string, object)[] { ("run", Guid.Parse(probe.Input.Capsule.RunId)), ("amount", debit.Amount) })
                        {
                            var parameter = write.CreateParameter();
                            parameter.ParameterName = pair.Item1;
                            parameter.Value = pair.Item2;
                            write.Parameters.Add(parameter);
                        }
                        await write.ExecuteNonQueryAsync(next);
                    }, token);
                    if ((await probe.Entry.StageOutcomeAsync(context, transaction, probe.Outbox, "events", "succeeded", token)).Disposition != MessageStageDisposition.Staged)
                    {
                        throw new InvalidOperationException("Original outgoing responsibility was not staged.");
                    }
                    return OperationDecision<SchedulerReceipt>.Succeed(new(Guid.Parse(probe.Entry.AttemptId), debit.Amount));
                });
            TransactionCompletion completion = await original.CommitAsync();
            if (completion.Outcome != TransactionOutcome.Committed)
            {
                return new(ScheduledJobOutcome.Indeterminate, completion: completion);
            }
            if (probe.Input.Mode == "commit-hold")
            {
                await MarkerAsync(probe.Input.MarkerPath, new
                {
                    Phase = "original-committed",
                    probe.Entry.AttemptId,
                    Generation = probe.Generation,
                    InstanceId = LocalApplicationIdentity.Capture().InstanceId,
                    ProcessId = System.Environment.ProcessId
                });
                await Task.Delay(Timeout.InfiniteTimeSpan);
            }
            return new(result.Disposition == OperationExecutionDisposition.Replayed ? ScheduledJobOutcome.PreviouslyCompleted : ScheduledJobOutcome.Completed, completion: completion);
        }
    }

    private static async Task ValidateSchedulerCheckpointAsync(ILocalTransactionContext original,
        SchedulerProcessProbe probe, CancellationToken cancellationToken)
    {
        var retained = JsonSerializer.Deserialize<ManagementSchedulerCheckpointReference>(
            await File.ReadAllBytesAsync(probe.Input.CheckpointPath, cancellationToken), Json)!;
        if (retained.Boundary != "prefix-1" || retained.RunId != probe.Input.Capsule.RunId
            || retained.Contract != probe.Input.Capsule.CheckpointContract || retained.OriginalOperation != probe.Input.Capsule.OriginalOperation)
        {
            throw new InvalidOperationException("The named consumer requires its exact compatible application checkpoint.");
        }
        await original.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = $"SELECT body,digest,attempt_id FROM \"{probe.Input.DataSchema}\".scheduler_consumer_checkpoint WHERE run_id=@run FOR UPDATE";
            var id = read.CreateParameter();
            id.ParameterName = "run";
            id.Value = Guid.Parse(retained.RunId);
            read.Parameters.Add(id);
            await using var rows = await read.ExecuteReaderAsync(token);
            if (!await rows.ReadAsync(token) || rows.GetString(1) != retained.Sha256
                || rows.GetGuid(2).ToString("D") != retained.OriginalAttemptId
                || !rows.GetFieldValue<byte[]>(0).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes("prefix-1:" + retained.RunId))
                || Convert.ToHexStringLower(SHA256.HashData(rows.GetFieldValue<byte[]>(0))) != retained.Sha256)
            {
                throw new InvalidOperationException("The consumer's actual guarded checkpoint is missing or incompatible.");
            }
        }, cancellationToken);
    }
}
