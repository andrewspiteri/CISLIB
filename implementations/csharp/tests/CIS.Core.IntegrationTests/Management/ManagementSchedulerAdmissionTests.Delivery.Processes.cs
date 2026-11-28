using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using CIS.Tests.IntegrationTests.Messaging;
using CIS.Tests.MessagingCrashFixture;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task NativeDistinctWorkerArtifactsDrainRecoverKilledCommittedProducerAndContinueOnlyTheGuardedCompatibleCheckpoint()
    {
        await using WorkerSetup worker = await PrepareNativeWorker(checkpointContract: new("scheduler.checkpoint", 1));
        ManagementHostFixture fixture = worker.Fixture;
        await fixture.StartReplicaAsync(selectSecurity: original => NativeWorkerSecurity(original, originalResolver: true));
        MessageRpcProcessFixture processes = MessageRpcProcessFixture.SchedulerProcessOwner();
        PrivateContainerDirectory.Restrict(processes.Path);
        await PrivateContainerDirectory.WriteNewAsync(Path.Combine(processes.Path, "scheduler-token.txt"), Encoding.UTF8.GetBytes(fixture.Token(NativeWorkerSubject)));
        await PrivateContainerDirectory.WriteNewAsync(Path.Combine(processes.Path, "scheduler-signing-public.pem"), Encoding.UTF8.GetBytes(fixture.SchedulerProcessSigningPublicKey));
        await PrivateContainerDirectory.WriteNewAsync(Path.Combine(processes.Path, "scheduler-ca.pem"), await File.ReadAllBytesAsync(fixture.ServerAuthorityFile));
        await PrivateContainerDirectory.WriteNewAsync(Path.Combine(processes.Path, "scheduler-postgres.txt"), Encoding.UTF8.GetBytes(fixture.Options.ConnectionString));
        string outboxSchema = fixture.Options.Persistence.Schema + "_proc";
        bool installed = false;
        try
        {
            await using (ILocalTransaction install = await fixture.Transactions.BeginAsync("management"))
            {
                await PostgreSqlMessagingSchema.InstallAsync(install.Context, outboxSchema);
                Assert.AreEqual(TransactionOutcome.Committed, (await install.CommitAsync()).Outcome);
                installed = true;
            }
            await HistoryStoreSql(fixture, $"""
                ALTER TABLE {AdmissionLimitTable(fixture, "native_worker_effect")} ADD COLUMN native_xid xid8 NOT NULL DEFAULT pg_current_xact_id();
                CREATE TABLE {AdmissionLimitTable(fixture, "scheduler_consumer_checkpoint")}(
                    run_id uuid PRIMARY KEY,attempt_id uuid NOT NULL,body bytea NOT NULL CHECK(octet_length(body)<=1024),
                    digest text NOT NULL CHECK(length(digest)=64),native_xid xid8 NOT NULL DEFAULT pg_current_xact_id());
                CREATE TABLE {AdmissionLimitTable(fixture, "native_worker_continuous_effect")}(
                    process_id integer NOT NULL,instance_id text NOT NULL,artifact text NOT NULL,
                    environment text NOT NULL,execution_scope text NOT NULL,job_id text NOT NULL,resource_id text NOT NULL,
                    generation bigint NOT NULL,build_id text NOT NULL,handler_id text NOT NULL,
                    contract_name text NOT NULL,contract_version integer NOT NULL,iteration integer NOT NULL,
                    native_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),PRIMARY KEY(process_id,iteration));
                """);
            string binaryB = await processes.BuildSchedulerArtifactBAsync();
            IReadOnlyDictionary<string, string?> environment = new Dictionary<string, string?>
            {
                ["CORE_SERVICE_NAME"] = EnvironmentOptions.ApplicationName,
                ["CORE_ENVIRONMENT"] = EnvironmentOptions.EnvironmentName,
                ["DOTNET_ROLL_FORWARD"] = "Disable"
            };
            SchedulerProcessInput Input(string name, string mode, ManagementSchedulerRunCapsule capsule, string? checkpoint = null)
                => new(1, mode, fixture.Origins[^1] + fixture.Options.BasePath, fixture.Options.Persistence.Schema,
                    fixture.Options.OperationsSchema, outboxSchema, worker.CoordinationAuthority, Guid.NewGuid().ToString("D"), capsule,
                    Path.Combine(processes.Path, name + ".marker.json"), Path.Combine(processes.Path, name + ".result.json"),
                    Path.Combine(processes.Path, name + ".stop"), Path.Combine(processes.Path, name + ".release"),
                    Path.Combine(processes.Path, name + ".cleanup"), checkpoint ?? Path.Combine(processes.Path, name + ".checkpoint.json"),
                    NativeWorkerSubject, ManagementHostFixture.Issuer, ManagementHostFixture.Audience);

            ManagementSchedulerRunCapsule first = worker.Capsules.Single();
            SchedulerProcessInput originalInput = Input("drain-A", "hold", first);
            var original = await processes.StartSchedulerAsync(originalInput, MessageRpcProcessFixture.Binary, environment);
            JsonElement entered = await processes.MarkerAsync(original, "entered");
            string originalAttempt = entered.GetProperty("AttemptId").GetString()!;
            var contender = await processes.StartSchedulerAsync(Input("busy-B", "handoff", first), binaryB, environment);
            JsonElement standby = await processes.MarkerAsync(contender, "handoff-standby");
            Assert.AreEqual("Busy", standby.GetProperty("FiniteOutcome").GetString());
            Assert.AreEqual("Standby", standby.GetProperty("State").GetString());
            Assert.AreEqual(entered.GetProperty("InstanceId").GetString(), standby.GetProperty("OwnerInstanceId").GetString());
            Assert.IsFalse(contender.Execution.IsCompleted);
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
            Assert.AreEqual(0L, await Rows(fixture, "native_worker_effect"));
            Assert.AreEqual(1L, await Rows(fixture, "native_worker_continuous_effect"), "B is genuinely busy behind A's native continuous lease.");
            await File.WriteAllTextAsync(originalInput.StopPath, "stop new work");
            await processes.MarkerAsync(original, "draining");
            Assert.IsFalse(original.Execution.IsCompleted);
            await File.WriteAllTextAsync(originalInput.ReleasePath, "complete admitted callback");
            await processes.MarkerAsync(original, "cleanup-held");
            Assert.IsFalse(original.Execution.IsCompleted, "The real artifact remains alive until its admitted scope actually closes.");
            await File.WriteAllTextAsync(originalInput.CleanupReleasePath, "complete actual scope cleanup");
            SchedulerProcessResult drained = await MessageRpcProcessFixture.SchedulerReportAsync(original);
            SchedulerProcessResult busy = await MessageRpcProcessFixture.SchedulerReportAsync(contender);
            Assert.AreEqual("Completed", drained.Outcome,
                "Actual A result: " + drained.ReasonCode + "; callback: " + drained.CallbackFailure);
            Assert.AreEqual("A", drained.Artifact);
            Assert.AreEqual("Busy", busy.Outcome);
            Assert.AreEqual("B", busy.Artifact);
            Assert.IsTrue(drained.CallbackSettled);
            Assert.AreNotEqual(drained.ProcessId, busy.ProcessId);
            Assert.AreNotEqual(drained.InstanceId, busy.InstanceId);
            Assert.AreNotEqual(drained.AssemblySha256, busy.AssemblySha256);
            Assert.AreNotEqual(drained.BuildId, busy.BuildId);
            Assert.AreEqual(originalAttempt, drained.AttemptId);
            Assert.AreEqual(1L, await Rows(fixture, "native_worker_effect"));
            Assert.IsTrue((await NativeWorkerDetail(worker, first)).Attempts.Single().CleanupSucceeded);
            SchedulerContinuousProcessResult? continuousA = drained.Continuous;
            SchedulerContinuousProcessResult? continuousB = busy.Continuous;
            Assert.IsNotNull(continuousA);
            Assert.IsNotNull(continuousB);
            Assert.AreEqual("Idle", continuousA.StateAtControlClose);
            Assert.AreEqual("Deferred", continuousA.AdmissionAfterControlClose);
            Assert.AreEqual("Idle", continuousB.StateAtControlClose);
            Assert.AreEqual(1, continuousA.Iterations);
            Assert.AreEqual(1, continuousA.ScopeCleanups);
            Assert.AreEqual(1, continuousB.Iterations);
            Assert.AreEqual(1, continuousB.ScopeCleanups);
            Assert.AreEqual(continuousA.Environment, continuousB.Environment);
            Assert.AreEqual(continuousA.ExecutionScope, continuousB.ExecutionScope);
            Assert.AreEqual(continuousA.JobId, continuousB.JobId);
            Assert.AreEqual(continuousA.ResourceId, continuousB.ResourceId);
            Assert.AreEqual(new MessageContract("scheduler.process.continuous", 1), continuousA.ExecutionContract);
            Assert.AreEqual(continuousA.ExecutionContract, continuousB.ExecutionContract);
            Assert.IsTrue(long.Parse(continuousB.Generation, CultureInfo.InvariantCulture) > long.Parse(continuousA.Generation, CultureInfo.InvariantCulture));
            Assert.AreNotEqual(continuousA.Build.BuildId, continuousB.Build.BuildId);
            string? renewalBefore = continuousA.FiniteRenewalBefore;
            string? renewalAfter = continuousA.FiniteRenewalAfter;
            Assert.IsNotNull(renewalBefore);
            Assert.IsNotNull(renewalAfter);
            Assert.IsTrue(DateTimeOffset.Parse(renewalAfter, CultureInfo.InvariantCulture)
                > DateTimeOffset.Parse(renewalBefore, CultureInfo.InvariantCulture),
                "Actual finite cleanup retains renewal and its native dependencies while A drains.");
            await AssertContinuousProcessRows(fixture, drained, busy);

            ManagementSchedulerRunCapsule forcedRun = await NewProcessOccurrence(worker, "forced original");
            SchedulerProcessInput forcedInput = Input("forced-A", "commit-hold", forcedRun);
            var forced = await processes.StartSchedulerAsync(forcedInput, MessageRpcProcessFixture.Binary, environment);
            JsonElement committed = await processes.MarkerAsync(forced, "original-committed");
            string producerAttempt = committed.GetProperty("AttemptId").GetString()!;
            Assert.AreEqual(2L, await Rows(fixture, "native_worker_effect"));
            Assert.AreEqual(2L, await DeliveryBusinessOperations(fixture));
            Assert.AreEqual(2L, await DeliveryCount(fixture, outboxSchema, "outbox"));
            await AssertDeliveryOriginalTransaction(fixture, outboxSchema, forcedRun.RunId);
            var killed = await forced.StopAsync(requireCrash: true);
            Assert.IsTrue(forced.Killed && killed.OutputDrained && !killed.CaptureTruncated,
                "Actual exact-child termination and joined output establish process cessation; managed cleanup is not inferred.");
            ManagementSchedulerOutcomeIntent forcedIntent = (await ReadProcessIntents(fixture, outboxSchema, forcedRun.RunId)).Single();
            Assert.AreEqual(producerAttempt, forcedIntent.AttemptId);
            // The exact process custodian reports factual callback cessation after its
            // joined kill. Business remains unknown until the separate typed lookup;
            // failed managed cleanup is never promoted to a cleanup-success certificate.
            using (HttpResponseMessage stopped = await SchedulerAdminRequest(fixture.Client(NativeWorkerSubject, fixture.Origins.Count - 1), HttpMethod.Put,
                "applications/" + forcedRun.ApplicationId + "/scheduler/runs/" + forcedRun.RunId + "/attempts/" + producerAttempt + "/report",
                new ManagementSchedulerAttemptReport(1, "4", Timestamp(), "settled", "failed", "unknown", true, false)
                {
                    CallbackEntered = true
                }))
            {
                await HistoryDecode<ManagementReportReceipt>(stopped);
            }
            ManagementSchedulerRunDetail beforeLateEntry = await NativeWorkerDetail(worker, forcedRun);
            Assert.AreEqual("outcomeUnknown", beforeLateEntry.Run.State);
            Assert.IsNull(beforeLateEntry.Attempts.Single().EnteredAtUtc);
            Assert.IsTrue(beforeLateEntry.Attempts.Single().CallbackEntered);
            Assert.IsTrue(beforeLateEntry.Attempts.Single().CallbackSettled);
            Assert.IsFalse(beforeLateEntry.Attempts.Single().CleanupSucceeded);
            Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{forcedRun.RunId}'::uuid"));
            using (HttpResponseMessage delayed = await SchedulerAdminRequest(fixture.Client(NativeWorkerSubject, fixture.Origins.Count - 1), HttpMethod.Put,
                "applications/" + forcedRun.ApplicationId + "/scheduler/runs/" + forcedRun.RunId + "/attempts/" + producerAttempt + "/report",
                forcedIntent.Entered))
            {
                await HistoryDecode<ManagementReportReceipt>(delayed);
            }
            ManagementSchedulerRunDetail afterLateEntry = await NativeWorkerDetail(worker, forcedRun);
            Assert.AreEqual("outcomeUnknown", afterLateEntry.Run.State, "A live registration's delayed original entry cannot resurrect running ownership.");
            Assert.AreEqual(beforeLateEntry.Run.WaitingReason, afterLateEntry.Run.WaitingReason);
            Assert.AreEqual(beforeLateEntry.Run.NextAttemptAtUtc, afterLateEntry.Run.NextAttemptAtUtc);
            Assert.HasCount(1, afterLateEntry.Attempts);
            Assert.AreEqual(producerAttempt, afterLateEntry.Attempts.Single().AttemptId);
            Assert.AreEqual("4", afterLateEntry.Attempts.Single().Sequence);
            Assert.AreEqual(forcedIntent.Entered.ObservedAtUtc, afterLateEntry.Attempts.Single().EnteredAtUtc);
            Assert.IsTrue(afterLateEntry.Attempts.Single().CallbackEntered);
            Assert.IsTrue(afterLateEntry.Attempts.Single().CallbackSettled);
            Assert.IsFalse(afterLateEntry.Attempts.Single().CleanupSucceeded);
            Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{forcedRun.RunId}'::uuid"));
            using (HttpResponseMessage denied = await SchedulerAdminRequest(fixture.Client(NativeWorkerSubject, fixture.Origins.Count - 1), HttpMethod.Put,
                "applications/" + forcedRun.ApplicationId + "/scheduler/runs/" + forcedRun.RunId + "/attempts/" + producerAttempt + "/report",
                new ManagementSchedulerAttemptReport(1, "5", Timestamp(), "settled", "failed", "notCommitted", true, false)
                {
                    CallbackEntered = false
                }))
            {
                Assert.AreEqual(HttpStatusCode.Conflict, denied.StatusCode);
                StringAssert.Contains(await denied.Content.ReadAsStringAsync(), "management.scheduler.report_invalid");
            }
            CollectionAssert.AreEqual(ManagementSchedulerWire.EncodeResponse(afterLateEntry),
                ManagementSchedulerWire.EncodeResponse(await NativeWorkerDetail(worker, forcedRun)),
                "A contradictory no-entry report cannot rewrite actual entry, cleanup, state or accounting.");
            var resolver = await processes.StartSchedulerAsync(Input("resolver-B", "recover", forcedRun), binaryB, environment);
            SchedulerProcessResult recovered = await MessageRpcProcessFixture.SchedulerReportAsync(resolver);
            Assert.AreEqual("Recovered", recovered.Outcome);
            Assert.AreEqual(producerAttempt, recovered.OriginalProducerAttemptId);
            ManagementSchedulerRunDetail resolved = await NativeWorkerDetail(worker, forcedRun);
            Assert.AreEqual("succeeded", resolved.Run.State);
            Assert.AreEqual(producerAttempt, resolved.OriginalEffectProvenance!.AttemptId);
            ManagementSchedulerAttempt producer = resolved.Attempts.Single(item => item.AttemptId == producerAttempt);
            ManagementSchedulerAttempt resolverRecord = resolved.Attempts.Single(item => item.AdmissionKind == "terminalReconciliation");
            Assert.AreEqual(recovered.BuildId, resolverRecord.Build.BuildId);
            Assert.AreNotEqual(producer.Build, resolverRecord.Build);
            Assert.IsTrue(producer.CallbackSettled);
            Assert.IsFalse(producer.CleanupSucceeded);
            ManagementSchedulerRunDetail closed = await NativeWorkerDetail(worker, forcedRun);
            Assert.IsTrue(closed.Attempts.Single(item => item.AttemptId == producerAttempt).CallbackSettled);
            Assert.IsFalse(closed.Attempts.Single(item => item.AttemptId == producerAttempt).CleanupSucceeded);
            Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
                $"SELECT all_settled::integer::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{forcedRun.RunId}'::uuid"));
            Assert.AreEqual(2L, await Rows(fixture, "native_worker_effect"));

            ManagementSchedulerRunCapsule checkpointRun = await NewProcessOccurrence(worker, "checkpoint continuation");
            SchedulerProcessInput checkpointInput = Input("checkpoint-A", "checkpoint", checkpointRun);
            var checkpointOwner = await processes.StartSchedulerAsync(checkpointInput, MessageRpcProcessFixture.Binary, environment);
            JsonElement safe = await processes.MarkerAsync(checkpointOwner, "checkpoint-committed");
            string checkpointAttempt = safe.GetProperty("AttemptId").GetString()!;
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_consumer_checkpoint"));
            Assert.AreEqual(2L, await Rows(fixture, "native_worker_effect"));
            ManagementSchedulerRunDetail beforeProgress = await NativeWorkerDetail(worker, checkpointRun);
            Assert.AreEqual("admitted", beforeProgress.Run.State);
            Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{checkpointRun.RunId}'::uuid"));
            ManagementSchedulerOutcomeIntent checkpointProgress = await ReadCommittedCheckpointProgress(fixture, outboxSchema, checkpointRun.RunId);
            Assert.AreEqual(checkpointAttempt, checkpointProgress.AttemptId);
            Assert.AreEqual("2", checkpointProgress.Entered.Sequence);
            Assert.AreEqual("entered", checkpointProgress.Entered.Phase);
            Assert.AreEqual("5", checkpointProgress.Report.Sequence);
            Assert.AreEqual("progress", checkpointProgress.Report.Phase);
            Assert.IsNull(checkpointProgress.Report.BusinessCompletion);
            Assert.IsNull(checkpointProgress.Report.BusinessOutcome);
            Assert.IsNull(checkpointProgress.Report.CallbackSettled);
            await checkpointOwner.StopAsync(requireCrash: true);
            using (HttpResponseMessage close = await fixture.Client(NativeWorkerSubject).DeleteAsync("registrations/" + checkpointInput.RegistrationId))
            {
                Assert.IsTrue(close.IsSuccessStatusCode, await close.Content.ReadAsStringAsync());
            }
            await DeliverRetainedProcessIntents(worker, outboxSchema, [first, forcedRun, checkpointRun]);
            Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{forcedRun.RunId}'::uuid"),
                "The paired retained entry replays without charging a second business start.");
            ManagementSchedulerRunDetail restoredProgress = await NativeWorkerDetail(worker, checkpointRun);
            Assert.AreEqual("outcomeUnknown", restoredProgress.Run.State);
            Assert.AreEqual(checkpointProgress.Report.Progress, restoredProgress.Attempts.Single().Progress);
            Assert.IsNull(restoredProgress.Attempts.Single().CallbackSettled);
            Assert.IsNull(restoredProgress.Attempts.Single().CleanupSucceeded);
            Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{checkpointRun.RunId}'::uuid"));
            long attemptsBefore = await Rows(fixture, "scheduler_attempt");
            var incompatible = await processes.StartSchedulerAsync(Input("unsupported-B", "unsupported", checkpointRun, checkpointInput.CheckpointPath), binaryB, environment);
            Assert.AreEqual("Unsupported", (await MessageRpcProcessFixture.SchedulerReportAsync(incompatible)).Outcome);
            Assert.AreEqual(attemptsBefore, await Rows(fixture, "scheduler_attempt"));
            var successor = await processes.StartSchedulerAsync(Input("continuation-B", "continuation", checkpointRun, checkpointInput.CheckpointPath), binaryB, environment);
            SchedulerProcessResult continued = await MessageRpcProcessFixture.SchedulerReportAsync(successor);
            Assert.AreEqual("Completed", continued.Outcome);
            Assert.IsTrue(long.Parse(continued.Generation!, CultureInfo.InvariantCulture)
                > long.Parse(safe.GetProperty("Generation").GetString()!, CultureInfo.InvariantCulture),
                "Only a genuinely newer native RM05 grant can protect continuation after A's process ends.");
            ManagementSchedulerRunDetail completed = await NativeWorkerDetail(worker, checkpointRun);
            Assert.AreEqual("succeeded", completed.Run.State);
            Assert.HasCount(2, completed.Attempts);
            Assert.AreEqual("continuation", completed.Attempts.Single(item => item.AttemptId == continued.AttemptId).Role);
            Assert.AreEqual(checkpointAttempt, completed.Attempts.Single(item => item.Role == "execution").AttemptId);
            Assert.AreEqual(continued.AttemptId, completed.OriginalEffectProvenance!.AttemptId);
            Assert.IsNull(completed.Attempts.Single(item => item.AttemptId == checkpointAttempt).CleanupSucceeded,
                "A committed guarded checkpoint and an exact process join do not manufacture successful A cleanup.");
            Assert.AreEqual(2L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{checkpointRun.RunId}'::uuid"));
            Assert.AreEqual(3L, await Rows(fixture, "native_worker_effect"));
            Assert.AreEqual(3L, await DeliveryBusinessOperations(fixture));
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_consumer_checkpoint"));
            ManagementSchedulerRunCapsule cappedRun = await NewProcessOccurrence(worker, "actual continuation ceiling");
            ManagementSchedulerTask unchangedTask = await HistoryGet<ManagementSchedulerTask>(fixture.Client("operator-a"),
                "applications/" + cappedRun.ApplicationId + "/scheduler/tasks/" + cappedRun.TaskId);
            ManagementSchedulerRetryPolicy unchangedRetry = unchangedTask.Definition.Retry ?? ManagementSchedulerRetryPolicy.None;
            Assert.IsFalse(unchangedRetry.Enabled);
            Assert.AreEqual(1, unchangedRetry.MaximumAttempts);
            var capped = await processes.StartSchedulerAsync(Input("continuation-cap-B", "continuation-cap", cappedRun), binaryB, environment);
            SchedulerProcessResult ceiling = await MessageRpcProcessFixture.SchedulerReportAsync(capped);
            Assert.AreEqual("Deferred", ceiling.Outcome);
            Assert.AreEqual("management.scheduler.capacity_exceeded", ceiling.ReasonCode);
            ManagementSchedulerRunDetail cappedDetail = await NativeWorkerDetail(worker, cappedRun);
            Assert.AreEqual("outcomeUnknown", cappedDetail.Run.State);
            Assert.HasCount(16, cappedDetail.Attempts);
            Assert.AreEqual(15, cappedDetail.Attempts.Count(item => item.Role == "continuation"));
            Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{cappedRun.RunId}'::uuid"));
            Assert.IsTrue(cappedDetail.Attempts.All(item => item.EnteredAtUtc is null && item.CallbackEntered is null),
                "Sixteen actual callbacks retain unresolved entry knowledge until their durable original reports arrive.");
            IReadOnlyList<ManagementSchedulerOutcomeIntent> cappedProgress = await ReadProcessIntents(fixture, outboxSchema, cappedRun.RunId);
            Assert.HasCount(16, cappedProgress);
            Assert.AreEqual(16, cappedProgress.Select(item => item.AttemptId).Distinct(StringComparer.Ordinal).Count());
            Assert.IsTrue(cappedProgress.All(item => item.Entered.Phase == "entered" && item.Entered.Sequence == "2"
                && item.Report.Phase == "progress" && item.Report.Sequence == "5" && item.Report.Progress is not null
                && item.Report.BusinessCompletion is null && item.Report.BusinessOutcome is null && item.Report.CallbackSettled is null));
            Assert.IsTrue(cappedDetail.Attempts.All(item => item.CallbackSettled == true && item.CleanupSucceeded == true));
            // The B registration remains live after its callbacks have actually settled.
            // Its final business intent and sixteen checkpoint samples must all retain
            // their ordinary durable delivery path without reopening finished callbacks.
            await AssertProcessRegistrationLive(fixture, ceiling.RegistrationId);
            await DeliverRetainedProcessIntents(worker, outboxSchema, [checkpointRun, cappedRun], expectedMessages: 17);
            await AssertProcessRegistrationLive(fixture, ceiling.RegistrationId);
            ManagementSchedulerRunDetail afterLiveProgress = await NativeWorkerDetail(worker, cappedRun);
            Assert.AreEqual("outcomeUnknown", afterLiveProgress.Run.State);
            Assert.AreEqual(cappedDetail.Run.WaitingReason, afterLiveProgress.Run.WaitingReason);
            Assert.AreEqual(cappedDetail.Run.AttemptCount, afterLiveProgress.Run.AttemptCount);
            Assert.HasCount(16, afterLiveProgress.Attempts);
            Assert.IsTrue(afterLiveProgress.Attempts.All(item => item.State == "settled" && item.CallbackSettled == true
                && item.CleanupSucceeded == true && item.BusinessCompletion == "unknown" && item.Sequence == "5"
                && item.CallbackEntered == true && item.EnteredAtUtc is not null
                && item.Progress == cappedProgress.Single(intent => intent.AttemptId == item.AttemptId).Report.Progress));
            Assert.AreEqual(16L, await AdmissionLimitScalar(fixture,
                $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{cappedRun.RunId}'::uuid"));
            Assert.IsNotNull(ceiling.RefusedAdmission);
            // Replay the same actual observed control command, whose first refusal
            // created no row. Its old grant metadata is not a new lease or entry permit.
            using (HttpResponseMessage exhausted = await SchedulerAdminRequest(fixture.Client(NativeWorkerSubject, fixture.Origins.Count - 1), HttpMethod.Post,
                "applications/" + cappedRun.ApplicationId + "/scheduler/runs/" + cappedRun.RunId + "/attempts", ceiling.RefusedAdmission))
            {
                ManagementSchedulerAttemptAdmission refused = await HistoryDecode<ManagementSchedulerAttemptAdmission>(exhausted);
                Assert.AreEqual("refused", refused.Disposition);
                Assert.AreEqual("management.scheduler.business_attempts_exhausted", refused.ReasonCode);
            }
            CollectionAssert.AreEqual(ManagementSchedulerWire.EncodeResponse(afterLiveProgress),
                ManagementSchedulerWire.EncodeResponse(await NativeWorkerDetail(worker, cappedRun)));
            Assert.AreEqual(3L, await Rows(fixture, "native_worker_effect"), "Checkpoint-only continuations never repeat the protected business effect.");
            TestContext.WriteLine("SCHEDULER-REAL-ARTIFACTS " + JsonSerializer.Serialize(new
            {
                drained,
                busy,
                standby,
                killedProducerProcess = committed.GetProperty("ProcessId").GetInt32(),
                killedProducerAttempt = producerAttempt,
                recovered,
                checkpointAttempt,
                continued,
                ceiling,
                failedProducerCleanupPreserved = true,
                fullExternalDeploymentQualification = false
            }));
        }
        finally
        {
            // Process custody drains first, even when a source assertion failed.
            await processes.DisposeAsync();
            if (installed)
            {
                await HistoryStoreSql(fixture, $"DROP SCHEMA \"{outboxSchema}\" CASCADE");
            }
        }
    }

    private static async Task<ManagementSchedulerRunCapsule> NewProcessOccurrence(WorkerSetup worker, string value)
    {
        ManagementSchedulerRunCapsule original = worker.Capsules[0];
        string eventId = Guid.NewGuid().ToString("D");
        using HttpResponseMessage response = await SchedulerAdminRequest(worker.Fixture.Client("workload-b"), HttpMethod.Post,
            "applications/" + original.Trigger.ApplicationId + "/scheduler/triggers/" + original.Trigger.TriggerId + "/events",
            new ManagementSchedulerEventCommand(1, eventId, Timestamp(), EventContract, JsonSerializer.Serialize(new
            {
                Value = value
            })));
        await Receipt(response);
        return (await Capsules(worker.Fixture)).Single(item => item.EventId == eventId);
    }

    private static async Task<ManagementSchedulerOutcomeIntent> ReadCommittedCheckpointProgress(ManagementHostFixture fixture,
        string schema, string runId)
    {
        await using DbConnection connection = await fixture.Source.OpenConnectionAsync();
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT outgoing.envelope FROM "{schema}".outbox outgoing
            JOIN {AdmissionLimitTable(fixture, "scheduler_consumer_checkpoint")} checkpoint ON checkpoint.native_xid=outgoing.staged_xid
            WHERE checkpoint.run_id='{runId}'::uuid
            """;
        byte[] bytes = (byte[])(await command.ExecuteScalarAsync())!;
        Assert.IsTrue(MessageWire.TryDecode(bytes, out EncodedMessage? encoded, out _));
        var codec = new ManagementSchedulerOutcomeIntentCodec();
        Assert.IsTrue(codec.TryDecode(encoded!.Envelope.Contract, encoded.Envelope.CopyPayload(), out ManagementSchedulerOutcomeIntent? intent));
        Assert.AreEqual(runId, intent!.RunId);
        return intent;
    }

    private static async Task DeliverRetainedProcessIntents(WorkerSetup worker, string schema,
        IReadOnlyList<ManagementSchedulerRunCapsule> runs, int? expectedMessages = null)
    {
        var codec = new ManagementSchedulerOutcomeIntentCodec();
        var handler = new ManagementSchedulerOutcomeMessageHandler(worker.Clients.Services.GetRequiredService<IManagementSchedulerWorkerClient>(),
            EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName);
        await using RabbitMqMessageFixture broker = await RabbitMqMessageFixture.CreateAsync(withRequests: false,
            transformSnapshot: initial => new(new MessagingOptions(),
                [new MessageRouteDefinition<ManagementSchedulerOutcomeIntent>("events", MessageKind.Event, codec)],
                [new("Messaging", "management")],
                [new MessageSubscriptionDefinition<ManagementSchedulerOutcomeIntent>("A", "management", "events", codec,
                    _ => handler, (_, value, _, _) => ValueTask.FromResult(new CIS.Security.CapabilityTarget(EnvironmentOptions.ApplicationName,
                        EnvironmentOptions.EnvironmentName, SchedulerAuthority.RunResource,
                        SchedulerAuthority.Resource(value.ApplicationId, value.RunId))), [SchedulerAuthority.WorkerLateReport])]),
            configureSecurity: security =>
            {
                SchedulerDeliveryPolicy(security, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    SchedulerAuthority.WorkerLateReport, SchedulerAuthority.RunResource,
                    SchedulerAuthority.Resource(runs[0].ApplicationId, runs[0].RunId));
                foreach (ManagementSchedulerRunCapsule run in runs.Skip(1))
                {
                    security.Grants.Add(new(security.Profiles.Single().Alias, SchedulerAuthority.WorkerLateReport,
                        EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, subject: security.Profiles.Single().IdentityMappings[0].Subject,
                        resourceSelection: CIS.Security.CapabilityResourceSelection.ExactResource,
                        resourceType: SchedulerAuthority.RunResource, resourceIdentifier: SchedulerAuthority.Resource(run.ApplicationId, run.RunId)));
                }
            });
        var store = new PostgreSqlMessagingStore(new()
        {
            Schema = schema
        });
        await using var resources = new MessagingResourceBudget(broker.Snapshot.Settings);
        var outbox = new MessageOutbox(broker.Snapshot, store, resources, broker.Local);
        await using var publisher = new MessageOutboxPublisher(broker.Snapshot, store, worker.Fixture.Transactions,
            broker.Transport, resources, broker.Local);
        await using var dispatcher = new MessageDispatcher(broker.Services, broker.Snapshot, store, worker.Fixture.Transactions,
            resources, broker.Local, new MessageDeliveryDispositionCoordinator(broker.Snapshot, store, worker.Fixture.Transactions, broker.Local));
        var received = new SchedulerDispatchCapture(dispatcher, maximumResults: 32);
        await broker.Transport.StartAsync(received.ReceiveAsync);
        try
        {
            int expected = expectedMessages ?? runs.Count;
            Assert.AreEqual(expected, (await publisher.PumpAsync()).Confirmed);
            for (int index = 0; index < expected; index++)
            {
                MessageDispatchResult dispatch = await received.NextAsync();
                Assert.AreEqual(MessageDispatchOutcome.Handled, dispatch.Outcome, dispatch.SafeCode);
            }
            Assert.AreEqual(0, (await publisher.PumpAsync()).Attempted);
        }
        finally
        {
            await outbox.StopAsync();
        }
    }

    private static async Task<IReadOnlyList<ManagementSchedulerOutcomeIntent>> ReadProcessIntents(ManagementHostFixture fixture,
        string schema, string runId)
    {
        await using DbConnection connection = await fixture.Source.OpenConnectionAsync();
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT envelope FROM \"{schema}\".outbox ORDER BY record_id LIMIT 65";
        await using DbDataReader rows = await command.ExecuteReaderAsync();
        var codec = new ManagementSchedulerOutcomeIntentCodec();
        var intents = new List<ManagementSchedulerOutcomeIntent>();
        while (await rows.ReadAsync())
        {
            Assert.IsTrue(MessageWire.TryDecode(rows.GetFieldValue<byte[]>(0), out EncodedMessage? encoded, out _));
            Assert.IsTrue(codec.TryDecode(encoded!.Envelope.Contract, encoded.Envelope.CopyPayload(), out ManagementSchedulerOutcomeIntent? intent));
            if (intent!.RunId == runId)
            {
                intents.Add(intent);
            }
        }
        return intents;
    }

    private static async Task AssertProcessRegistrationLive(ManagementHostFixture fixture, string registrationId)
    {
        string milliseconds = fixture.Options.Persistence.StaleAfter.TotalMilliseconds.ToString(CultureInfo.InvariantCulture);
        Assert.AreEqual(1L, await AdmissionLimitScalar(fixture, $"""
            SELECT count(*) FROM {AdmissionLimitTable(fixture, "management_registration")}
            WHERE registration_id='{registrationId}'::uuid AND closed_at IS NULL
                AND clock_timestamp()-COALESCE(observation_received_at,registered_at)<=({milliseconds} * interval '1 millisecond')
            """), "The post-cleanup progress case must use the actual still-live original registration.");
    }

    private static async Task AssertContinuousProcessRows(ManagementHostFixture fixture,
        SchedulerProcessResult original, SchedulerProcessResult successor)
    {
        await using DbConnection connection = await fixture.Source.OpenConnectionAsync();
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT process_id,instance_id,artifact,environment,execution_scope,job_id,resource_id,generation,
                build_id,handler_id,contract_name,contract_version,iteration
            FROM {AdmissionLimitTable(fixture, "native_worker_continuous_effect")} ORDER BY artifact
            """;
        await using DbDataReader rows = await command.ExecuteReaderAsync();
        foreach (SchedulerProcessResult expected in new[] { original, successor })
        {
            SchedulerContinuousProcessResult? fact = expected.Continuous;
            Assert.IsNotNull(fact);
            Assert.IsTrue(await rows.ReadAsync());
            Assert.AreEqual(expected.ProcessId, rows.GetInt32(0));
            Assert.AreEqual(expected.InstanceId, rows.GetString(1));
            Assert.AreEqual(expected.Artifact, rows.GetString(2));
            Assert.AreEqual(fact.Environment, rows.GetString(3));
            Assert.AreEqual(fact.ExecutionScope, rows.GetString(4));
            Assert.AreEqual(fact.JobId, rows.GetString(5));
            Assert.AreEqual(fact.ResourceId, rows.GetString(6));
            Assert.AreEqual(long.Parse(fact.Generation, CultureInfo.InvariantCulture), rows.GetInt64(7));
            Assert.AreEqual(fact.Build.BuildId, rows.GetString(8));
            Assert.AreEqual(fact.Build.HandlerId, rows.GetString(9));
            Assert.AreEqual(fact.ExecutionContract.Name, rows.GetString(10));
            Assert.AreEqual(fact.ExecutionContract.Version, rows.GetInt32(11));
            Assert.AreEqual(1, rows.GetInt32(12));
        }
        Assert.IsFalse(await rows.ReadAsync(), "Neither real build may enter another continuous iteration during handoff.");
    }
}
