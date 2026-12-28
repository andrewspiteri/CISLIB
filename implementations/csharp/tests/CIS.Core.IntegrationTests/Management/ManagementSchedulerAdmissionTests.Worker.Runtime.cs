using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CIS.CommonTesting;
using CIS.Configuration;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Management;
using CIS.Messaging;
using CIS.Operations;
using CIS.Security;
using CIS.Security.Hosting;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    private sealed record WorkerSetup(ManagementHostFixture Fixture, CoordinationRuntime Ownership,
        IHost Clients, JobRuntime Jobs, ManagementSchedulerJobRunSource Source,
        NativeWorkerClient Client, NativeWorkerProbe Probe, ManualManagedWorkAdmission Gate, JobHandlerBinding Binding,
        IReadOnlyList<ManagementSchedulerRunCapsule> Capsules) : IAsyncDisposable
    {
        internal IJobCatalog Catalog { get; init; } = null!;
        internal JobHandlerBinding CompatibleBinding { get; init; } = null!;
        internal Guid CoordinationAuthority
        {
            get; init;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Release.TrySetResult();
            Probe.CallbackRelease.TrySetResult();
            Probe.CleanupRelease.TrySetResult();
            Probe.ContinuousRelease.TrySetResult();
            Probe.ContinuousSecondRelease.TrySetResult();
            await Jobs.DisposeAsync();
            await Ownership.DisposeAsync();
            await Clients.StopAsync();
            Clients.Dispose();
            await Fixture.DisposeAsync();
        }
    }

    private sealed partial class NativeWorkerProbe
    {
        internal ManagementHostFixture Fixture = null!;
        internal ConfigurationEntry LiveEntry = null!;
        internal IConfigurationReader LiveReader = null!;
        internal string ApplicationId = "";
        internal int Scopes;
        internal int Calls;
        internal int ContinuousCalls;
        internal readonly TaskCompletionSource ContinuousStarted = WorkerSignal();
        internal readonly TaskCompletionSource ContinuousRelease = WorkerSignal();
        internal readonly TaskCompletionSource ContinuousSecondStarted = WorkerSignal();
        internal readonly TaskCompletionSource ContinuousSecondRelease = WorkerSignal();
        internal JobExecutionContext? ContinuousContext;
        internal CallerContext? ContinuousCaller;
        internal bool HoldCallback;
        internal bool HoldCleanup;
        internal bool HoldCleanupAfterEntry;
        internal int EnteredScopeNumber;
        internal bool HandlerCreatedAfterAcquisition;
        internal readonly List<int> DisposedScopes = [];
        internal readonly TaskCompletionSource CallbackStarted = WorkerSignal();
        internal readonly TaskCompletionSource CallbackRelease = WorkerSignal();
        internal readonly TaskCompletionSource CleanupStarted = WorkerSignal();
        internal readonly TaskCompletionSource CleanupRelease = WorkerSignal();
        internal NativeWorkerSettings? Captured;
        internal NativeWorkerSettings? Live;
        internal string? LiveGreetingAtEntry;
        internal CallerContext? NativeCaller;
        internal JobExecutionContext? Context;
        internal Type? ActualHandler;
        internal Guid ConstructedHandler;
        internal Guid InvokedHandler;
    }

    private sealed class NativeWorkerSettings : ConfigurationObject
    {
        public NativeWorkerSettings()
        {
        }
        public string Greeting { get; set; } = "live default";
        public bool Enabled { get; set; } = true;
    }

    private sealed record NativeWorkerInput(string Value);

    private sealed class NativeWorkerCodec : IMessageCodec<NativeWorkerInput>
    {
        public MessageContract Contract => new("admission.input", 1);
        public byte[] Encode(NativeWorkerInput value) => JsonSerializer.SerializeToUtf8Bytes(value);
        public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out NativeWorkerInput? value)
        {
            value = contract == Contract ? JsonSerializer.Deserialize<NativeWorkerInput>(json.Span) : null;
            return value is not null;
        }
    }

    private sealed class NativeWorkerTargetResolver : ICoordinationTargetResolver
    {
        public ValueTask<CoordinationTarget?> ResolveAsync(CoordinationRequest request, LocalApplicationIdentity application,
            CancellationToken cancellationToken = default)
        {
            bool exact = request.ExecutionScope == NativeWorkerJob.ExecutionScope && request.DutyId == NativeWorkerJob.DefinitionId
                && request.ResourceId is "account-alpha" or "account-beta";
            return ValueTask.FromResult(exact ? CoordinationTarget.ForDuty(new(application.Environment,
                request.ExecutionScope, request.DutyId, request.ResourceId), application.Application, ["native.coordination.acquire"]) : null);
        }
    }

    private sealed class NativeWorkerScopes(ManagementHostFixture fixture, string subject, NativeWorkerProbe probe) : IJobExecutionScopeFactory
    {
        public async ValueTask<IJobExecutionScope> CreateAsync(JobScopeRequest request, CancellationToken cancellationToken = default)
        {
            IServiceProvider root = fixture.Services();
            AuthenticateResult authentication;
            await using (AsyncServiceScope native = root.CreateAsyncScope())
            {
                var http = new DefaultHttpContext { RequestServices = native.ServiceProvider, RequestAborted = cancellationToken };
                http.Request.Headers.Authorization = "Bearer " + fixture.Token(subject);
                authentication = await native.ServiceProvider.GetRequiredService<IAuthenticationService>()
                    .AuthenticateAsync(http, ManagementHostFixture.Profile);
                Assert.IsTrue(authentication.Succeeded, authentication.Failure?.Message);
            }
            SecurityHostContextScope scope = await SecurityHostContextScope.CreateAsync(root, ManagementHostFixture.Profile,
                authentication, cancellationToken);
            scope.Services.GetRequiredService<NativeWorkerMarker>().Number = Interlocked.Increment(ref probe.Scopes);
            return new NativeWorkerScope(scope, probe);
        }
    }

    private sealed class NativeWorkerScope(SecurityHostContextScope scope, NativeWorkerProbe probe) : IJobExecutionScope
    {
        public IServiceProvider Services => scope.Services;
        public async ValueTask DisposeAsync()
        {
            int number = scope.Services.GetRequiredService<NativeWorkerMarker>().Number;
            await scope.DisposeAsync();
            lock (probe.DisposedScopes)
            {
                probe.DisposedScopes.Add(number);
            }
        }
    }

    private sealed class NativeWorkerMarker(NativeWorkerProbe probe) : IAsyncDisposable
    {
        internal int Number;
        public async ValueTask DisposeAsync()
        {
            bool selected = probe.HoldCleanupAfterEntry ? Number == Volatile.Read(ref probe.EnteredScopeNumber) : Number == 2;
            if (selected && probe.HoldCleanup)
            {
                probe.CleanupStarted.TrySetResult();
                await probe.CleanupRelease.Task;
            }
        }
    }

    private sealed class NativeWorkerHandler : IScheduledJobHandler<NativeWorkerInput>
    {
        private readonly NativeWorkerProbe probe;
        private readonly NativeWorkerSettings live;
        private readonly ICallerContextAccessor callers;
        private readonly IDurableOperationService operations;
        private readonly ILocalTransactionFactory transactions;
        private readonly ICoordinationGuard guard;
        private readonly int scopeNumber;
        private readonly Guid identity = Guid.NewGuid();

        public NativeWorkerHandler(NativeWorkerProbe probe, NativeWorkerMarker marker, NativeWorkerSettings live,
            ICallerContextAccessor callers, IDurableOperationService operations, ILocalTransactionFactory transactions,
            ICoordinationGuard guard)
        {
            this.probe = probe;
            this.live = live;
            this.callers = callers;
            this.operations = operations;
            this.transactions = transactions;
            this.guard = guard;
            scopeNumber = marker.Number;
            probe.ConstructedHandler = identity;
            probe.HandlerCreatedAfterAcquisition = marker.Number == 2 && probe.DisposedScopes.Contains(1);
        }

        public async Task<ScheduledJobResult> ExecuteAsync(JobExecutionContext context, NativeWorkerInput input,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref probe.Calls);
            Volatile.Write(ref probe.EnteredScopeNumber, scopeNumber);
            probe.Captured = context.CapturedSettings<NativeWorkerSettings>();
            probe.Live = live;
            probe.LiveGreetingAtEntry = probe.LiveReader.Read(live, values => values.Greeting);
            probe.NativeCaller = callers.Current;
            probe.Context = context;
            probe.ActualHandler = GetType();
            probe.InvokedHandler = identity;
            probe.CallbackStarted.TrySetResult();
            if (probe.HoldCallback)
            {
                // This accepted boundary deliberately ignores cooperative cancellation until released.
                await probe.CallbackRelease.Task;
            }
            var original = context.AdmittedRun!.Operation;
            await using ILocalTransaction owner = await (probe.BusinessTransactions ?? transactions).BeginAsync("management", CancellationToken.None);
            OperationExecution<DebitReceipt> result = await operations.ExecuteAsync<DebitInput, DebitReceipt>(owner.Context,
                new(original.OperationName, original.RequestedScope, original.Key, new(context.ResourceId, input.Value.Length, true)),
                async (transaction, value, token) =>
                {
                    (await guard.ValidateAsync(transaction, context.Lease.Grant, token)).ThrowIfRejected();
                    await transaction.UseAdoNetAsync(async (connection, native, next) =>
                    {
                        await using DbCommand insert = connection.CreateCommand();
                        insert.Transaction = native;
                        insert.CommandText = $"INSERT INTO {AdmissionLimitTable(probe.Fixture, "native_worker_effect")}(run_id,amount) VALUES(@run,@amount)";
                        var run = insert.CreateParameter();
                        run.ParameterName = "run";
                        run.Value = Guid.Parse(context.AdmittedRun.OccurrenceId);
                        insert.Parameters.Add(run);
                        var amount = insert.CreateParameter();
                        amount.ParameterName = "amount";
                        amount.Value = value.Amount;
                        insert.Parameters.Add(amount);
                        await insert.ExecuteNonQueryAsync(next);
                    }, token);
                    if (probe.StageBusinessOutcome is { } stage)
                    {
                        await stage(transaction, context);
                    }
                    return OperationDecision<DebitReceipt>.Succeed(new(Guid.Parse(context.AdmittedRun.OccurrenceId), value.Amount));
                }, CancellationToken.None);
            TransactionCompletion completion = await owner.CommitAsync(CancellationToken.None);
            probe.BusinessCompletion = completion;
            return new(completion.Outcome == TransactionOutcome.Unknown ? ScheduledJobOutcome.Indeterminate
                : result.Disposition == OperationExecutionDisposition.Replayed ? ScheduledJobOutcome.PreviouslyCompleted
                : ScheduledJobOutcome.Completed, completion: completion);
        }
    }

    private sealed class NativeWorkerClient(IManagementSchedulerWorkerClient actual, bool hold)
        : IManagementSchedulerWorkerClient, IManagementSchedulerWorkerObservationClient
    {
        internal readonly TaskCompletionSource Admitted = WorkerSignal();
        internal readonly TaskCompletionSource EnteredConfirmed = WorkerSignal();
        internal readonly TaskCompletionSource Release = WorkerSignal();
        internal int Admissions;
        internal readonly System.Collections.Concurrent.ConcurrentQueue<int> ResponsibilityPageSizes = new();

        public async Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>> GetResponsibilitiesAsync(string registrationId,
            ManagementPageRequest? page = null, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
        {
            var observations = (IManagementSchedulerWorkerObservationClient)actual;
            ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>> result = await observations.GetResponsibilitiesAsync(
                registrationId, page, options, cancellationToken);
            ResponsibilityPageSizes.Enqueue(page?.PageSize ?? 100);
            return result;
        }

        public Task<ManagementSchedulerCallResult<ManagementSchedulerRun>> ReportWaitingAsync(string registrationId, string runId,
            ManagementSchedulerWaitingObservation command, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => ((IManagementSchedulerWorkerObservationClient)actual).ReportWaitingAsync(registrationId, runId, command, options, cancellationToken);

        public Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>> GetReadyRunsAsync(string registrationId,
            ManagementPageRequest? page = null, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => actual.GetReadyRunsAsync(registrationId, page, options, cancellationToken);
        public Task<ManagementSchedulerCallResult<ManagementSchedulerRunCapsule>> GetRunCapsuleAsync(string registrationId,
            string runId, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => actual.GetRunCapsuleAsync(registrationId, runId, options, cancellationToken);
        public async Task<ManagementSchedulerCallResult<ManagementSchedulerAttemptAdmission>> AdmitAttemptAsync(string applicationId,
            string runId, ManagementSchedulerAttemptCommand command, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Admissions);
            ManagementSchedulerCallResult<ManagementSchedulerAttemptAdmission> result = await actual.AdmitAttemptAsync(applicationId,
                runId, command, options, cancellationToken);
            if (hold)
            {
                Assert.AreEqual("admitted", result.Exchange.Value!.Disposition);
                Admitted.TrySetResult();
                await Release.Task;
            }
            return result;
        }
        public async Task<ManagementSchedulerCallResult<ManagementReportReceipt>> ReportAttemptAsync(string applicationId,
            string runId, string attemptId, ManagementSchedulerAttemptReport report, ManagementCallOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ManagementSchedulerCallResult<ManagementReportReceipt> result = await actual.ReportAttemptAsync(applicationId,
                runId, attemptId, report, options, cancellationToken);
            if (report.Phase == "entered" && result.Exchange.Success)
            {
                EnteredConfirmed.TrySetResult();
            }
            return result;
        }
    }

    private static TaskCompletionSource WorkerSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
