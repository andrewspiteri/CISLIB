using System.Text;
using CIS.CommonTesting;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Management;
using CIS.Messaging;
using CIS.Security;
using CIS.Tests.UnitTests.Jobs.Scheduled;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport;

namespace CIS.Tests.UnitTests.Management;

public sealed partial class ManagementSchedulerWorkerTests
{
    [TestMethod]
    public async Task ConfirmedNoEntrySettlementsReleaseUnknownAdmissionRetentionAndRestoreReadiness()
    {
        await using var fixture = new Fixture(nativeAuthority: true);
        IReadOnlyList<ManagementSchedulerJobAttemptEntry> originals = await RetainUnknownAdmissionsAsync(fixture, 100);
        Assert.HasCount(100, originals);
        Assert.AreEqual(100, originals.Select(entry => entry.AttemptId).Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(100, originals.Select(entry => entry.AdmissionCommand!.AcquisitionId).Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(0, fixture.Jobs.Calls);
        Assert.IsFalse(fixture.Worker.IsReady);

        foreach (ManagementSchedulerJobAttemptEntry entry in originals)
        {
            await ConfirmOriginalNoEntrySettlementAsync(fixture, entry);
        }
        Assert.IsTrue(originals.All(entry => !entry.HasUnconfirmedAdmission && !entry.HasUnconfirmedReports));
        Assert.HasCount(100, fixture.Worker.CaptureUnconfirmedAttempts(), "Confirmation does not bypass bounded worker cleanup.");
        for (int remaining = 99; remaining >= 0; remaining--)
        {
            Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
            Assert.HasCount(remaining, fixture.Worker.CaptureUnconfirmedAttempts(), "One original handle is examined per wake.");
        }
        Assert.IsFalse(fixture.Worker.IsReady, "Releasing retained capacity must not manufacture a new control reconciliation.");
        Assert.IsTrue(await fixture.Worker.ReconcileAsync(Confirmation()));
        Assert.IsTrue(fixture.Worker.IsReady,
            "All original no-entry settlements were acknowledged, but 100 handles still block admission.");
        Assert.AreEqual(0, fixture.Jobs.Calls);
        Assert.IsTrue(fixture.Jobs.Leases.All(lease => lease.State == CoordinationLeaseState.Released));
    }

    [TestMethod]
    public async Task MissingResponsibilitiesAndConnectionRecoveryCannotDiscardUnresolvedOriginalAdmissions()
    {
        await using var fixture = new Fixture(nativeAuthority: true);
        IReadOnlyList<ManagementSchedulerJobAttemptEntry> originals = await RetainUnknownAdmissionsAsync(fixture, 2);
        await ConfirmOriginalNoEntrySettlementAsync(fixture, originals[0]);
        fixture.Admission.Set(new(ManagedWorkAdmissionState.ContinuingOnly, false, 2));
        for (int wake = 0; wake < 4; wake++)
        {
            Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
        }
        CollectionAssert.AreEqual(new[] { originals[1] }, fixture.Worker.CaptureUnconfirmedAttempts().ToArray());
        Assert.IsTrue(originals[1].HasUnconfirmedAdmission);
        Assert.IsNull(originals[1].SettlementReport);
        Assert.IsTrue(await fixture.Worker.ReconcileAsync(Confirmation()));
        Assert.HasCount(1, fixture.Worker.CaptureUnconfirmedAttempts(), "An empty authoritative responsibility page is not no-entry settlement evidence.");
        Assert.AreEqual("unavailable", fixture.Worker.CaptureCapabilities().Single().Availability);
        Assert.IsFalse(fixture.Admission.TryAdmit());
        Assert.AreEqual(0, fixture.Jobs.Calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConfirmedNoEntryCleanupPreservesClosedAndStoppingReadinessGates(bool stopping)
    {
        await using var fixture = new Fixture(nativeAuthority: true);
        ManagementSchedulerJobAttemptEntry original = (await RetainUnknownAdmissionsAsync(fixture, 1)).Single();
        await fixture.Worker.OnErrorAsync(new InvalidOperationException("Expected reconciliation failure."));
        fixture.Admission.Set(new(ManagedWorkAdmissionState.ContinuingOnly, false, 2));
        await ConfirmOriginalNoEntrySettlementAsync(fixture, original);
        if (stopping)
        {
            fixture.Worker.BeginStopping();
        }
        Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
        Assert.IsFalse(fixture.Worker.IsReady);
        Assert.IsFalse(fixture.Admission.TryAdmit());
        Assert.AreEqual("unavailable", fixture.Worker.CaptureCapabilities().Single().Availability);
        fixture.Observations.Read = (_, _) => Failure<ManagementPage<ManagementSchedulerRun>>();
        Assert.IsFalse(await fixture.Worker.ReconcileAsync(Confirmation()));
        Assert.IsFalse(fixture.Worker.IsReady);
        Assert.AreEqual(stopping, fixture.Worker.CaptureStatus().IsStopping);
        Assert.AreEqual(0, fixture.Jobs.Calls);
    }

    [TestMethod]
    [DataRow("registration")]
    [DataRow("stream")]
    [DataRow("submitted-sequence")]
    [DataRow("accepted-sequence")]
    [DataRow("disposition")]
    [DataRow("unavailable")]
    public async Task OnlyAnAcknowledgedOriginalNoEntrySettlementReleasesUncertaintyWithoutReusingAdmission(string invalid)
    {
        await using var fixture = new Fixture();
        fixture.Source.RebindRegistration(Registration);
        AdmittedJobRun run = fixture.Source.CreateRun(fixture.Capsule, fixture.Key);
        ManagementSchedulerJobAttemptEntry entry = fixture.Source.GetAttempt(run);
        JobHandlerBinding binding = fixture.Jobs.Runtime.Catalog.Find(run.ExecutionScope, run.JobId)!;
        using ServiceProvider services = new ServiceCollection().AddSingleton<ICallerContextAccessor>(
            new DeliveryUnitAuthority(fixture.Capsule.ExecutionIdentity)).BuildServiceProvider();
        await using ManualCoordinationLease lease = fixture.Jobs.NewLease(new(run.ExecutionScope, run.JobId, run.ResourceId));
        var execution = new JobExecutionContext(binding.Definition, run.ResourceId, lease, services, run.Settings, run);
        var context = new JobAttemptEntryContext(run, execution, binding.HandlerType, binding.ExecutionContract!);
        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.AdmitAttempt, Failure<ManagementSchedulerAttemptAdmission>());
        Assert.AreEqual(JobAttemptAdmissionDisposition.Unknown, (await entry.AdmitAsync(context)).Disposition);
        ManagementSchedulerAttemptCommand originalCommand = entry.AdmissionCommand!;

        var receipt = new ManagementReportReceipt(Registration, "scheduler-attempt", "3", "3", "accepted", Time);
        ManagementReportReceipt wrong = invalid switch
        {
            "registration" => receipt with { RegistrationId = Guid.NewGuid().ToString("D") },
            "stream" => receipt with { Stream = "inventory" },
            "submitted-sequence" => receipt with { SubmittedSequence = "2" },
            "accepted-sequence" => receipt with { AcceptedSequence = "2" },
            "disposition" => receipt with { Disposition = "ignored" },
            _ => receipt
        };
        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt, invalid == "unavailable"
            ? Failure<ManagementReportReceipt>() : Success(wrong));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => entry.SettledAsync(new(ScheduledJobOutcome.Deferred), false, true).AsTask());
        Assert.IsTrue(entry.HasUnconfirmedAdmission);
        Assert.IsTrue(entry.HasUnconfirmedReports);
        Assert.IsNull(entry.EnteredReport);

        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt, Success(receipt with
        {
            Disposition = "replayed"
        }));
        await entry.FlushReportsAsync();
        Assert.IsFalse(entry.HasUnconfirmedAdmission);
        Assert.IsFalse(entry.HasUnconfirmedReports);
        Assert.AreSame(originalCommand, entry.AdmissionCommand);
        Assert.AreEqual(originalCommand.AttemptId, entry.AttemptId);
        Assert.IsFalse(entry.SettlementReport!.CallbackEntered);
        Assert.AreEqual("notCommitted", entry.SettlementReport.BusinessCompletion);
        Assert.IsNull(execution.CallbackEnteredAtUtc);

        long calls = fixture.Client.TotalCalls;
        await entry.FlushReportsAsync();
        JobAttemptAdmission repeated = await entry.AdmitAsync(context);
        Assert.AreEqual(JobAttemptAdmissionDisposition.Refused, repeated.Disposition);
        Assert.AreEqual("management.scheduler.attempt_already_used", repeated.ReasonCode);
        Assert.AreEqual(calls, fixture.Client.TotalCalls, "Resolving the original responsibility grants neither a remote admission retry nor a callback.");
        Assert.AreEqual(0, fixture.Jobs.Calls);
    }

    private static async Task<IReadOnlyList<ManagementSchedulerJobAttemptEntry>> RetainUnknownAdmissionsAsync(Fixture fixture, int count)
    {
        Assert.IsTrue(await fixture.Worker.ReconcileAsync(Confirmation()));
        fixture.Ready();
        await fixture.Jobs.Runtime.StartAsync();
        ManagementSchedulerRun current = fixture.Run("pending");
        fixture.Observations.Read = (_, page) => Success(new ManagementPage<ManagementSchedulerRun>(page?.PageSize == 1 ? [] : [current]));
        fixture.Observations.Report = (_, _) => Success(current);
        for (int number = 0; number < count; number++)
        {
            string id = Guid.NewGuid().ToString("D");
            var operation = new MessageOperationReference("Dormancy", "original-business-scope", "original-" + id);
            EncodedMessage message = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Command, ScheduledDispatcherFixture.Contract,
                "reported-source", "reported-environment", DateTimeOffset.UtcNow, "7"u8.ToArray(), operation: operation));
            ManagementSchedulerRunCapsule capsule = fixture.Capsule with
            {
                RunId = id,
                OriginalOperation = operation,
                InputEnvelopeJson = Encoding.UTF8.GetString(message.CopyBytes())
            };
            current = fixture.Run("pending") with
            {
                RunId = id
            };
            fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.GetRunCapsule, Success(capsule));
            fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.AdmitAttempt, Failure<ManagementSchedulerAttemptAdmission>());
            Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
            Assert.HasCount(number + 1, fixture.Worker.CaptureUnconfirmedAttempts());
        }
        fixture.Observations.Read = (_, _) => Success(new ManagementPage<ManagementSchedulerRun>([]));
        IReadOnlyList<ManagementSchedulerJobAttemptEntry> retained = fixture.Worker.CaptureUnconfirmedAttempts();
        Assert.IsTrue(retained.All(entry => entry.HasUnconfirmedAdmission && entry.AdmissionCommand is not null && entry.EnteredReport is null));
        Assert.AreEqual(0, fixture.Jobs.Calls);
        return retained;
    }

    private static async Task ConfirmOriginalNoEntrySettlementAsync(Fixture fixture, ManagementSchedulerJobAttemptEntry entry)
    {
        fixture.Client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            Success(new ManagementReportReceipt(entry.RegistrationId, "scheduler-attempt", "3", "3", "accepted", Time)));
        await entry.SettledAsync(new(ScheduledJobOutcome.Deferred), false, true);
    }
}
