using CIS.Management;
using CIS.Management.Service.Scheduler;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    [DataRow("failed", false)]
    [DataRow("cancelled", false)]
    [DataRow("failed", true)]
    [DataRow("cancelled", true)]
    public async Task NativeOldNoncommittedSettlementAndProgressPreserveAnAdmittedContinuation(string outcome, bool automaticRetry)
    {
        ManagementSchedulerOptions selected = HistoryCheckpointDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        HistoryPolicyRun run = await PrepareHistoryPolicyRunAsync(fixture, selected,
            automaticRetry ? ManagementSchedulerRetryPolicy.Automatic(2) : ManagementSchedulerRetryPolicy.None);
        ManagementSchedulerAttemptCommand first = HistoryPolicyAttempt(run, "execution", "interrupted-A");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, first)).Disposition);
        await ReportHistoryPolicyAttemptAsync(run, first, new(1, "2", Timestamp(), "entered"));
        await ReportHistoryPolicyAttemptAsync(run, first,
            new(1, "3", Timestamp(), "interrupted", BusinessCompletion: "unknown"));
        Assert.AreEqual("outcomeUnknown", (await ReadHistoryPolicyRunAsync(run)).Run.State);

        // The native caller reports its existing application-owned checkpoint reference.
        // This persistence test does not claim that Management inspected checkpoint SQL.
        ManagementSchedulerAttemptCommand successor = HistoryPolicyAttempt(run, "continuation", "compatible-B", first.AttemptId);
        ManagementSchedulerAttemptAdmission admitted = await AdmitHistoryPolicyAttemptAsync(run, successor);
        Assert.AreEqual("admitted", admitted.Disposition, admitted.ReasonCode);
        ManagementSchedulerRunDetail before = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("admitted", before.Run.State);
        Assert.AreEqual("2", before.Run.AttemptCount);
        ManagementSchedulerAttempt current = before.Attempts.Single(item => item.AttemptId == successor.AttemptId);
        Assert.AreNotEqual(first.Build, current.Build);

        var progress = new ManagementSchedulerProgress("1", "2", "Original committed prefix remains with A");
        await ReportHistoryPolicyAttemptAsync(run, first, new(1, "4", Timestamp(), "progress", Progress: progress));
        ManagementSchedulerRunDetail afterProgress = await ReadHistoryPolicyRunAsync(run);
        AssertHistoryRunUnchanged(before.Run, afterProgress.Run);
        Assert.AreEqual(progress, afterProgress.Attempts.Single(item => item.AttemptId == first.AttemptId).Progress);
        Assert.AreEqual(current, afterProgress.Attempts.Single(item => item.AttemptId == successor.AttemptId));

        var settlement = new ManagementSchedulerAttemptReport(1, "5", Timestamp(), "settled", outcome, "notCommitted", true, true)
        {
            CallbackEntered = true
        };
        await ReportHistoryPolicyAttemptAsync(run, first, settlement);
        ManagementSchedulerRunDetail afterSettlement = await ReadHistoryPolicyRunAsync(run);
        AssertHistoryRunUnchanged(before.Run, afterSettlement.Run, "Only the admitted successor controls ordinary run state and retry timing.");
        Assert.AreEqual(current, afterSettlement.Attempts.Single(item => item.AttemptId == successor.AttemptId));
        ManagementSchedulerAttempt original = afterSettlement.Attempts.Single(item => item.AttemptId == first.AttemptId);
        Assert.AreEqual("settled", original.State);
        Assert.AreEqual("notCommitted", original.BusinessCompletion);
        Assert.AreEqual(outcome, original.BusinessOutcome);
        Assert.IsTrue(original.CallbackSettled);
        Assert.IsTrue(original.CleanupSucceeded);
        Assert.IsTrue(original.CallbackEntered);
        Assert.AreEqual(first.Build, original.Build);
        Assert.AreEqual(first.RegistrationId, original.RegistrationId);
        Assert.AreEqual(1L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual(2L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);
        Assert.AreEqual("replayed", (await ReportHistoryPolicyAttemptAsync(run, first, settlement)).Disposition);
        AssertHistoryRunUnchanged(before.Run, (await ReadHistoryPolicyRunAsync(run)).Run);

        await CompleteHistoryPolicyAttemptAsync(run, successor);
        ManagementSchedulerRunDetail completed = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("succeeded", completed.Run.State);
        Assert.AreEqual("succeeded", completed.Run.BusinessOutcome);
        Assert.AreEqual("2", completed.Run.AttemptCount);
        Assert.IsNull(completed.Run.NextAttemptAtUtc);
        Assert.AreEqual(successor.AttemptId, completed.OriginalEffectProvenance!.AttemptId);
        Assert.AreEqual(successor.Build, completed.OriginalEffectProvenance.Build);
        Assert.AreEqual(completed.Attempts.Single(item => item.AttemptId == successor.AttemptId).Executor,
            completed.OriginalEffectProvenance.Executor);
        Assert.AreEqual(original, completed.Attempts.Single(item => item.AttemptId == first.AttemptId));
        Assert.AreEqual(2L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);
    }

    [TestMethod]
    public async Task NativeOldCommittedOriginalStillResolvesTheRunWithoutBorrowingSuccessorProvenance()
    {
        ManagementSchedulerOptions selected = HistoryCheckpointDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        HistoryPolicyRun run = await PrepareHistoryPolicyRunAsync(fixture, selected, ManagementSchedulerRetryPolicy.None);
        ManagementSchedulerAttemptCommand first = HistoryPolicyAttempt(run, "execution", "committed-original-A");
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, first)).Disposition);
        await ReportHistoryPolicyAttemptAsync(run, first, new(1, "2", Timestamp(), "entered"));
        await ReportHistoryPolicyAttemptAsync(run, first,
            new(1, "3", Timestamp(), "interrupted", BusinessCompletion: "unknown"));
        ManagementSchedulerAttemptCommand successor = HistoryPolicyAttempt(run, "continuation", "different-resolver-B", first.AttemptId);
        Assert.AreEqual("admitted", (await AdmitHistoryPolicyAttemptAsync(run, successor)).Disposition);

        var terminal = new ManagementSchedulerAttemptReport(1, "4", Timestamp(), "settled", "succeeded", "committed", true, true)
        {
            CallbackEntered = true
        };
        await ReportHistoryPolicyAttemptAsync(run, first, terminal);
        ManagementSchedulerRunDetail resolved = await ReadHistoryPolicyRunAsync(run);
        Assert.AreEqual("succeeded", resolved.Run.State);
        Assert.AreEqual("2", resolved.Run.AttemptCount);
        Assert.AreEqual(first.AttemptId, resolved.OriginalEffectProvenance!.AttemptId);
        Assert.AreEqual(first.Build, resolved.OriginalEffectProvenance.Build);
        Assert.AreNotEqual(successor.Build, resolved.OriginalEffectProvenance.Build);
        Assert.AreEqual("replayed", (await ReportHistoryPolicyAttemptAsync(run, first, terminal)).Disposition);
        await ReportHistoryPolicyAttemptAsync(run, successor,
            new(1, "2", Timestamp(), "settled", "failed", "notCommitted", true, true)
            {
                CallbackEntered = false
            });
        ManagementSchedulerRunDetail settled = await ReadHistoryPolicyRunAsync(run);
        AssertHistoryRunUnchanged(resolved.Run, settled.Run);
        Assert.AreEqual(resolved.OriginalEffectProvenance, settled.OriginalEffectProvenance);
        Assert.IsTrue(settled.Attempts.All(item => item.CallbackSettled == true && item.CleanupSucceeded == true));
        Assert.AreEqual(1L, await HistoryPolicyEnteredStartsAsync(fixture, run));
        Assert.AreEqual(run.Charge, (await AdmissionLimitCatalog(run.Setup, selected)).UsedBytes);
    }
}
