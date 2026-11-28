using System.Data.Common;
using System.Security.Cryptography;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Service;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeManagedControlOutageClosesNewWorkButJoinsEnteredCallbacksRenewalOriginalSqlAndScopeCleanupBeforeReconnect()
    {
        string role = "rm10_worker_" + Guid.NewGuid().ToString("N");
        string? cleanupConnection = null;
        WorkerSetup? setup = null;
        JobRuntime? continuousJobs = null;
        ManagementSchedulerWorker? worker = null;
        ManagementRegistration? registration = null;
        try
        {
            var admission = new ManagedWorkAdmission();
            setup = await PrepareNativeWorker(holdCallback: true, holdCleanup: true, sibling: true,
                managedAdmission: admission, unboundSource: true, selectServiceOptions: async fixture =>
                {
                    cleanupConnection = fixture.Options.ConnectionString;
                    return await NativeManagedIsolatedOptions(fixture, role);
                });
            WorkerSetup active = setup;
            await NativeManagedSql(active.Fixture, $"CREATE TABLE {AdmissionLimitTable(active.Fixture, "native_worker_continuous_effect")}(iteration integer PRIMARY KEY)");
            worker = NativeManagedWorker(active, active.Jobs, active.Source, active.Catalog, admission);
            registration = NativeManagedRegistration(active, admission, worker, active.Catalog, active.Jobs);
            Assert.IsFalse(admission.TryAdmit());
            await registration.StartAsync().WaitAsync(NativeWorkerDeadline);
            string currentRegistration = registration.CaptureStatus().RegistrationId;
            await NativeManagedCallbackEntry(active, registration, worker, admission);
            await active.Client.EnteredConfirmed.Task.WaitAsync(NativeWorkerDeadline);
            string enteredRun = active.Probe.Context!.AdmittedRun!.OccurrenceId;
            ManagementSchedulerRunCapsule original = active.Capsules.Single(item => item.RunId == enteredRun);
            ManagementSchedulerRunCapsule pending = active.Capsules.Single(item => item.RunId != enteredRun);

            var continuousDefinition = new JobDefinition(NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId,
                "Native finite continuous worker", "native", [JobExecutionMode.Continuous], ["native.jobs.execute"]);
            var continuousCatalog = new JobCatalog([new(NativeWorkerJob.ExecutionScope, "native", "Native")],
                [JobHandlerBinding.Continuous<NativeManagedContinuousHandler>(continuousDefinition)]);
            var continuousConfiguration = new JobConfigurationSnapshot(1, true, jobs:
                [new(NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId,
                    new(JobExecutionMode.Continuous, idleDelay: TimeSpan.FromMilliseconds(100)), enabled: true)]);
            continuousJobs = new(continuousCatalog, new NativeWorkerScopes(active.Fixture, NativeWorkerSubject, active.Probe),
                continuousConfiguration, null, null, null, admission);
            JobRuntime runningContinuous = continuousJobs;
            var continuous = new ContinuousJobRunner(runningContinuous);
            Assert.AreEqual(ContinuousJobStartOutcome.Started,
                await continuous.StartAsync(NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId, pending.ResourceId));
            await active.Probe.ContinuousStarted.Task.WaitAsync(NativeWorkerDeadline);
            Assert.AreEqual(NativeWorkerSubject, active.Probe.ContinuousCaller!.Subject.Identifier);

            // Fail the actual control registration read without also taking down this
            // fixture's original business Operations journal/authority dependency.
            // This is a native control-read outage, not an application database failure.
            await NativeManagedSql(active.Fixture,
                $"REVOKE SELECT ON TABLE {AdmissionLimitTable(active.Fixture, "management_registration")} FROM \"{role}\"");
            ManagementCallResult<ManagementControlConfirmation> refused = await active.Clients.Services.GetRequiredService<IManagementClient>()
                .GetControlAsync(currentRegistration, Guid.NewGuid().ToString("D"));
            Assert.AreEqual(503, refused.Exchange.Context.HttpStatusCode, "The actual native control registration read fails; this is not a scripted outage.");
            await NativeManagedUntil(() => Task.FromResult(admission.CaptureSnapshot().State == ManagedWorkAdmissionState.ContinuingOnly));
            Assert.IsFalse(admission.TryAdmit());
            Assert.IsTrue(registration.CaptureStatus().IsRegistered);
            Assert.AreEqual(currentRegistration, registration.CaptureStatus().RegistrationId);
            DateTimeOffset expiryDuringOutage = active.Probe.Context.Lease.Grant.ExpiresAtUtc;
            await NativeManagedUntil(() => Task.FromResult(active.Probe.Context.Lease.Grant.ExpiresAtUtc > expiryDuringOutage));
            Assert.AreEqual(CoordinationLeaseState.Owned, active.Probe.Context.Lease.State,
                "The actual existing RM-05 owner renews admitted work independently of closed Management admission.");
            Assert.AreEqual(1, active.Jobs.CaptureStatus().ActiveScheduledInvocations);
            Assert.AreEqual(1, active.Jobs.CaptureStatus().DutyReservations);
            Assert.AreEqual(ScheduledJobOutcome.Deferred, (await new ScheduledJobDispatcher(active.Jobs)
                .DispatchAsync(active.Source.CreateRun(pending, NativeWorkerJob)).WaitAsync(NativeWorkerDeadline)).Outcome);
            Assert.AreEqual(1, active.Client.Admissions);

            active.Probe.ContinuousRelease.TrySetResult();
            await NativeManagedUntil(async () => await Rows(active.Fixture, "native_worker_continuous_effect") == 1
                && runningContinuous.CaptureStatus().ActiveContinuousInvocations == 0);
            await Task.Delay(TimeSpan.FromMilliseconds(250));
            Assert.AreEqual(1, active.Probe.ContinuousCalls, "An existing duty cannot enter its next finite iteration while ContinuingOnly.");
            Assert.AreEqual(1L, await Rows(active.Fixture, "scheduler_attempt"));
            active.Probe.CallbackRelease.TrySetResult();
            await active.Probe.CleanupStarted.Task.WaitAsync(NativeWorkerDeadline);
            Assert.AreEqual(1L, await Rows(active.Fixture, "native_worker_effect"));
            Assert.AreEqual(1, active.Jobs.CaptureStatus().ActiveScheduledInvocations);
            Assert.AreEqual(1, active.Jobs.CaptureStatus().DutyReservations);
            Assert.IsFalse(active.Probe.DisposedScopes.Contains(Volatile.Read(ref active.Probe.EnteredScopeNumber)));
            Assert.IsFalse(admission.TryAdmit());

            await NativeManagedSql(active.Fixture,
                $"GRANT SELECT ON TABLE {AdmissionLimitTable(active.Fixture, "management_registration")} TO \"{role}\"");
            await NativeManagedUntil(() => Task.FromResult(admission.TryAdmit()));
            Assert.AreEqual(currentRegistration, admission.CaptureSnapshot().RegistrationId);
            Assert.AreEqual(currentRegistration, worker.CaptureStatus().RegistrationId);
            Assert.AreEqual(1, active.Jobs.CaptureStatus().DutyReservations,
                "Fresh control permits future work but never certifies the held original scope has cleaned up.");
            active.Probe.CleanupRelease.TrySetResult();
            await NativeManagedUntil(async () => (await NativeWorkerDetail(active, original)).Run.State == "succeeded");
            await active.Probe.ContinuousSecondStarted.Task.WaitAsync(NativeWorkerDeadline);
            active.Probe.ContinuousSecondRelease.TrySetResult();
            await continuous.StopAsync(NativeWorkerJob.ExecutionScope, NativeWorkerJob.DefinitionId, pending.ResourceId)
                .WaitAsync(NativeWorkerDeadline);
            await NativeManagedUntil(async () => (await NativeWorkerDetail(active, pending)).Run.State == "succeeded");
            Assert.AreEqual(2, active.Probe.Calls);
            Assert.AreEqual(2L, await Rows(active.Fixture, "native_worker_effect"));
            ManagementSchedulerAttempt settled = (await NativeWorkerDetail(active, original)).Attempts.Single();
            Assert.AreEqual("committed", settled.BusinessCompletion);
            Assert.IsTrue(settled.CallbackSettled);
            Assert.IsTrue(settled.CleanupSucceeded);
            Assert.AreEqual(currentRegistration, settled.RegistrationId);
            Assert.AreEqual(0, active.Jobs.CaptureStatus().DutyReservations);
        }
        finally
        {
            try
            {
                if (setup is not null)
                {
                    setup.Probe.CallbackRelease.TrySetResult();
                    setup.Probe.CleanupRelease.TrySetResult();
                    setup.Probe.ContinuousRelease.TrySetResult();
                    setup.Probe.ContinuousSecondRelease.TrySetResult();
                    try
                    {
                        // Restore the newly owned role even after a failed assertion, before native reporting/owner teardown.
                        await NativeManagedSql(setup.Fixture,
                            $"GRANT SELECT ON TABLE {AdmissionLimitTable(setup.Fixture, "management_registration")} TO \"{role}\"");
                    }
                    finally
                    {
                        try
                        {
                            await Task.WhenAll(registration?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                                worker?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                                continuousJobs?.DisposeAsync().AsTask() ?? Task.CompletedTask);
                        }
                        finally
                        {
                            await setup.DisposeAsync();
                        }
                    }
                }
            }
            finally
            {
                if (cleanupConnection is not null)
                {
                    await using var cleanup = new NpgsqlConnection(cleanupConnection);
                    await cleanup.OpenAsync();
                    await using var command = cleanup.CreateCommand();
                    command.CommandText = "SELECT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=@role)";
                    command.Parameters.AddWithValue("role", role);
                    if ((bool)(await command.ExecuteScalarAsync())!)
                    {
                        command.Parameters.Clear();
                        command.CommandText = $"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\"";
                        await command.ExecuteNonQueryAsync();
                    }
                }
            }
        }
    }

    private static async Task<ManagementServiceOptions> NativeManagedIsolatedOptions(ManagementHostFixture fixture, string role)
    {
        string schemas = string.Join(',', new[] { fixture.Options.Persistence.Schema, fixture.Options.OperationsSchema,
            fixture.Options.MessagingSchema }.Select(value => "\"" + value + "\""));
        await NativeManagedSql(fixture, $"""
            CREATE ROLE "{role}" NOLOGIN NOINHERIT;
            GRANT USAGE ON SCHEMA {schemas} TO "{role}";
            GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA {schemas} TO "{role}";
            GRANT USAGE,SELECT,UPDATE ON ALL SEQUENCES IN SCHEMA {schemas} TO "{role}";
            ALTER DEFAULT PRIVILEGES IN SCHEMA {schemas} GRANT SELECT,INSERT,UPDATE,DELETE ON TABLES TO "{role}";
            """);
        var connection = new NpgsqlConnectionStringBuilder(fixture.Options.ConnectionString) { Options = "-c role=" + role };
        byte[] key = fixture.Options.CopyCursorSigningKey();
        try
        {
            return new(connection.ConnectionString, key, fixture.Options.Persistence, fixture.Options.BasePath,
                fixture.Options.MaximumConcurrentRequests, fixture.Options.OperationsSchema, fixture.Options.MessagingSchema,
                fixture.Options.Delivery, fixture.Options.Backend, fixture.Options.Configuration, fixture.Options.Scheduler);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static async Task NativeManagedSql(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class NativeManagedContinuousHandler(NativeWorkerProbe probe, ILocalTransactionFactory transactions,
        ICoordinationGuard guard, ICallerContextAccessor caller) : IContinuousJobHandler
    {
        public async Task<ContinuousIterationResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken = default)
        {
            int number = Interlocked.Increment(ref probe.ContinuousCalls);
            probe.ContinuousContext = context;
            probe.ContinuousCaller = caller.Current;
            if (number == 1)
            {
                probe.ContinuousStarted.TrySetResult();
                await probe.ContinuousRelease.Task;
            }
            else
            {
                probe.ContinuousSecondStarted.TrySetResult();
                await probe.ContinuousSecondRelease.Task;
            }
            await using ILocalTransaction original = await transactions.BeginAsync("management", CancellationToken.None);
            (await guard.ValidateAsync(original.Context, context.Lease.Grant, CancellationToken.None)).ThrowIfRejected();
            await original.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using DbCommand insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = $"INSERT INTO {AdmissionLimitTable(probe.Fixture, "native_worker_continuous_effect")}(iteration) VALUES(@iteration)";
                DbParameter parameter = insert.CreateParameter();
                parameter.ParameterName = "iteration";
                parameter.Value = number;
                insert.Parameters.Add(parameter);
                await insert.ExecuteNonQueryAsync(token);
            });
            TransactionCompletion completion = await original.CommitAsync();
            Assert.AreEqual(TransactionOutcome.Committed, completion.Outcome);
            return new(ContinuousIterationOutcome.Idle, completion: completion);
        }
    }
}
