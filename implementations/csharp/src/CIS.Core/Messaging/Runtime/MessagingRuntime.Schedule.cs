using System.Data.Common;
using System.Runtime.ExceptionServices;

namespace CIS.Messaging;

internal sealed partial class MessagingRuntime
{
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MinimumDelay = TimeSpan.FromMilliseconds(10);
    private readonly IMessagePublicationSchedule? schedule;
    private readonly TimeSpan observationInterval;
    private long lastObservation;
    private long storeFailureVersion;

    /// <summary>Subscribes before the first decision. A missed signal has a bounded fallback.
    /// Both tasks belong to the runtime and settle before the transport is released.</summary>
    private async Task RunScheduledAsync(IMessagePublicationSchedule policy)
    {
        try
        {
            policy.Changed += publisher.Wake;
            try
            {
                Task refresh = RefreshStoreAsync(loopStopping.Token);
                Task publish = RunPublisherAsync();
                await Task.WhenAny(refresh, publish).ConfigureAwait(false);
                await Task.WhenAll(refresh, publish, loopStopping.CancelAsync()).ConfigureAwait(false);
            }
            finally
            {
                policy.Changed -= publisher.Wake;
            }
        }
        catch (OperationCanceledException) when (loopStopping.IsCancellationRequested)
        {
            // Both the owned wait and a blocked health refresh observe the same shutdown token.
        }
        catch (Exception error)
        {
            FailPublisher(error);
        }
    }

    /// <summary>Withdraws readiness before waiting for a blocked broker or observation to drain.</summary>
    private void FailPublisher(Exception error)
    {
        lock (gate)
        {
            loopFault ??= ExceptionDispatchInfo.Capture(error);
        }

        SetStoreUnavailable();
        ReportFailure("messaging.publisher_failed");
    }

    /// <summary>Checks the local clock before capacity, admission and database work. Null here means
    /// the pump may try. An unassigned participant has no publication turn, even after a wake.</summary>
    private static TimeSpan? PublicationDelay(IMessagePublicationSchedule policy)
    {
        TimeSpan delay = policy.Delay ?? MaximumDelay;
        if (delay < TimeSpan.Zero || delay > MaximumDelay)
        {
            throw new InvalidOperationException("The publication schedule returned an invalid delay.");
        }

        return delay == TimeSpan.Zero ? null : TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds));
    }

    /// <summary>Coalesces redundant signals during an idle wait. A real due signal can interrupt the timer.</summary>
    private async Task WaitForScheduleAsync(TimeSpan delay, CancellationToken token)
    {
        long began = clock.GetTimestamp();
        await publisher.WaitForWorkAsync(delay, token).ConfigureAwait(false);
        if (clock.GetElapsedTime(began) < MinimumDelay && delay >= MinimumDelay)
        {
            await Task.Delay(MinimumDelay, token).ConfigureAwait(false);
        }
    }

    /// <summary>Preserves readiness and recovery on passive hosts and during a slow broker confirmation.
    /// At most one observation runs at a time. A transient store failure remains visible until a fresh read.</summary>
    private async Task RefreshStoreAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(observationInterval, clock, token).ConfigureAwait(false);
                await ObserveStoreAsync(token).ConfigureAwait(false);
                UpdateReadiness();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (DbException)
            {
                SetStoreUnavailable();
                ReportFailure("messaging.store_unavailable");
            }
            catch (Exception error)
            {
                FailPublisher(error);
                return;
            }
        }
    }
}
