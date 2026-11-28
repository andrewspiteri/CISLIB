using System.Globalization;
using CIS.CommonTesting;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Management;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.MessagingCrashFixture;

internal static partial class Program
{
    private static readonly MessageContract SchedulerContinuousContract = new("scheduler.process.continuous", 1);

    private static string SchedulerContinuousId(ManagementSchedulerRunCapsule capsule)
        => capsule.Job.DefinitionId + "-continuous";

    private static CoordinationKey SchedulerContinuousKey(ManagementSchedulerRunCapsule capsule)
        => new(capsule.ExecutionIdentity.Environment, capsule.Job.ExecutionScope, SchedulerContinuousId(capsule), capsule.ResourceId);

    private static JobHandlerBinding SchedulerContinuousBinding(ManagementSchedulerRunCapsule capsule)
        => JobHandlerBinding.Continuous<SchedulerContinuousHandler>(new(capsule.Job.ExecutionScope, SchedulerContinuousId(capsule),
            "Actual continuous build handoff", "process", [JobExecutionMode.Continuous], ["scheduler.process.execute"]))
            .WithExecutionContract(new(SchedulerContinuousContract, [SchedulerContinuousContract], []));

    private static JobRuntimeSnapshot SchedulerContinuousSnapshot(JobRuntime jobs, ManagementSchedulerRunCapsule capsule)
        => jobs.CaptureSnapshot().Single(item => item.Target.JobId == SchedulerContinuousId(capsule)
            && item.Target.ExecutionScope == capsule.Job.ExecutionScope && item.Target.ResourceId == capsule.ResourceId);

    private static async Task WaitSchedulerContinuousAsync(JobRuntime jobs, SchedulerProcessProbe probe,
        JobLocalState expected, CancellationToken token)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            JobRuntimeSnapshot snapshot = SchedulerContinuousSnapshot(jobs, probe.Input.Capsule);
            if (snapshot.State == JobLocalState.Faulted)
            {
                throw new InvalidOperationException("The actual continuous duty faulted: " + snapshot.LastOutcome);
            }
            if (snapshot.State == expected && (expected == JobLocalState.Standby
                ? snapshot.ObservedOwner is not null && probe.ContinuousCalls == 0
                : probe.ContinuousCalls == 1 && probe.ContinuousScopeCleanups == 1
                    && jobs.CaptureStatus().ActiveContinuousInvocations == 0))
            {
                if (expected == JobLocalState.Standby)
                {
                    probe.ContinuousStandby = snapshot;
                }
                return;
            }
            await Task.Delay(20, waiting.Token);
        }
    }

    private static async Task ObserveSchedulerFiniteRenewalAsync(SchedulerProcessProbe probe)
    {
        ICoordinationLease lease = probe.FiniteLease ?? throw new InvalidOperationException("The actual finite lease is required.");
        DateTimeOffset before = lease.Grant.ExpiresAtUtc;
        using var waiting = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (lease.Grant.ExpiresAtUtc <= before)
        {
            if (lease.State is not (CoordinationLeaseState.Owned or CoordinationLeaseState.Draining))
            {
                throw new InvalidOperationException("The finite cleanup lost its native ownership before dependencies drained.");
            }
            await Task.Delay(20, waiting.Token);
        }
        probe.FiniteRenewalBefore = before.ToString("O", CultureInfo.InvariantCulture);
        probe.FiniteRenewalAfter = lease.Grant.ExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture);
    }

    private static SchedulerContinuousProcessResult? CaptureSchedulerContinuous(SchedulerProcessProbe probe)
    {
        if (probe.ContinuousBuild is not { } build || probe.ContinuousGeneration is not { } generation)
        {
            return null;
        }
        CoordinationKey key = SchedulerContinuousKey(probe.Input.Capsule);
        return new(key.Environment, key.ExecutionScope, key.DutyId, key.ResourceId, SchedulerContinuousContract, generation,
            new(build.ApplicationVersion, build.BuildId, build.HandlerId), probe.ContinuousCalls, probe.ContinuousScopeCleanups,
            probe.ContinuousStateAtControlClose, probe.AdmissionAfterControlClose, probe.FiniteRenewalBefore, probe.FiniteRenewalAfter);
    }

    private sealed partial class SchedulerProcessProbe
    {
        internal ManualManagedWorkAdmission? ManagedGate;
        internal ICoordinationLease? FiniteLease;
        internal int ContinuousCalls;
        internal int ContinuousScopeCleanups;
        internal JobWorkerBuildIdentity? ContinuousBuild;
        internal string? ContinuousGeneration;
        internal string? ContinuousStateAtControlClose;
        internal string? AdmissionAfterControlClose;
        internal string? FiniteRenewalBefore;
        internal string? FiniteRenewalAfter;
        internal JobRuntimeSnapshot? ContinuousStandby;
    }

    private sealed class SchedulerContinuousScopeMarker(SchedulerProcessProbe probe) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref probe.ContinuousScopeCleanups);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SchedulerContinuousHandler(SchedulerProcessProbe probe, SchedulerContinuousScopeMarker marker) : IContinuousJobHandler
    {
        public async Task<ContinuousIterationResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken = default)
        {
            _ = marker;
            CallerContext? caller = context.Services.GetRequiredService<ICallerContextAccessor>().Current;
            if (caller?.ActorKind != SecurityActorKind.Application || caller.Application != probe.Input.Capsule.ExecutionIdentity.Application
                || caller.Environment != probe.Input.Capsule.ExecutionIdentity.Environment || caller.Subject.Identifier != probe.Input.Subject
                || caller.Subject.Issuer != probe.Input.Issuer)
            {
                throw new InvalidOperationException("Continuous execution requires the actual native application scope.");
            }
            int iteration = Interlocked.Increment(ref probe.ContinuousCalls);
            if (iteration != 1)
            {
                throw new InvalidOperationException("The bounded handoff must never enter an unintended second iteration.");
            }
            JobWorkerBuildIdentity build = JobWorkerBuildIdentity.Capture(SchedulerArtifact == "A" ? "1.0.0" : "2.0.0",
                typeof(SchedulerContinuousHandler));
            probe.ContinuousBuild = build;
            probe.ContinuousGeneration = context.Lease.Grant.Generation.ToString(CultureInfo.InvariantCulture);
            CoordinationKey key = context.Lease.Grant.Acquisition.Key;
            if (key != SchedulerContinuousKey(probe.Input.Capsule))
            {
                throw new InvalidOperationException("The actual continuous lease must use the unchanged stable key.");
            }
            await using ILocalTransaction original = await probe.Transactions.BeginAsync("management", cancellationToken);
            (await probe.Authority.ValidateAsync(original.Context, context.Lease.Grant, cancellationToken)).ThrowIfRejected();
            await original.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using var write = connection.CreateCommand();
                write.Transaction = transaction;
                write.CommandText = $"""
                    INSERT INTO "{probe.Input.DataSchema}".native_worker_continuous_effect
                        (process_id,instance_id,artifact,environment,execution_scope,job_id,resource_id,generation,
                         build_id,handler_id,contract_name,contract_version,iteration)
                    VALUES(@process,@instance,@artifact,@environment,@scope,@job,@resource,@generation,@build,@handler,@contract,@version,@iteration)
                    """;
                foreach ((string name, object value) in new (string, object)[]
                {
                    ("process", System.Environment.ProcessId), ("instance", LocalApplicationIdentity.Capture().InstanceId), ("artifact", SchedulerArtifact),
                    ("environment", key.Environment), ("scope", key.ExecutionScope), ("job", key.DutyId), ("resource", key.ResourceId),
                    ("generation", context.Lease.Grant.Generation), ("build", build.BuildId), ("handler", build.HandlerId),
                    ("contract", SchedulerContinuousContract.Name), ("version", SchedulerContinuousContract.Version), ("iteration", iteration)
                })
                {
                    var parameter = write.CreateParameter();
                    parameter.ParameterName = name;
                    parameter.Value = value;
                    write.Parameters.Add(parameter);
                }
                await write.ExecuteNonQueryAsync(token);
            }, cancellationToken);
            TransactionCompletion completion = await original.CommitAsync(cancellationToken);
            if (completion.Outcome != TransactionOutcome.Committed)
            {
                throw new InvalidOperationException("The genuine continuous iteration did not establish its guarded commit.");
            }
            return new(ContinuousIterationOutcome.Idle, completion: completion);
        }
    }
}
