using System.Globalization;
using System.Net;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(true, 2)]
    [DataRow(true, 3)]
    public async Task NativeUnknownEntrySettlementConsumesTheCapturedRetryAllowance(bool automatic, int maximum)
    {
        ManagementSchedulerOptions selected = HistoryCheckpointDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        ManagementSchedulerRetryPolicy retry = automatic ? ManagementSchedulerRetryPolicy.Automatic(maximum) : ManagementSchedulerRetryPolicy.None;
        HistoryPolicyRun run = await PrepareHistoryPolicyRunAsync(fixture, selected, retry);

        for (int number = 1; number <= maximum; number++)
        {
            ManagementSchedulerAttemptCommand attempt = HistoryPolicyAttempt(run, "execution", "unknown-" + number);
            ManagementSchedulerAttemptAdmission admitted = await AdmitHistoryPolicyAttemptAsync(run, attempt);
            Assert.AreEqual("admitted", admitted.Disposition, admitted.ReasonCode);
            var report = new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled", "failed", "notCommitted", true, true);
            ManagementReportReceipt accepted = await ReportHistoryPolicyAttemptAsync(run, attempt, report);
            ManagementSchedulerRunDetail retained = await ReadHistoryPolicyRunAsync(run);
            ManagementSchedulerAttempt original = retained.Attempts.Single(item => item.AttemptId == attempt.AttemptId);
            Assert.IsNull(original.CallbackEntered);
            Assert.IsNull(original.EnteredAtUtc);
            Assert.AreEqual("notCommitted", original.BusinessCompletion, "Unknown callback entry does not erase known transaction completion.");
            Assert.AreEqual(0L, await HistoryPolicyEnteredStartsAsync(fixture, run));
            Assert.AreEqual((long)number, await Rows(fixture, "scheduler_attempt"));
            Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);

            ManagementReportReceipt replay = await ReportHistoryPolicyAttemptAsync(run, attempt, report);
            Assert.AreEqual("replayed", replay.Disposition);
            AssertHistoryRunUnchanged(retained.Run, (await ReadHistoryPolicyRunAsync(run)).Run);
            Assert.AreEqual(0L, await HistoryPolicyEnteredStartsAsync(fixture, run));
            if (number < maximum)
            {
                Assert.AreEqual("retryPending", retained.Run.State);
                Assert.IsNotNull(retained.Run.NextAttemptAtUtc);
                DateTimeOffset due = DateTimeOffset.Parse(retained.Run.NextAttemptAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                DateTimeOffset received = DateTimeOffset.Parse(accepted.ReceivedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                Assert.AreEqual(TimeSpan.FromMilliseconds(PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, number)), due - received,
                    "Omitted entry telemetry must not reset the captured backoff progression.");
                ManagementSchedulerAttemptAdmission early = await AdmitHistoryPolicyAttemptAsync(run,
                    HistoryPolicyAttempt(run, "execution", "premature-" + number));
                Assert.AreEqual("deferred", early.Disposition);
                Assert.AreEqual("management.scheduler.retry_not_due", early.ReasonCode);
                await WaitForHistoryPolicyRetryAsync(retained.Run);
            }
            else
            {
                Assert.AreEqual("failed", retained.Run.State);
                Assert.IsNull(retained.Run.NextAttemptAtUtc);
                ManagementSchedulerAttemptAdmission refused = await AdmitHistoryPolicyAttemptAsync(run,
                    HistoryPolicyAttempt(run, "execution", "beyond-captured-limit"));
                Assert.AreEqual("deferred", refused.Disposition);
                Assert.AreEqual("management.scheduler.run_not_ready", refused.ReasonCode);
                AssertHistoryRunUnchanged(retained.Run, (await ReadHistoryPolicyRunAsync(run)).Run);
                Assert.AreEqual((long)maximum, await Rows(fixture, "scheduler_attempt"));
                var clarified = report with
                {
                    Sequence = "3",
                    ObservedAtUtc = Timestamp(),
                    CallbackEntered = false
                };
                await ReportHistoryPolicyAttemptAsync(run, attempt, clarified);
                AssertHistoryRunUnchanged(retained.Run, (await ReadHistoryPolicyRunAsync(run)).Run,
                    "Resolving an original no-entry reservation cannot reopen its completed logical run.");
                Assert.AreEqual("replayed", (await ReportHistoryPolicyAttemptAsync(run, attempt, clarified)).Disposition);
                Assert.AreEqual(0L, await HistoryPolicyEnteredStartsAsync(fixture, run));
            }
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task NativeLateEntryClarificationTransfersItsReservationOnceWithoutChangingSuccessorState(bool entered, bool successorCompleted)
    {
        ManagementSchedulerOptions selected = HistoryCheckpointDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        HistoryPolicyRun run = await PrepareHistoryPolicyRunAsync(fixture, selected, ManagementSchedulerRetryPolicy.Automatic(3));
        ManagementSchedulerAttemptCommand first = HistoryPolicyAttempt(run, "execution", "unobserved-original");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, first)).Disposition);
        var uncertain = new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled", "failed", "notCommitted", true, true);
        await ReportHistoryPolicyAttemptAsync(run, first, uncertain);
        await WaitForHistoryPolicyRetryAsync((await ReadHistoryPolicyRunAsync(run)).Run);
        ManagementSchedulerAttemptCommand successor = HistoryPolicyAttempt(run, "execution", "current-successor");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, successor)).Disposition);
        if (successorCompleted)
        {
            await CompleteHistoryPolicyAttemptAsync(run, successor);
        }
        ManagementSchedulerRunDetail before = await ReadHistoryPolicyRunAsync(run);
        long starts = await HistoryPolicyEnteredStartsAsync(fixture, run);
        var clarification = uncertain with
        {
            Sequence = "3",
            ObservedAtUtc = Timestamp(),
            CallbackEntered = entered
        };
        await ReportHistoryPolicyAttemptAsync(run, first, clarification);
        ManagementSchedulerRunDetail clarified = await ReadHistoryPolicyRunAsync(run);
        AssertHistoryRunUnchanged(before.Run, clarified.Run);
        Assert.AreEqual(before.Attempts.Single(item => item.AttemptId == successor.AttemptId),
            clarified.Attempts.Single(item => item.AttemptId == successor.AttemptId));
        ManagementSchedulerAttempt original = clarified.Attempts.Single(item => item.AttemptId == first.AttemptId);
        Assert.AreEqual(entered, original.CallbackEntered);
        Assert.IsNull(original.EnteredAtUtc, "Entry knowledge does not manufacture an invocation timestamp.");
        Assert.AreEqual("notCommitted", original.BusinessCompletion);
        Assert.AreEqual(starts + (entered ? 1L : 0L), await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);
        ManagementReportReceipt replay = await ReportHistoryPolicyAttemptAsync(run, first, clarification);
        Assert.AreEqual("replayed", replay.Disposition);
        Assert.AreEqual(starts + (entered ? 1L : 0L), await HistoryPolicyEnteredStartsAsync(fixture, run));
        AssertHistoryRunUnchanged(clarified.Run, (await ReadHistoryPolicyRunAsync(run)).Run);

        using (HttpResponseMessage contradicted = await HistoryRequest(run.Worker, HttpMethod.Put,
            run.Path + "/attempts/" + first.AttemptId + "/report", clarification with
            {
                Sequence = "4",
                ObservedAtUtc = Timestamp(),
                CallbackEntered = !entered
            }))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, contradicted.StatusCode);
        }
        if (!successorCompleted)
        {
            await CompleteHistoryPolicyAttemptAsync(run, successor);
        }
        ManagementSchedulerRunDetail completed = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("succeeded", completed.Run.State);
        Assert.AreEqual(successor.AttemptId, completed.OriginalEffectProvenance!.AttemptId);
        Assert.AreEqual(successor.Build, completed.OriginalEffectProvenance.Build);
        Assert.AreEqual(entered ? 2L : 1L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual("replayed", (await ReportHistoryPolicyAttemptAsync(run, first, clarification)).Disposition);
        AssertHistoryRunUnchanged(completed.Run, (await ReadHistoryPolicyRunAsync(run)).Run);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NativeCurrentNoEntryClarificationResolvesUnknownWithoutReschedulingAnExistingRetry(bool alreadyRetryPending)
    {
        ManagementSchedulerOptions selected = HistoryCheckpointDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        HistoryPolicyRun run = await PrepareHistoryPolicyRunAsync(fixture, selected,
            alreadyRetryPending ? ManagementSchedulerRetryPolicy.Automatic(2) : ManagementSchedulerRetryPolicy.None);
        ManagementSchedulerAttemptCommand first = HistoryPolicyAttempt(run, "execution", "current-entry-unknown");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, first)).Disposition);
        var uncertain = new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled",
            alreadyRetryPending ? "failed" : "deferred", alreadyRetryPending ? "notCommitted" : "unknown", true, true);
        await ReportHistoryPolicyAttemptAsync(run, first, uncertain);
        ManagementSchedulerRunDetail before = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual(alreadyRetryPending ? "retryPending" : "outcomeUnknown", before.Run.State);
        var clarified = uncertain with
        {
            Sequence = "3",
            ObservedAtUtc = Timestamp(),
            BusinessOutcome = "deferred",
            BusinessCompletion = "notCommitted",
            CallbackEntered = false
        };
        await ReportHistoryPolicyAttemptAsync(run, first, clarified);
        ManagementSchedulerRunDetail after = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("retryPending", after.Run.State);
        Assert.IsNotNull(after.Run.NextAttemptAtUtc);
        Assert.IsFalse(after.Attempts.Single().CallbackEntered);
        Assert.AreEqual("notCommitted", after.Attempts.Single().BusinessCompletion);
        Assert.AreEqual(alreadyRetryPending ? "failed" : "deferred", after.Attempts.Single().BusinessOutcome);
        if (alreadyRetryPending)
        {
            AssertHistoryRunUnchanged(before.Run, after.Run, "Resolving omitted entry telemetry cannot restart an existing retry delay.");
        }
        Assert.AreEqual(0L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);
        Assert.AreEqual("replayed", (await ReportHistoryPolicyAttemptAsync(run, first, clarified)).Disposition);
        AssertHistoryRunUnchanged(after.Run, (await ReadHistoryPolicyRunAsync(run)).Run);
        await WaitForHistoryPolicyRetryAsync(after.Run);
        ManagementSchedulerAttemptCommand successor = HistoryPolicyAttempt(run, "execution", "resolved-first-business-entry");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, successor)).Disposition);
        await CompleteHistoryPolicyAttemptAsync(run, successor);
        ManagementSchedulerRunDetail completed = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("succeeded", completed.Run.State);
        Assert.AreEqual(successor.AttemptId, completed.OriginalEffectProvenance!.AttemptId);
        Assert.AreEqual(1L, await HistoryPolicyEnteredStartsAsync(fixture, run));
    }

    [TestMethod]
    public async Task NativeConfirmedNoEntryDeferralRetainsItsExemptionWhenAutomaticRetryIsDisabled()
    {
        ManagementSchedulerOptions selected = HistoryCheckpointDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        HistoryPolicyRun run = await PrepareHistoryPolicyRunAsync(fixture, selected, ManagementSchedulerRetryPolicy.None);
        ManagementSchedulerAttemptCommand first = HistoryPolicyAttempt(run, "execution", "confirmed-no-entry");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, first)).Disposition);
        var noEntry = new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled", "deferred", "notCommitted", true, true)
        {
            CallbackEntered = false
        };
        await ReportHistoryPolicyAttemptAsync(run, first, noEntry);
        ManagementSchedulerRunDetail retained = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("retryPending", retained.Run.State);
        Assert.IsFalse(retained.Attempts.Single().CallbackEntered);
        Assert.AreEqual(0L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual("replayed", (await ReportHistoryPolicyAttemptAsync(run, first, noEntry)).Disposition);
        AssertHistoryRunUnchanged(retained.Run, (await ReadHistoryPolicyRunAsync(run)).Run);
        await WaitForHistoryPolicyRetryAsync(retained.Run);
        ManagementSchedulerAttemptCommand successor = HistoryPolicyAttempt(run, "execution", "first-business-entry");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, successor)).Disposition);
        await CompleteHistoryPolicyAttemptAsync(run, successor);
        Assert.AreEqual("succeeded", (await ReadHistoryPolicyRunAsync(run)).Run.State);
        Assert.AreEqual(1L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);
    }

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(true, 2)]
    public async Task NativeUnresolvedStartsConsumeTheCapturedExecutionAllowanceAfterANoEntryContinuation(bool automatic, int maximum)
    {
        ManagementSchedulerOptions selected = HistoryCheckpointDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        ManagementSchedulerRetryPolicy retry = automatic ? ManagementSchedulerRetryPolicy.Automatic(maximum) : ManagementSchedulerRetryPolicy.None;
        HistoryPolicyRun run = await PrepareHistoryPolicyRunAsync(fixture, selected, retry);
        var unresolved = new List<ManagementSchedulerAttemptCommand>();
        ManagementSchedulerAttemptCommand first = HistoryPolicyAttempt(run, "execution", "unresolved-original");
        for (int number = 1; number <= maximum; number++)
        {
            ManagementSchedulerAttemptCommand attempt = number == 1 ? first
                : HistoryPolicyAttempt(run, "continuation", "unresolved-prefix-" + number, first.AttemptId);
            Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, attempt)).Disposition);
            await ReportHistoryPolicyAttemptAsync(run, attempt,
                new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "interrupted", BusinessCompletion: "unknown"));
            unresolved.Add(attempt);
        }
        ManagementSchedulerAttemptCommand noEntry = HistoryPolicyAttempt(run, "continuation", "no-entry-continuation", first.AttemptId);
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, noEntry)).Disposition,
            "Explicit compatible checkpoint continuation retains its separate global allowance.");
        await ReportHistoryPolicyAttemptAsync(run, noEntry,
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled", "deferred", "notCommitted", true, true)
            {
                CallbackEntered = false
            });
        ManagementSchedulerRunDetail waiting = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("retryPending", waiting.Run.State);
        await WaitForHistoryPolicyRetryAsync(waiting.Run);
        ManagementSchedulerAttemptCommand next = HistoryPolicyAttempt(run, "execution", "new-execution-after-deferral");
        ManagementSchedulerAttemptAdmission blocked = await AdmitHistoryPolicyAttemptAsync(run, next);
        Assert.AreEqual("deferred", blocked.Disposition);
        Assert.AreEqual("management.scheduler.capacity_exceeded", blocked.ReasonCode);
        Assert.AreEqual((long)maximum + 1, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(0L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        AssertHistoryRunUnchanged(waiting.Run, (await ReadHistoryPolicyRunAsync(run)).Run);

        foreach (ManagementSchedulerAttemptCommand original in unresolved)
        {
            var clarified = new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "settled", "deferred", "notCommitted", true, true)
            {
                CallbackEntered = false
            };
            await ReportHistoryPolicyAttemptAsync(run, original, clarified);
            Assert.AreEqual("replayed", (await ReportHistoryPolicyAttemptAsync(run, original, clarified)).Disposition);
            AssertHistoryRunUnchanged(waiting.Run, (await ReadHistoryPolicyRunAsync(run)).Run);
        }
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, next)).Disposition,
            "Only authoritative original no-entry observations release the reserved execution allowance.");
        Assert.AreEqual(0L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);
    }

    private static ManagementSchedulerOptions HistoryCheckpointDeployment()
    {
        ManagementSchedulerOptions original = Deployment();
        ManagementCapabilityDefinition job = original.Definitions.Single(item => item.Key == JobKey);
        ManagementJobExecutionSupport support = job.ExecutionSupport!;
        var updated = new ManagementCapabilityDefinition(job.Key, job.DisplayName, job.SupportedOperations,
            job.Description, job.CategoryId, job.ConfigurationContract, job.InputContract, job.InputShape,
            executionSupport: new(support.CurrentContract, support.SupportedStarts, support.SupportedRecoveries,
                new MessageContract("history.checkpoint", 1), support.OperationName));
        return new(original.Definitions.Select(item => item.Key == job.Key ? updated : item).ToArray(),
            original.QuotaBytes, original.WorkloadBindings);
    }

    private static async Task<HistoryPolicyRun> PrepareHistoryPolicyRunAsync(ManagementHostFixture fixture,
        ManagementSchedulerOptions selected, ManagementSchedulerRetryPolicy retry)
    {
        AdmissionSetup setup = await Prepare(fixture, selected);
        string taskId = Guid.NewGuid().ToString("D");
        var draft = new ManagementSchedulerTaskDraft("Captured entry knowledge and attempt authority", new(fixture.ApplicationB, setup.TriggerId), JobKey,
            new("constant", "customer-set"), [new("/Value", "field", SourcePath: "/Value")], setup.JobSettings, setup.TriggerSettings,
            Retry: retry, Enabled: true);
        ManagementStoreResult<ManagementSchedulerTaskPreview> preview = await setup.Store.PreviewSchedulerTaskAsync(fixture.ApplicationA,
            new(1, draft), selected, CancellationToken.None);
        Assert.IsTrue(preview.IsKnownCommitted, preview.Code);
        Assert.IsTrue(preview.Value!.Valid);
        await Effect(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
            new(fixture.ApplicationA, "*", true, new(1, taskId, draft, "Capture exact retry policy", preview.Value.TriggerETag, preview.Value.DraftDigest)),
            Editor, selected, CancellationToken.None));
        ManagementSchedulerTask task = (await setup.Store.ReadSchedulerTaskAsync(fixture.ApplicationA, taskId, CancellationToken.None)).Value!;
        await Effect(fixture, context => setup.Store.ChangeSchedulerTaskStateAsync(context,
            new(fixture.ApplicationA, taskId, task.ETag, new(1, "activate", "Activate captured policy")), Editor, selected, CancellationToken.None));
        using (HttpResponseMessage submitted = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"entry knowledge\"}")))
        {
            await Receipt(submitted);
        }
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        string registration = await HistoryRegistration(fixture, "workload-a");
        await HistoryStoreReplica(fixture);
        return new(setup, capsule, fixture.Client("workload-a", 2), fixture.Client("operator-a", 2), registration,
            "applications/" + fixture.ApplicationA + "/scheduler/runs/" + capsule.RunId,
            (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
    }

    private static ManagementSchedulerAttemptCommand HistoryPolicyAttempt(HistoryPolicyRun run, string role, string build,
        string? predecessor = null)
        => new(1, Guid.NewGuid().ToString("D"), run.Registration, role, run.Capsule.ExecutionContract,
            new("1.0.0", "observed-" + build, "handler-" + build), "1", Guid.NewGuid().ToString("D"))
        {
            Checkpoint = predecessor is null ? null : new(run.Capsule.RunId, run.Capsule.OriginalOperation,
                run.Capsule.CheckpointContract!, predecessor, "committed-prefix", new string('a', 64))
        };

    private static Task<ManagementSchedulerAttemptAdmission> AdmitHistoryPolicyAttemptAsync(HistoryPolicyRun run,
        ManagementSchedulerAttemptCommand command)
        => HistorySend<ManagementSchedulerAttemptAdmission>(run.Worker, HttpMethod.Post, run.Path + "/attempts", command);

    private static Task<ManagementReportReceipt> ReportHistoryPolicyAttemptAsync(HistoryPolicyRun run,
        ManagementSchedulerAttemptCommand command, ManagementSchedulerAttemptReport report)
        => HistorySend<ManagementReportReceipt>(run.Worker, HttpMethod.Put, run.Path + "/attempts/" + command.AttemptId + "/report", report);

    private static Task<ManagementSchedulerRunDetail> ReadHistoryPolicyRunAsync(HistoryPolicyRun run)
        => HistoryGet<ManagementSchedulerRunDetail>(run.Reader, run.Path);

    private static void AssertHistoryRunUnchanged(ManagementSchedulerRun expected, ManagementSchedulerRun actual, string? message = null)
    {
        // The response owns detached action collections. Compare every wire value,
        // including those actions, instead of their collection object references.
        CollectionAssert.AreEqual(ManagementSchedulerWire.EncodeResponse(expected), ManagementSchedulerWire.EncodeResponse(actual), message);
    }

    private static async Task CompleteHistoryPolicyAttemptAsync(HistoryPolicyRun run, ManagementSchedulerAttemptCommand attempt)
    {
        await ReportHistoryPolicyAttemptAsync(run, attempt, new(1, "2", Timestamp(), "entered"));
        await ReportHistoryPolicyAttemptAsync(run, attempt, new(1, "3", Timestamp(), "settled", "succeeded", "committed", true, true)
        {
            CallbackEntered = true
        });
    }

    private static Task<long> HistoryPolicyEnteredStartsAsync(ManagementHostFixture fixture, HistoryPolicyRun run)
        => AdmissionLimitScalar(fixture,
            $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{run.Capsule.RunId}'::uuid");

    private static async Task WaitForHistoryPolicyRetryAsync(ManagementSchedulerRun run)
    {
        Assert.IsNotNull(run.NextAttemptAtUtc);
        DateTimeOffset due = DateTimeOffset.Parse(run.NextAttemptAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        TimeSpan remaining = due - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(50);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining);
        }
    }

    private sealed record HistoryPolicyRun(AdmissionSetup Setup, ManagementSchedulerRunCapsule Capsule, HttpClient Worker,
        HttpClient Reader, string Registration, string Path, long Charge);
}
