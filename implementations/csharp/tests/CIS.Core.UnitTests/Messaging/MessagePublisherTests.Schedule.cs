using System.Diagnostics;
using CIS.Healthcheck;
using CIS.Messaging;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

public sealed partial class MessagePublisherTests
{
    private static readonly TimeSpan ScheduleTimeout = TimeSpan.FromSeconds(5);

    /// <summary>A passive host observes its store without requesting broker credit or opening publication owners.</summary>
    [TestMethod]
    public async Task PassiveScheduleOnlyCreatesObservationOwnersAndUnsubscribesOnStop()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(10));
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Observe = count =>
        {
            if (count == 3)
            {
                observed.TrySetResult();
            }

            return Task.CompletedTask;
        };

        await using var runtime = host.CreateRuntime(schedule);
        await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
        Assert.AreEqual(1, schedule.Subscribers);
        await observed.Task.WaitAsync(ScheduleTimeout);
        Assert.IsTrue(runtime.IsReady);
        Assert.IsTrue(schedule.Samples is > 0 and < 10, "A passive policy cannot spin while awaiting a wake.");

        schedule.Signal();
        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.IsFalse(runtime.IsReady);
        Assert.AreEqual(0, schedule.Subscribers);
        schedule.Signal();
        Assert.AreEqual(0, host.Probes);
        Assert.AreEqual(0, host.Reservations);
        Assert.AreEqual(host.Observations, host.Fixture.Transactions.CreatedTransactions.Count);
        Assert.IsTrue(host.Fixture.Transactions.CreatedTransactions.All(owner =>
            owner.DisposeRequested && owner.RollbackRequested && !owner.CommitRequested));
    }

    /// <summary>A hint between reading an old delay and starting the actual wait interrupts that wait exactly once.</summary>
    [TestMethod]
    public async Task ScheduledPublisherCoalescesWakeBurstsAcrossTheWaitBoundary()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromSeconds(1));
        var passive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long signalled = 0;
        TimeSpan elapsed = TimeSpan.MaxValue;
        schedule.Read = sample =>
        {
            if (sample == 1)
            {
                for (int index = 0; index < 64; index++)
                {
                    schedule.Signal();
                }

                signalled = Stopwatch.GetTimestamp();
                return TimeSpan.FromSeconds(1);
            }

            if (Volatile.Read(ref host.Reservations) == 0)
            {
                elapsed = Stopwatch.GetElapsedTime(signalled);
                return TimeSpan.Zero;
            }

            passive.TrySetResult();
            return null;
        };

        await using var runtime = host.CreateRuntime(schedule);
        await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
        await passive.Task.WaitAsync(ScheduleTimeout);
        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.IsLessThan(TimeSpan.FromSeconds(1), elapsed, "The changed schedule must interrupt the pending wait.");
        Assert.AreEqual(1, host.Probes);
        Assert.AreEqual(1, host.Reservations);
        Assert.AreEqual(1, host.Fixture.Transactions.CreatedTransactions.Count(owner => owner.CommitRequested));
        Assert.AreEqual(0, schedule.Subscribers);
    }

    /// <summary>A delayed owner rechecks a timer without a signal or a minute-long ordinary poll.</summary>
    [TestMethod]
    public async Task ScheduledPublisherRechecksAfterADelayWithoutReservingWhileIdle()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromSeconds(1));
        long waiting = 0;
        schedule.Read = sample =>
        {
            if (sample == 1)
            {
                waiting = Stopwatch.GetTimestamp();
                return TimeSpan.FromMilliseconds(80);
            }

            return Volatile.Read(ref host.Reservations) == 0 ? TimeSpan.Zero : null;
        };

        await using var runtime = host.CreateRuntime(schedule);
        await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
        await host.Reserved.Task.WaitAsync(ScheduleTimeout);
        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(40), Stopwatch.GetElapsedTime(waiting, host.FirstReservation));
        Assert.AreEqual(1, host.Probes);
        Assert.AreEqual(1, host.Reservations);
        Assert.AreEqual(0, host.Fixture.Broker.Calls);
    }

    /// <summary>Periodic store checks still run during a slow native send. Shutdown must join that send.</summary>
    [TestMethod]
    public async Task ScheduledPublicationPreservesObservationAndDrainDuringBlockedBrokerCall()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(20))
        {
            Read = _ => Volatile.Read(ref host.Reservations) == 0 ? TimeSpan.Zero : null
        };
        var brokerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedDuringSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Publish = true;
        host.Fixture.Broker.OnPublish = async (_, _) =>
        {
            brokerEntered.TrySetResult();
            await release.Task;
            return new(MessagePublicationDisposition.Confirmed);
        };
        host.Observe = _ =>
        {
            if (brokerEntered.Task.IsCompleted && !release.Task.IsCompleted)
            {
                observedDuringSend.TrySetResult();
            }

            return Task.CompletedTask;
        };

        await using var runtime = host.CreateRuntime(schedule);
        try
        {
            await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
            await brokerEntered.Task.WaitAsync(ScheduleTimeout);
            await observedDuringSend.Task.WaitAsync(ScheduleTimeout);
            Assert.IsTrue(runtime.IsReady);
            Assert.IsNull(host.Fixture.Store.LastFiniteUpdate);
            Assert.IsFalse(runtime.StopAsync().IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(1, host.Fixture.Broker.Calls);
        Assert.AreEqual(1, host.Fixture.Store.AdmissionCalls);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, host.Fixture.Store.LastFiniteUpdate?.Result?.Disposition);
        Assert.AreEqual(1, host.Reservations);
        Assert.AreEqual(0, schedule.Subscribers);
        Assert.IsTrue(host.Fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
    }

    /// <summary>A fatal refresh error withdraws readiness while the broker still owns a send.
    /// The original error is reported only after shutdown has joined that outstanding work.</summary>
    [TestMethod]
    public async Task FatalScheduledRefreshWithdrawsReadinessBeforeTheBrokerReturns()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(20)) { Read = _ => TimeSpan.Zero };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault = new InvalidOperationException("The enrolled store is incompatible.");
        host.Publish = true;
        host.Fixture.Broker.OnPublish = async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return new(MessagePublicationDisposition.Confirmed);
        };
        host.Observe = _ => entered.Task.IsCompleted ? throw fault : Task.CompletedTask;
        var runtime = host.CreateRuntime(schedule);
        try
        {
            await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
            await entered.Task.WaitAsync(ScheduleTimeout);
            using var timeout = new CancellationTokenSource(ScheduleTimeout);
            while (runtime.IsReady)
            {
                await Task.Delay(10, timeout.Token);
            }

            Assert.IsFalse(runtime.StopAsync().IsCompleted);
            Assert.IsNull(host.Fixture.Store.LastFiniteUpdate);
        }
        finally
        {
            release.TrySetResult();
            var failure = await Assert.ThrowsExactlyAsync<AggregateException>(
                () => runtime.DisposeAsync().AsTask().WaitAsync(ScheduleTimeout));
            Assert.AreSame(fault, failure.Flatten().InnerExceptions.Single());
        }

        Assert.AreEqual(0, schedule.Subscribers);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, host.Fixture.Store.LastFiniteUpdate?.Result?.Disposition);
    }

    /// <summary>A failed periodic read drops readiness, which recovers on a subsequent independent observation.</summary>
    [TestMethod]
    public async Task PassiveScheduleRecoversReadinessWithoutNewPublication()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(20));
        var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Observe = count =>
        {
            if (count == 2)
            {
                throw new SettlementDbException(transient: true);
            }

            if (count == 3)
            {
                retry.TrySetResult();
                return release.Task;
            }

            if (count == 4)
            {
                recovered.TrySetResult();
            }

            return Task.CompletedTask;
        };

        await using var runtime = host.CreateRuntime(schedule);
        try
        {
            await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
            await retry.Task.WaitAsync(ScheduleTimeout);
            Assert.IsFalse(runtime.IsReady);
        }
        finally
        {
            release.TrySetResult();
        }

        await recovered.Task.WaitAsync(ScheduleTimeout);
        Assert.IsTrue(runtime.IsReady);
        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(0, host.Probes);
        Assert.AreEqual(0, host.Reservations);
        Assert.IsTrue(host.Fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
    }

    /// <summary>A pending observation has no authority to extend the last completed health check.</summary>
    [TestMethod]
    public async Task ScheduledHealthExpiresUntilABlockedRefreshCompletes()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromSeconds(1));
        var observing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Observe = count =>
        {
            if (count == 2)
            {
                observing.TrySetResult();
                return release.Task;
            }

            return Task.CompletedTask;
        };

        var health = new ScheduleHealth();
        await using var runtime = host.CreateRuntime(schedule, host.Fixture.Clock, health);
        try
        {
            await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
            host.Fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            await observing.Task.WaitAsync(ScheduleTimeout);
            host.Fixture.Clock.Advance(TimeSpan.FromSeconds(4));
            Assert.IsTrue(runtime.IsReady);
            Assert.IsFalse(health.Flagged);
            host.Fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.IsFalse(runtime.IsReady);
            await health.Expired.Task.WaitAsync(ScheduleTimeout);
            Assert.IsTrue(health.Flagged);
            Assert.AreEqual(2, host.Observations);
        }
        finally
        {
            release.TrySetResult();
        }

        using var timeout = new CancellationTokenSource(ScheduleTimeout);
        while (!runtime.IsReady || health.Flagged)
        {
            await Task.Delay(10, timeout.Token);
        }

        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(0, host.Probes);
    }

    /// <summary>An observation started before a reservation failure cannot clear the new fault.</summary>
    [TestMethod]
    public async Task ScheduledHealthIgnoresSuccessFromBeforePublicationFailure()
    {
        await using var host = new ScheduleHost();
        var observing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int due = 0;
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(20))
        {
            Read = _ => Volatile.Read(ref due) == 1 ? TimeSpan.Zero : null
        };

        await using var runtime = host.CreateRuntime(schedule);
        host.Observe = count =>
        {
            if (count == 2)
            {
                observing.TrySetResult();
                return release.Task;
            }

            if (count == 3)
            {
                next.TrySetResult(runtime.IsReady);
            }

            return Task.CompletedTask;
        };
        host.Fixture.Store.OnReserve = _ =>
        {
            Volatile.Write(ref due, 0);
            throw new SettlementDbException(transient: true);
        };

        try
        {
            await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
            await observing.Task.WaitAsync(ScheduleTimeout);
            Volatile.Write(ref due, 1);
            schedule.Signal();
            using var timeout = new CancellationTokenSource(ScheduleTimeout);
            while (runtime.IsReady)
            {
                await Task.Delay(10, timeout.Token);
            }
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.IsFalse(await next.Task.WaitAsync(ScheduleTimeout));
        using var recovery = new CancellationTokenSource(ScheduleTimeout);
        while (Volatile.Read(ref host.Observations) < 5)
        {
            await Task.Delay(10, recovery.Token);
        }

        Assert.IsFalse(runtime.IsReady, "Observations cannot clear a broken reservation path.");
        host.Fixture.Store.OnReserve = _ =>
        {
            Volatile.Write(ref due, 0);
            return [];
        };
        Volatile.Write(ref due, 1);
        schedule.Signal();
        while (!runtime.IsReady)
        {
            await Task.Delay(10, recovery.Token);
        }

        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(2, host.Probes);
        Assert.AreEqual(0, host.Fixture.Broker.Calls);
    }

    /// <summary>A continuously due schedule cannot turn empty batches into a tight reservation loop.</summary>
    [TestMethod]
    public async Task AlwaysDueScheduleThrottlesEmptyReservationsAndAcceptsARealWake()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(20)) { Read = _ => TimeSpan.Zero };
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Observe = count =>
        {
            if (count >= 3 && host.Reserved.Task.IsCompleted)
            {
                idle.TrySetResult();
            }

            if (Volatile.Read(ref host.Reservations) >= 2)
            {
                resumed.TrySetResult();
            }

            return Task.CompletedTask;
        };

        await using var runtime = host.CreateRuntime(schedule);
        await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
        await idle.Task.WaitAsync(ScheduleTimeout);
        Assert.AreEqual(1, Volatile.Read(ref host.Reservations));
        schedule.Signal();
        await resumed.Task.WaitAsync(ScheduleTimeout);
        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(2, host.Probes);
        Assert.AreEqual(2, host.Reservations);
    }

    /// <summary>Cancelling before startup cannot leave a publisher or subscription behind.</summary>
    [TestMethod]
    public async Task CancelledStartupDoesNotLeaveAPublicationScheduleAttached()
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromSeconds(1));
        await using var runtime = host.CreateRuntime(schedule);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            runtime.StartAsync(new CancellationToken(canceled: true)).WaitAsync(ScheduleTimeout));
        await runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(0, schedule.Subscribers);
        Assert.AreEqual(0, host.Probes);
        Assert.IsEmpty(host.Fixture.Transactions.CreatedTransactions);
    }

    /// <summary>Readiness refresh must remain bounded independently from the publication delay.</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(9)]
    [DataRow(1001)]
    public async Task ScheduleRejectsInvalidObservationIntervalsWithoutStartingWork(int milliseconds)
    {
        await using var host = new ScheduleHost();
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(milliseconds));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => host.CreateRuntime(schedule));
        Assert.AreEqual(0, schedule.Subscribers);
        Assert.IsEmpty(host.Fixture.Transactions.CreatedTransactions);
    }

    /// <summary>Invalid delay and schedule exceptions remain visible at shutdown and cannot permit an initial pump.</summary>
    [TestMethod]
    [DataRow(-1)]
    [DataRow(1001)]
    [DataRow(0)]
    public async Task FaultedPublicationScheduleFailsReadinessAndReleasesSubscription(int milliseconds)
    {
        await using var host = new ScheduleHost();
        var fault = new InvalidOperationException("The scheduler is unavailable.");
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var schedule = new TestSchedule(TimeSpan.FromMilliseconds(20))
        {
            Read = _ =>
            {
                sampled.TrySetResult();
                return milliseconds == 0 ? throw fault : TimeSpan.FromMilliseconds(milliseconds);
            }
        };
        var runtime = host.CreateRuntime(schedule);
        AggregateException failure;
        try
        {
            await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
            await sampled.Task.WaitAsync(ScheduleTimeout);
            using var timeout = new CancellationTokenSource(ScheduleTimeout);
            while (runtime.IsReady)
            {
                await Task.Delay(10, timeout.Token);
            }
        }
        finally
        {
            failure = await Assert.ThrowsExactlyAsync<AggregateException>(
                () => runtime.DisposeAsync().AsTask().WaitAsync(ScheduleTimeout));
        }

        Exception error = failure.Flatten().InnerExceptions.Single();
        if (milliseconds == 0)
        {
            Assert.AreSame(fault, error);
        }
        else
        {
            Assert.IsInstanceOfType<InvalidOperationException>(error);
        }

        Assert.AreEqual(0, schedule.Subscribers);
        Assert.AreEqual(0, host.Probes);
        Assert.AreEqual(0, host.Reservations);
    }

    /// <summary>A provider that cannot subscribe cannot fall through to ordinary polling.</summary>
    [TestMethod]
    public async Task ScheduleSubscriptionFailureIsReportedWithoutOpeningAReservation()
    {
        await using var host = new ScheduleHost();
        var error = new InvalidOperationException("The schedule has already been disposed.");
        var runtime = host.CreateRuntime(new UnavailableSchedule(error));
        try
        {
            await runtime.StartAsync(CancellationToken.None).WaitAsync(ScheduleTimeout);
            Assert.IsFalse(runtime.IsReady);
            Assert.AreEqual(0, host.Probes);
            Assert.AreEqual(0, host.Reservations);
            Assert.AreEqual(1, host.Observations);
        }
        finally
        {
            var failure = await Assert.ThrowsExactlyAsync<AggregateException>(
                () => runtime.DisposeAsync().AsTask().WaitAsync(ScheduleTimeout));
            Assert.AreSame(error, failure.Flatten().InnerExceptions.Single());
        }
    }

    private sealed class UnavailableSchedule(Exception error) : IMessagePublicationSchedule
    {
        public TimeSpan? Delay => TimeSpan.Zero;
        public TimeSpan ObservationInterval => TimeSpan.FromSeconds(1);
        public event Action? Changed
        {
            add => throw error;
            remove => throw new AssertFailedException("No subscription was established.");
        }
    }

    /// <summary>Exercises the real runtime, finite publisher and transaction ownership against the existing portable store.</summary>
    private sealed class ScheduleHost : IAsyncDisposable
    {
        private readonly ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        private readonly MessageDispatcher dispatcher;
        private readonly MessageOutboxPublisher publisher;
        internal readonly PublicationUnitFixture Fixture = new(true, options => options.IdlePollInterval = TimeSpan.FromMinutes(1));
        internal readonly TaskCompletionSource Reserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Func<int, Task>? Observe;
        internal bool Publish;
        internal int Observations;
        internal int Probes;
        internal int Reservations;
        internal long FirstReservation;

        internal ScheduleHost()
        {
            Fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 32).ToArray());
            dispatcher = new MessageDispatcher(services, Fixture.Snapshot, Fixture.Store,
                Fixture.Transactions, Fixture.Resources, Fixture.Identity);
            publisher = WithCapacity(Fixture, _ =>
            {
                Interlocked.Increment(ref Probes);
                return new(1);
            });

            Fixture.Store.OnObserve = async (_, _) =>
            {
                int count = Interlocked.Increment(ref Observations);
                if (Observe is not null)
                {
                    await Observe(count);
                }

                return new MessageStoreObservation(Fixture.Clock.GetUtcNow(), 0, null, true);
            };
            Fixture.Store.OnReserve = _ =>
            {
                if (Interlocked.Increment(ref Reservations) == 1)
                {
                    FirstReservation = Stopwatch.GetTimestamp();
                    Reserved.TrySetResult();
                }

                return Publish ? Fixture.Store.Rows : [];
            };
        }

        internal MessagingRuntime CreateRuntime(IMessagePublicationSchedule schedule, TimeProvider? clock = null,
            IHealthMonitorFactory? health = null) =>
            new(Fixture.Snapshot, new(Fixture.Snapshot), Fixture.Store, Fixture.Transactions, Fixture.Broker,
                Fixture.Resources, Fixture.Outbox, publisher, dispatcher, new(Fixture.Snapshot), Fixture.Identity,
                health: health, timeProvider: clock, schedule: schedule);

        public async ValueTask DisposeAsync()
        {
            await dispatcher.DisposeAsync();
            await publisher.DisposeAsync();
            await Fixture.DisposeAsync();
            await services.DisposeAsync();
        }
    }

    /// <summary>Exposes the condition visible to the host while the store observation is held.</summary>
    private sealed class ScheduleHealth : IHealthMonitorFactory, IConditionMonitor
    {
        internal readonly TaskCompletionSource Expired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Flagged;
        public Guid MonitorId { get; } = Guid.NewGuid();
        public string Name => "Messaging";
        public bool IsCritical => true;
        public IConditionMonitor CreateCondition(ConditionMonitorOptions options)
        {
            Flagged = options.InitiallyFlagged;
            return this;
        }
        public void Flag(HealthDiagnostic? diagnostic = null)
        {
            Flagged = true;
            Expired.TrySetResult();
        }
        public void Clear() => Flagged = false;
        public void Withdraw() { }
        public Task WaitForDisposalAsync(CancellationToken waitCancellation = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void ReportMeasurement(HealthMeasurement measurement) => throw new NotSupportedException();
        public IConsecutiveFailureMonitor CreateConsecutiveFailures(ConsecutiveFailureMonitorOptions options) => throw new NotSupportedException();
        public INumericThresholdMonitor CreateNumericThreshold(NumericThresholdMonitorOptions options) => throw new NotSupportedException();
        public IAvailabilityMonitor CreateAvailability(AvailabilityMonitorOptions options) => throw new NotSupportedException();
    }

    /// <summary>Supplies one delayed, passive or due decision per sample and exposes the actual subscription lifetime.</summary>
    private sealed class TestSchedule(TimeSpan observationInterval) : IMessagePublicationSchedule
    {
        internal Func<int, TimeSpan?> Read = _ => null;
        internal int Samples;
        internal int Subscribers => Changed?.GetInvocationList().Length ?? 0;

        public event Action? Changed;

        public TimeSpan? Delay => Read(Interlocked.Increment(ref Samples));
        public TimeSpan ObservationInterval => observationInterval;

        internal void Signal() => Changed?.Invoke();
    }
}
