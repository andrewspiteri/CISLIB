using System.Security.Cryptography;
using System.Text;
using CIS.CommonTesting;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport;

namespace CIS.Tests.UnitTests.Management;

public sealed partial class ManagementSchedulerWorkerTests
{
    [TestMethod]
    public async Task ExplicitContinuationNeedsTheCapturedOriginalCheckpointAndNeverReinterpretsLegacyCapsules()
    {
        await using var fixture = new Fixture();
        fixture.Source.RebindRegistration(Registration);
        var contract = new MessageContract("worker.checkpoint", 1);
        ManagementSchedulerRunCapsule captured = fixture.Capsule with
        {
            CheckpointContract = contract
        };
        var checkpoint = new ManagementSchedulerCheckpointReference(captured.RunId, captured.OriginalOperation, contract,
            Guid.NewGuid().ToString("D"), "batch-1", new string('a', 64));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Source.CreateContinuation(fixture.Capsule, fixture.Key, checkpoint));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Source.CreateRun(captured, fixture.Key, JobAttemptRole.Continuation));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Source.CreateContinuation(captured, fixture.Key,
            checkpoint with
            {
                Contract = new("incompatible-checkpoint", 2)
            }));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Source.CreateContinuation(captured, fixture.Key,
            checkpoint with
            {
                RunId = Guid.NewGuid().ToString("D")
            }));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Source.CreateContinuation(captured, fixture.Key,
            checkpoint with
            {
                OriginalOperation = new("Dormancy", "another-scope", "another-key")
            }));

        AdmittedJobRun continuation = fixture.Source.CreateContinuation(captured, fixture.Key, checkpoint);
        Assert.AreEqual(JobAttemptRole.Continuation, fixture.Source.GetAttempt(continuation).Role);
        Assert.AreEqual(contract, fixture.Source.GetAttempt(continuation).CheckpointContract);
        Assert.AreEqual(captured.OriginalOperation, continuation.Operation);
        Assert.AreEqual(captured.RunId, continuation.OccurrenceId);
        Assert.IsFalse(Encoding.UTF8.GetString(ManagementSchedulerWire.EncodeResponse(fixture.Capsule)).Contains("checkpointContract", StringComparison.Ordinal));
        Assert.AreEqual(contract, ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(ManagementSchedulerWire.EncodeResponse(captured))!.CheckpointContract);
        Assert.IsEmpty(fixture.Client.Calls, "Constructing a passive reference grants no admission or callback execution.");
    }

    [TestMethod]
    public async Task CapturedCheckpointIncompatibilityDoesNotBurnAnAttemptOrBlockOtherManagedWork()
    {
        await using var fixture = new Fixture();
        fixture.Observations.Capsule = fixture.Capsule with
        {
            CheckpointContract = new("unsupported-checkpoint", 1)
        };
        fixture.Observations.Read = (_, _) => Success(new ManagementPage<ManagementSchedulerRun>([fixture.Run("pending")]));
        fixture.Observations.Report = (_, _) => Success(fixture.Run("pending"));
        await fixture.Worker.ReconcileAsync(Confirmation());
        fixture.Ready();
        Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
        Assert.AreEqual("noCompatibleWorkerVersion", fixture.Observations.LastReason);
        Assert.IsTrue(fixture.Worker.IsReady);
        Assert.AreEqual(0, fixture.Jobs.Calls);
        Assert.IsFalse(fixture.Client.Calls.Any(call => call.Kind == ScriptedManagementSchedulerCallKind.AdmitAttempt));
    }

    [TestMethod]
    [DataRow(false, JobAttemptRole.Execution, false, CoordinationLeaseState.Owned)]
    [DataRow(true, JobAttemptRole.Execution, false, CoordinationLeaseState.Owned)]
    [DataRow(false, JobAttemptRole.Continuation, false, CoordinationLeaseState.Owned)]
    [DataRow(false, JobAttemptRole.Execution, true, CoordinationLeaseState.Owned)]
    [DataRow(false, JobAttemptRole.Continuation, true, CoordinationLeaseState.Owned)]
    [DataRow(false, JobAttemptRole.Execution, false, CoordinationLeaseState.Draining)]
    [DataRow(false, JobAttemptRole.Execution, true, CoordinationLeaseState.Draining)]
    [DataRow(false, JobAttemptRole.Continuation, false, CoordinationLeaseState.Draining)]
    [DataRow(false, JobAttemptRole.Continuation, true, CoordinationLeaseState.Draining)]
    [DataRow(false, JobAttemptRole.Execution, false, CoordinationLeaseState.Lost)]
    [DataRow(false, JobAttemptRole.Execution, true, CoordinationLeaseState.Lost)]
    [DataRow(false, JobAttemptRole.Execution, false, CoordinationLeaseState.Released)]
    [DataRow(false, JobAttemptRole.Execution, true, CoordinationLeaseState.Released)]
    public async Task OriginalOutcomeStagesActualEntryAndBusinessWithoutClaimingCallbackOrScopeSettlement(
        bool refuseStaging, JobAttemptRole role, bool durableProgress, CoordinationLeaseState leaseState)
    {
        await using var fixture = new Fixture();
        fixture.Source.RebindRegistration(Registration);
        MessageContract? checkpointContract = role == JobAttemptRole.Continuation ? new("worker.checkpoint", 1) : null;
        ManagementSchedulerRunCapsule capsule = fixture.Capsule with
        {
            CheckpointContract = checkpointContract
        };
        AdmittedJobRun run = role == JobAttemptRole.Continuation
            ? fixture.Source.CreateContinuation(capsule, fixture.Key, new(capsule.RunId, capsule.OriginalOperation,
                checkpointContract!, Guid.NewGuid().ToString("D"), "batch-1", new string('a', 64)))
            : fixture.Source.CreateRun(capsule, fixture.Key);
        ManagementSchedulerJobAttemptEntry entry = fixture.Source.GetAttempt(run);
        JobHandlerBinding originalBinding = fixture.Jobs.Runtime.Catalog.Find(run.ExecutionScope, run.JobId)!;
        JobExecutionContract originalContract = originalBinding.ExecutionContract!;
        JobHandlerBinding binding = originalBinding.WithExecutionContract(new(originalContract.CurrentContract,
            originalContract.SupportedStarts, originalContract.SupportedRecoveries, checkpointContract, originalContract.OperationName));
        var policy = new DeliveryUnitAuthority(fixture.Capsule.ExecutionIdentity);
        using ServiceProvider services = new ServiceCollection().AddSingleton<ICallerContextAccessor>(policy).BuildServiceProvider();
        await using ManualCoordinationLease lease = fixture.Jobs.NewLease(new(run.ExecutionScope, run.JobId, run.ResourceId));
        var execution = new JobExecutionContext(binding.Definition, run.ResourceId, lease, services, run.Settings, run);
        JobWorkerBuildIdentity observed = JobWorkerBuildIdentity.Capture("1", binding.HandlerType);
        var build = new ManagementWorkerBuildReference(observed.ApplicationVersion, observed.BuildId, observed.HandlerId);
        var accepted = new ManagementSchedulerAttempt(run.OccurrenceId, entry.AttemptId, "1", role == JobAttemptRole.Continuation ? "continuation" : "execution", "admitted", Time,
            build, fixture.Capsule.ExecutionIdentity, Registration, "scheduler.central-control.v1", "1",
            AcquisitionId: lease.Grant.Acquisition.AcquisitionId.ToString("D"))
        {
            AdmissionKind = "execution"
        };
        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.AdmitAttempt,
            Success(new ManagementSchedulerAttemptAdmission("admitted", Attempt: accepted)));
        Assert.AreEqual(JobAttemptAdmissionDisposition.Admitted,
            (await entry.AdmitAsync(new(run, execution, binding.HandlerType, binding.ExecutionContract!))).Disposition);
        DateTimeOffset actualEntry = DateTimeOffset.Parse(Time, System.Globalization.CultureInfo.InvariantCulture);
        execution.ObserveCallbackEntry(actualEntry);
        if (leaseState == CoordinationLeaseState.Draining)
        {
            lease.BeginDraining(TimeSpan.FromSeconds(30));
        }
        else if (leaseState == CoordinationLeaseState.Lost)
        {
            await lease.LoseAsync(CoordinationLossReason.AuthorityUnavailable);
        }
        else if (leaseState == CoordinationLeaseState.Released)
        {
            await lease.ReleaseAsync();
        }
        Assert.AreEqual(leaseState, lease.State);
        var factory = new ScriptedLocalTransactionFactory();
        factory.Enqueue();
        await using ILocalTransaction original = await factory.BeginAsync("business");
        var outbox = new DeliveryUnitOutbox(refuseStaging);
        if (leaseState is CoordinationLeaseState.Lost or CoordinationLeaseState.Released)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            {
                _ = durableProgress
                    ? await entry.StageProgressAsync(execution, original.Context, outbox, "original-outcomes", new("7", null, "Committed checkpoint"))
                    : await entry.StageOutcomeAsync(execution, original.Context, outbox, "original-outcomes", "failed");
            });
            Assert.IsTrue(original.Context.IsRollbackOnly);
            Assert.IsNull(outbox.Intent, "Lost ownership cannot create an outgoing fact.");
            Assert.IsNull(outbox.Context);
            Assert.IsNull(entry.StagedOutcome);
            Assert.IsNull(entry.StagedProgress);
            Assert.IsNull(original.Completion, "Rejection retains transaction completion with the actual owner.");
            return;
        }
        MessageStageResult staged = durableProgress
            ? await entry.StageProgressAsync(execution, original.Context, outbox, "original-outcomes", new("7", null, "Committed checkpoint"))
            : await entry.StageOutcomeAsync(execution, original.Context, outbox, "original-outcomes", "failed");
        Assert.AreSame(original.Context, outbox.Context);
        Assert.IsNull(original.Completion, "Staging never completes the application's owner.");
        ManagementSchedulerOutcomeIntent intent = outbox.Intent!;
        Assert.AreEqual(run.OccurrenceId, intent.RunId);
        Assert.AreEqual(entry.AttemptId, intent.AttemptId);
        Assert.AreEqual("2", intent.Entered.Sequence);
        Assert.AreEqual(Time, intent.Entered.ObservedAtUtc, "The durable copy retains actual invocation time, not publication time.");
        Assert.AreEqual(durableProgress ? "5" : "3", intent.Report.Sequence);
        Assert.AreEqual(durableProgress ? null : "failed", intent.Report.BusinessOutcome);
        Assert.AreEqual(durableProgress ? null : "committed", intent.Report.BusinessCompletion);
        if (durableProgress)
        {
            Assert.IsNull(intent.Report.CallbackSettled);
            Assert.AreEqual("7", intent.Report.Progress!.Completed);
            Assert.IsNull(intent.Report.Progress.Total);
        }
        else
        {
            Assert.IsFalse(intent.Report.CallbackSettled);
        }
        Assert.IsNull(intent.Report.CleanupSucceeded);
        Assert.IsNull(entry.SettlementReport);
        Assert.AreEqual(refuseStaging ? MessageStageDisposition.Unavailable : MessageStageDisposition.Staged, staged.Disposition);
        Assert.AreEqual(refuseStaging, original.Context.IsRollbackOnly);

        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            Success(new ManagementReportReceipt(Registration, "scheduler-attempt", "2", "4", "replayed", Time)));
        await entry.EnteredAsync();
        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            Success(new ManagementReportReceipt(Registration, "scheduler-attempt", "4", "4", "accepted", Time)));
        await entry.SettledAsync(new(ScheduledJobOutcome.Failed), true, false);
        Assert.AreEqual("4", entry.SettlementReport!.Sequence);
        Assert.AreEqual("unknown", entry.SettlementReport.BusinessCompletion);
        Assert.IsTrue(entry.SettlementReport.CallbackSettled);
        Assert.IsTrue(entry.SettlementReport.CallbackEntered);
        Assert.IsFalse(entry.SettlementReport.CleanupSucceeded);
        Assert.IsFalse(entry.HasUnconfirmedReports);
    }

    [TestMethod]
    public async Task ActualPreEntrySettlementRetainsFalseWithoutInventingCallbackTime()
    {
        await using var fixture = new Fixture();
        fixture.Source.RebindRegistration(Registration);
        AdmittedJobRun run = fixture.Source.CreateRun(fixture.Capsule, fixture.Key);
        ManagementSchedulerJobAttemptEntry entry = fixture.Source.GetAttempt(run);
        JobHandlerBinding binding = fixture.Jobs.Runtime.Catalog.Find(run.ExecutionScope, run.JobId)!;
        var authority = new DeliveryUnitAuthority(fixture.Capsule.ExecutionIdentity);
        using ServiceProvider services = new ServiceCollection().AddSingleton<ICallerContextAccessor>(authority).BuildServiceProvider();
        await using ManualCoordinationLease lease = fixture.Jobs.NewLease(new(run.ExecutionScope, run.JobId, run.ResourceId));
        var execution = new JobExecutionContext(binding.Definition, run.ResourceId, lease, services, run.Settings, run);
        JobWorkerBuildIdentity actual = JobWorkerBuildIdentity.Capture("1", binding.HandlerType);
        var build = new ManagementWorkerBuildReference(actual.ApplicationVersion, actual.BuildId, actual.HandlerId);
        var admitted = new ManagementSchedulerAttempt(run.OccurrenceId, entry.AttemptId, "1", "execution", "admitted", Time,
            build, fixture.Capsule.ExecutionIdentity, Registration, "scheduler.central-control.v1", "1",
            AcquisitionId: lease.Grant.Acquisition.AcquisitionId.ToString("D"))
        {
            AdmissionKind = "execution"
        };
        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.AdmitAttempt,
            Success(new ManagementSchedulerAttemptAdmission("admitted", Attempt: admitted)));
        Assert.AreEqual(JobAttemptAdmissionDisposition.Admitted,
            (await entry.AdmitAsync(new(run, execution, binding.HandlerType, binding.ExecutionContract!))).Disposition);
        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            Success(new ManagementReportReceipt(Registration, "scheduler-attempt", "3", "3", "accepted", Time)));
        await entry.SettledAsync(new(ScheduledJobOutcome.Deferred), false, true);
        Assert.IsFalse(entry.SettlementReport!.CallbackEntered);
        Assert.AreEqual("notCommitted", entry.SettlementReport.BusinessCompletion);
        Assert.IsTrue(entry.SettlementReport.CallbackSettled);
        Assert.IsTrue(entry.SettlementReport.CleanupSucceeded);
        Assert.IsNull(entry.EnteredReport);
        Assert.IsNull(execution.CallbackEnteredAtUtc);
        Assert.AreEqual(0, fixture.Jobs.Calls);
        Assert.IsFalse(entry.HasUnconfirmedReports);
    }

    private sealed class DeliveryUnitAuthority(ManagementSchedulerExecutionIdentity executor) : ICallerContextAccessor
    {
        public CallerContext Current
        {
            get;
        } = new("unit", "unit", new(executor.Issuer, executor.Subject), SecurityActorKind.Application,
            executor.Application, executor.Environment, new(DateTimeOffset.UnixEpoch), "unit-policy");
    }

    private sealed class DeliveryUnitOutbox(bool refuse) : IMessageOutbox
    {
        internal ILocalTransactionContext? Context;
        internal ManagementSchedulerOutcomeIntent? Intent;
        public Task<MessageStageResult> PublishAsync<T>(ILocalTransactionContext context, string routeAlias, T value,
            MessageSendOptions? options = null, CancellationToken cancellationToken = default)
        {
            Context = context;
            Intent = (ManagementSchedulerOutcomeIntent)(object)value!;
            return Task.FromResult(refuse ? new MessageStageResult(MessageStageDisposition.Unavailable)
                : new(MessageStageDisposition.Staged, new(Guid.NewGuid(), Guid.NewGuid(), "business", "unit", "unit",
                    new(SHA256.HashData(new ManagementSchedulerOutcomeIntentCodec().Encode(Intent))))));
        }
        public Task<MessageStageResult> SendAsync<T>(ILocalTransactionContext context, string routeAlias, T value,
            MessageSendOptions? options = null, CancellationToken cancellationToken = default) => throw new AssertFailedException("No command was selected.");
        public Task<MessageRequestStage<TResponse>> StageRequestAsync<TRequest, TResponse>(ILocalTransactionContext context,
            MessageRequest<TRequest> request, CancellationToken cancellationToken = default) => throw new AssertFailedException("No request/reply owner was selected.");
    }
}
