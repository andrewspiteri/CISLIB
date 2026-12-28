using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CIS.Configuration;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Jobs.Scheduled;

public sealed partial class ScheduledJobDispatcherTests
{
    [TestMethod]
    public async Task DurableAdmissionCapturesOneActualHandlerAfterAcquisitionScopeDisposalAndObservesOnlyActualEntry()
    {
        var entry = new ControlledJobAttemptEntry();
        await using var fixture = new ScheduledDispatcherFixture(configureBinding: AttemptBinding);
        entry.Admit = context =>
        {
            Assert.AreEqual(1, fixture.HandlerConstructions);
            CollectionAssert.AreEqual(new[] { 1 }, fixture.DisposedScopes.ToArray());
            Assert.AreEqual("ScheduledHandler", context.HandlerType.Name);
            Assert.AreEqual(CoordinationLeaseState.Owned, context.Execution.Lease.State);
            Assert.AreSame(context.Run.Operation, context.Execution.AdmittedRun!.Operation);
            Assert.AreEqual(0, fixture.Calls);
            return ValueTask.FromResult(new JobAttemptAdmission(JobAttemptAdmissionDisposition.Admitted, entry));
        };
        var publication = fixture.Hold();
        var callback = fixture.Hold(new ScheduledJobResult(ScheduledJobOutcome.Completed));
        entry.Entered = () =>
        {
            Assert.AreEqual(1, fixture.Calls, "Entry is observed after actual callback invocation, without awaiting publication first.");
            return new(publication.Task);
        };
        entry.Settled = (_, entered, cleaned) =>
        {
            Assert.IsTrue(entered && cleaned);
            CollectionAssert.AreEqual(new[] { 1, 2 }, fixture.DisposedScopes.ToArray());
            return ValueTask.CompletedTask;
        };
        fixture.Handler = (_, _, _) => callback.Task;
        await fixture.Runtime.StartAsync();

        Task<ScheduledJobResult> running = fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry));
        await fixture.CallbackStarted.Task.WaitAsync(Deadline);
        await entry.EnteredStarted.Task.WaitAsync(Deadline);
        Assert.IsFalse(running.IsCompleted);
        Assert.AreEqual(1, fixture.HandlerConstructions);
        callback.SetResult(new(ScheduledJobOutcome.Completed));
        Assert.IsFalse(running.IsCompleted, "Owned observation work is joined rather than abandoned.");
        publication.SetResult();

        Assert.AreEqual(ScheduledJobOutcome.Completed, (await running.WaitAsync(Deadline)).Outcome);
        Assert.AreEqual(1, entry.Settlements);
        Assert.AreEqual(1, fixture.HandlerConstructions);
    }

    [TestMethod]
    [DataRow(JobAttemptAdmissionDisposition.Refused, ScheduledJobOutcome.Deferred)]
    [DataRow(JobAttemptAdmissionDisposition.Unknown, ScheduledJobOutcome.Indeterminate)]
    public async Task UnestablishedDurableAdmissionNeverInvokesOrInventsEntry(JobAttemptAdmissionDisposition decision,
        ScheduledJobOutcome expected)
    {
        var entry = new ControlledJobAttemptEntry { Admit = _ => ValueTask.FromResult(new JobAttemptAdmission(decision)) };
        await using var fixture = new ScheduledDispatcherFixture(configureBinding: AttemptBinding);
        await fixture.Runtime.StartAsync();

        Assert.AreEqual(expected, (await fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry))).Outcome);
        Assert.AreEqual(0, fixture.Calls);
        Assert.AreEqual(0, entry.Entries);
        Assert.AreEqual(0, entry.Settlements);
        Assert.AreEqual(CoordinationLeaseState.Released, fixture.Leases.Single().State);
    }

    [TestMethod]
    [DataRow("disable", ScheduledJobOutcome.Deferred)]
    [DataRow("authorization", ScheduledJobOutcome.Unauthorized)]
    [DataRow("cancel", ScheduledJobOutcome.Cancelled)]
    [DataRow("lease", ScheduledJobOutcome.OwnershipLost)]
    [DataRow("drain", ScheduledJobOutcome.Deferred)]
    public async Task HeldDurableAdmissionCannotCarryOldPermissionAcrossTheFinalNativeAndLocalGates(string closing,
        ScheduledJobOutcome expected)
    {
        var entry = new ControlledJobAttemptEntry();
        await using var fixture = new ScheduledDispatcherFixture(configureBinding: AttemptBinding);
        using var caller = new CancellationTokenSource();
        var admission = fixture.Hold(new JobAttemptAdmission(JobAttemptAdmissionDisposition.Refused));
        entry.Admit = _ => new(admission.Task);
        await fixture.Runtime.StartAsync();
        Task<ScheduledJobResult> running = fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry), caller.Token);
        await entry.AdmissionStarted.Task.WaitAsync(Deadline);
        Task? stopping = null;
        if (closing == "disable")
        {
            Assert.IsTrue(fixture.Runtime.TryApplyConfiguration(fixture.Configuration(2, enabled: false)));
        }
        else if (closing == "authorization")
        {
            fixture.Authorized = _ => false;
        }
        else if (closing == "cancel")
        {
            caller.Cancel();
        }
        else if (closing == "lease")
        {
            await fixture.Leases.Single().LoseAsync(CoordinationLossReason.Expired);
        }
        else
        {
            stopping = fixture.Runtime.StopAsync();
        }
        admission.SetResult(new(JobAttemptAdmissionDisposition.Admitted, entry));

        Assert.AreEqual(expected, (await running.WaitAsync(Deadline)).Outcome);
        if (stopping is not null)
        {
            await stopping.WaitAsync(Deadline);
        }
        Assert.AreEqual(0, fixture.Calls);
        Assert.AreEqual(0, entry.Entries);
        Assert.AreEqual(1, entry.Settlements, "An established admitted attempt records that no callback entered.");
        Assert.IsFalse(entry.CallbackEntered);
        Assert.AreEqual(0, fixture.Runtime.CaptureStatus().InvocationReservations);
    }

    [TestMethod]
    public async Task ExternalOccurrenceRunsWithoutInventingCalendarAndRetainsCapturedBusinessValuesApartFromLiveConfiguration()
    {
        ConfigurationCatalog liveCatalog = ConfigurationCatalog.Create([typeof(CapturedBusinessValues)],
            new ConfigurationOptions("job-live-settings"));
        ConfigurationEntry liveEntry = liveCatalog.Entries.Single();
        var live = (CapturedBusinessValues)liveEntry.Instance;
        var pipeline = new ConfigurationValuePipeline();
        using JsonDocument originalLive = JsonDocument.Parse("{\"Threshold\":50}");
        Assert.IsFalse(pipeline.Apply(liveEntry, pipeline.Prepare(liveEntry, null, originalLive.RootElement),
            default, () => false, initial: true));
        var entry = new ControlledJobAttemptEntry { BusinessSettings = Settings("{\"Threshold\":7}") };
        await using var fixture = new ScheduledDispatcherFixture(settings: new(JobExecutionMode.Scheduled),
            configureBinding: binding => AttemptBinding(binding).WithCapturedSettings<CapturedBusinessValues>("1"));
        fixture.Handler = (context, _, _) =>
        {
            Assert.AreEqual(7, context.CapturedSettings<CapturedBusinessValues>().Threshold);
            Assert.AreNotSame(live, context.CapturedSettings<CapturedBusinessValues>());
            Assert.AreEqual(99, live.Threshold);
            Assert.AreEqual(99, liveCatalog.Reader.Read(live, values => values.Threshold));
            Assert.IsNull(context.Settings.Schedule);
            return Task.FromResult(new ScheduledJobResult(ScheduledJobOutcome.Completed));
        };
        entry.Admit = _ =>
        {
            using JsonDocument updatedLive = JsonDocument.Parse("{\"Threshold\":99}");
            Assert.IsTrue(pipeline.Apply(liveEntry, pipeline.Prepare(liveEntry, null, updatedLive.RootElement),
                default, () => false));
            return ValueTask.FromResult(new JobAttemptAdmission(JobAttemptAdmissionDisposition.Admitted, entry));
        };
        await fixture.Runtime.StartAsync();

        Assert.AreEqual(ScheduledJobOutcome.Completed,
            (await fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry))).Outcome);
        Assert.AreEqual(1, fixture.Calls);
        Assert.AreEqual(99, live.Threshold);
    }

    [TestMethod]
    [DataRow("execution")]
    [DataRow("recovery")]
    [DataRow("checkpoint")]
    [DataRow("result")]
    [DataRow("settings")]
    public async Task ExactCapturedContractMismatchRefusesBeforeDurableAdmission(string mismatch)
    {
        var entry = new ControlledJobAttemptEntry();
        if (mismatch == "execution")
        {
            entry.ExecutionContract = new("different-execution", 1);
        }
        else if (mismatch == "recovery")
        {
            entry.Role = JobAttemptRole.Recovery;
        }
        else if (mismatch == "checkpoint")
        {
            entry.Role = JobAttemptRole.Continuation;
        }
        else if (mismatch == "result")
        {
            entry.OriginalResultContract = new("uncaptured-original-result", 1);
        }
        else
        {
            entry.BusinessSettings = Settings("{\"Threshold\":7}");
        }
        await using var fixture = new ScheduledDispatcherFixture(configureBinding: AttemptBinding);
        await fixture.Runtime.StartAsync();

        Assert.AreEqual(ScheduledJobOutcome.Unsupported,
            (await fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry))).Outcome);
        Assert.AreEqual(0, entry.Admissions);
        Assert.AreEqual(0, fixture.HandlerConstructions);
        Assert.AreEqual(0, fixture.Calls);
    }

    [TestMethod]
    [DataRow(JobAttemptRole.Recovery)]
    [DataRow(JobAttemptRole.Continuation)]
    public async Task RecoveryAndContinuationUseOnlyTheBindingExplicitAgreement(JobAttemptRole role)
    {
        var captured = new MessageContract("older-job-execution", 1);
        var current = new MessageContract("newer-job-execution", 2);
        var checkpoint = new MessageContract("job-checkpoint", 1);
        var entry = new ControlledJobAttemptEntry
        {
            Role = role,
            ExecutionContract = captured,
            CheckpointContract = role == JobAttemptRole.Continuation ? checkpoint : null
        };
        await using var fixture = new ScheduledDispatcherFixture(configureBinding: binding => binding.WithExecutionContract(
            new(current, [current, captured], [captured], checkpoint, "Dormancy")));
        fixture.Handler = (context, _, _) =>
        {
            Assert.AreEqual(role, context.AdmittedRun!.AttemptEntry!.Role);
            Assert.AreEqual(captured, context.AdmittedRun.AttemptEntry.ExecutionContract);
            return Task.FromResult(new ScheduledJobResult(ScheduledJobOutcome.PreviouslyCompleted));
        };
        await fixture.Runtime.StartAsync();

        Assert.AreEqual(ScheduledJobOutcome.PreviouslyCompleted,
            (await fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry))).Outcome);
        Assert.AreEqual(1, fixture.Calls);
        Assert.AreEqual(1, entry.Admissions);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DetachedSettingsKeepExistingConfigurationValidationAndRejectDuplicateDecodedNamesOrBadDigest(bool duplicate)
    {
        string payload = duplicate ? "{\"Threshold\":7,\"\\u0054hreshold\":8}" : "{\"Threshold\":7}";
        Assert.ThrowsExactly<ArgumentException>(() => new JobCapturedBusinessSettings("1", payload, new string('0', 64)));
        var entry = new ControlledJobAttemptEntry { BusinessSettings = Settings(payload) };
        await using var fixture = new ScheduledDispatcherFixture(configureBinding: binding => AttemptBinding(binding)
            .WithCapturedSettings<CapturedBusinessValues>("1", validator: values =>
            {
                if (values.Threshold > 5)
                {
                    throw new InvalidOperationException("Rejected captured threshold.");
                }
            }));
        await fixture.Runtime.StartAsync();

        Assert.AreEqual(ScheduledJobOutcome.Failed,
            (await fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry))).Outcome);
        Assert.AreEqual(0, entry.Admissions);
        Assert.AreEqual(0, fixture.Calls);
        Assert.AreEqual(0, fixture.HandlerConstructions);
    }

    [TestMethod]
    public async Task EntryAndSettlementPublicationFaultsDoNotReplaceTheOriginalBusinessOutcomeOrAbandonCleanup()
    {
        var entry = new ControlledJobAttemptEntry
        {
            Entered = () => throw new InvalidOperationException("entry publication fault"),
            Settled = (_, _, _) => throw new InvalidOperationException("settlement publication fault")
        };
        await using var fixture = new ScheduledDispatcherFixture(configureBinding: AttemptBinding);
        var original = new ScheduledJobResult(ScheduledJobOutcome.Completed);
        fixture.Handler = (_, _, _) => Task.FromResult(original);
        await fixture.Runtime.StartAsync();

        Assert.AreSame(original, await fixture.Dispatcher.DispatchAsync(fixture.Run(attemptEntry: entry)));
        Assert.AreEqual(1, fixture.Calls);
        Assert.AreEqual(1, entry.Entries);
        Assert.AreEqual(1, entry.Settlements);
        CollectionAssert.AreEqual(new[] { 1, 2 }, fixture.DisposedScopes.ToArray());
        Assert.AreEqual(0, fixture.Runtime.CaptureStatus().DutyReservations);
    }

    private static JobHandlerBinding AttemptBinding(JobHandlerBinding binding)
        => binding.WithExecutionContract(new(ControlledJobAttemptEntry.Contract, [ControlledJobAttemptEntry.Contract], [],
            operationName: "Dormancy"));

    private static JobCapturedBusinessSettings Settings(string json)
        => new("1", json, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))));

    public sealed class CapturedBusinessValues : IConfigurationObject
    {
        public int Threshold { get; set; } = 1;
        public event EventHandler<ConfigurationChangedEventArgs>? ConfigurationChanged
        {
            add
            {
                ConfigurationEvents.Add(this, value);
            }
            remove
            {
                ConfigurationEvents.Remove(this, value);
            }
        }
    }
}

internal sealed class ControlledJobAttemptEntry : IJobAttemptEntry, IJobAttemptObservation
{
    internal static readonly MessageContract Contract = new("controlled-job-execution", 1);
    internal readonly TaskCompletionSource AdmissionStarted = ScheduledDispatcherFixture.Signal();
    internal readonly TaskCompletionSource EnteredStarted = ScheduledDispatcherFixture.Signal();
    internal Func<JobAttemptEntryContext, ValueTask<JobAttemptAdmission>>? Admit;
    internal Func<ValueTask>? Entered;
    internal Func<ScheduledJobResult, bool, bool, ValueTask>? Settled;
    internal int Admissions;
    internal int Entries;
    internal int Settlements;
    internal bool CallbackEntered;
    public MessageContract ExecutionContract { get; set; } = Contract;
    public MessageContract? CheckpointContract
    {
        get; set;
    }
    public MessageContract? OriginalResultContract
    {
        get; set;
    }
    public JobAttemptRole Role
    {
        get; set;
    }
    public JobCapturedBusinessSettings? BusinessSettings
    {
        get; set;
    }

    public ValueTask<JobAttemptAdmission> AdmitAsync(JobAttemptEntryContext context, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Admissions);
        AdmissionStarted.TrySetResult();
        return Admit?.Invoke(context) ?? ValueTask.FromResult(new JobAttemptAdmission(JobAttemptAdmissionDisposition.Admitted, this));
    }

    public ValueTask EnteredAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Entries);
        EnteredStarted.TrySetResult();
        return Entered?.Invoke() ?? ValueTask.CompletedTask;
    }

    public ValueTask SettledAsync(ScheduledJobResult result, bool callbackEntered, bool scopeCleanupSucceeded,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Settlements);
        CallbackEntered = callbackEntered;
        return Settled?.Invoke(result, callbackEntered, scopeCleanupSucceeded) ?? ValueTask.CompletedTask;
    }
}
