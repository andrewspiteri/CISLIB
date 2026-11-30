using CIS.Metrics;
using CIS.Transactions;
using Microsoft.Extensions.Logging;
using ITimer = CIS.Metrics.ITimer;

namespace CIS.Messaging;

// One exact host binding and reusable handle bundle, never a registry of running calls.
internal sealed class MessagingInstrumentation
{
    private readonly MessagingSnapshot snapshot;
    private readonly TimeProvider clock;
    private readonly MetricsAttachment attachment = new();
    private MessagingMetrics? metrics;
    private BacklogSnapshot? backlog;
    private ExpirySnapshot? expiryBacklog;
    private ExpirySnapshot? lastMaintenance;
    private readonly ILogger? logger;
    private readonly object diagnostics = new();
    private long? lastDiagnostic;
    private int diagnosticsRemaining = 32;

    internal MessagingInstrumentation(MessagingSnapshot snapshot, TimeProvider? timeProvider = null,
        Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
    {
        this.snapshot = snapshot;
        clock = timeProvider ?? TimeProvider.System;
        if (snapshot.Settings.DeliveryExpiryMaintenance is not null && loggerFactory is not null)
        {
            try
            {
                logger = loggerFactory.CreateLogger<MessagingInstrumentation>();
            }
            catch (Exception error) when (MetricsRuntime.IsOrdinary(error))
            {
                // An optional logging provider cannot block messaging activation.
            }
        }
    }

    internal object RegistrationIdentity => snapshot.RegistrationIdentity;

    internal void AttachMetrics(MetricsRuntime runtime)
    {
        if (attachment.Attach(runtime))
        {
            var handles = new MessagingMetrics(runtime, ObservePending, ObserveAge);
            if (snapshot.Settings.DeliveryExpiryMaintenance is not null)
            {
                handles.RegisterExpiry(runtime, ObserveExpiryPending, ObserveExpiryOldest, ObserveMaintenanceAge);
            }

            Volatile.Write(ref metrics, handles);
        }
    }

    internal MessageObservation Publish(string routeAlias) => Capture("publish", routeAlias,
        snapshot.Routes.Any(item => item.Alias == routeAlias));

    internal MessageObservation Delivery(string subscriptionAlias) => Capture("consume", subscriptionAlias,
        snapshot.Subscriptions.Any(item => item.Alias == subscriptionAlias));

    internal MessageObservation Rpc(string requestAlias) => Capture("rpc", requestAlias,
        snapshot.Requests.Any(item => item.Alias == requestAlias));

    private MessageObservation Capture(string kind, string alias, bool registered)
        => new(registered ? Volatile.Read(ref metrics) : null, clock, kind, alias);

    internal void Disposition(string subscriptionAlias, string disposition)
    {
        if (snapshot.Subscriptions.Any(item => item.Alias == subscriptionAlias)
            && disposition is "retry" or "terminal" or "duplicate")
        {
            Attempt(() => Volatile.Read(ref metrics)?.Disposition(subscriptionAlias, disposition));
        }
    }

    internal void Observe(MessageStoreObservation? observation)
    {
        BacklogSnapshot? captured = null;
        if (observation is not null)
        {
            try
            {
                captured = new(observation, clock.GetTimestamp());
            }
            catch (Exception error) when (MetricsRuntime.IsOrdinary(error))
            {
            }
        }
        Volatile.Write(ref backlog, captured);
        ObserveExpiry(observation?.DeliveryExpiry);
    }

    internal void ObserveExpiry(MessageExpiryBacklogObservation? observation)
    {
        if (snapshot.Settings.DeliveryExpiryMaintenance is not { } maintenance)
        {
            return;
        }

        Attempt(() =>
        {
            if (observation is null)
            {
                Volatile.Write(ref expiryBacklog, null);
                return;
            }

            var captured = new ExpirySnapshot(observation, clock.GetTimestamp());
            Volatile.Write(ref expiryBacklog, captured);
            if (observation.LastSuccessfulMaintenanceAtUtc is not null)
            {
                Volatile.Write(ref lastMaintenance, captured);
            }

            if (observation.Payload.OldestAgeSeconds >= maintenance.LagWarningThreshold.TotalSeconds)
            {
                ReportExpiryProblem("messaging.expiry.cleanup_lag");
            }
        });
    }

    internal void ExpiryMaintenanceSettled(MessageMaintenanceCounts? counts, TransactionCompletion? completion)
    {
        if (completion?.Outcome != TransactionOutcome.Committed || counts?.DeliveryExpiry is not { } committed)
        {
            ObserveExpiry(null);
            Attempt(() => ReportExpiryProblem("messaging.expiry.maintenance_unconfirmed"));
            return;
        }

        Attempt(() => Volatile.Read(ref metrics)?.ExpiryTransitions(snapshot.Settings.StoreAlias, committed));
        ObserveExpiry(counts.DeliveryExpiryBacklog);
        if (committed.IncompatibleReferences > 0)
        {
            Attempt(() => ReportExpiryProblem("messaging.expiry.incompatible_reference"));
        }
    }

    private void ReportExpiryProblem(string code)
    {
        if (logger is null)
        {
            return;
        }

        lock (diagnostics)
        {
            long now = clock.GetTimestamp();
            if (diagnosticsRemaining == 0 || (lastDiagnostic is { } last && clock.GetElapsedTime(last, now) < TimeSpan.FromSeconds(30)))
            {
                return;
            }

            diagnosticsRemaining--;
            lastDiagnostic = now;
        }

        logger.LogWarning(new EventId(18001, "messaging.expiry.maintenance"),
            "Messaging delivery expiry maintenance needs attention ({Code}).", code);
    }

    private IReadOnlyList<MetricObservation> ObserveExpiryPending() => ObserveExpiryPhases(queue => queue.DueCount);

    private IReadOnlyList<MetricObservation> ObserveExpiryOldest() => ObserveExpiryPhases(queue => queue.OldestAgeSeconds);

    private IReadOnlyList<MetricObservation> ObserveExpiryPhases(Func<MessageExpiryQueueObservation, double?> value)
    {
        ExpirySnapshot? current = Volatile.Read(ref expiryBacklog);
        if (current is null || snapshot.Settings.DeliveryExpiryMaintenance is not { } maintenance)
        {
            return [];
        }
        double elapsed = clock.GetElapsedTime(current.Timestamp, clock.GetTimestamp()).TotalSeconds;
        if (elapsed < 0 || elapsed > Math.Max(5, maintenance.Cadence.TotalSeconds * 3))
        {
            return [];
        }

        var observations = new List<MetricObservation>(3);
        Add("retirement", current.Value.Retirement);
        Add("payload", current.Value.Payload);
        Add("metadata", current.Value.Metadata);
        return observations;

        void Add(string phase, MessageExpiryQueueObservation queue)
        {
            if (value(queue) is { } measured && double.IsFinite(measured) && measured >= 0)
            {
                observations.Add(new(measured, new(("store", snapshot.Settings.StoreAlias), ("phase", phase))));
            }
        }
    }

    private IReadOnlyList<MetricObservation> ObserveMaintenanceAge()
    {
        ExpirySnapshot? current = Volatile.Read(ref lastMaintenance);
        if (current?.Value.LastSuccessfulMaintenanceAtUtc is not { } last)
        {
            return [];
        }

        double elapsed = clock.GetElapsedTime(current.Timestamp, clock.GetTimestamp()).TotalSeconds;
        double age = Math.Max(0, (current.Value.ObservedAtUtc - last).TotalSeconds) + elapsed;
        return elapsed >= 0 && double.IsFinite(age)
            ? [new(age, new(("store", snapshot.Settings.StoreAlias)))]
            : [];
    }

    private IReadOnlyList<MetricObservation> ObservePending()
    {
        MessageStoreObservation? current = CurrentBacklog();
        return current is { IsComplete: true, PendingCount: >= 0 } ?
            [new(current.PendingCount.Value, new(("store", snapshot.Settings.StoreAlias)))] : [];
    }

    private IReadOnlyList<MetricObservation> ObserveAge()
    {
        double? age = CurrentBacklog()?.OldestAgeSeconds;
        return age is { } value && double.IsFinite(value) && value >= 0 ?
            [new(value, new(("store", snapshot.Settings.StoreAlias)))] : [];
    }

    private MessageStoreObservation? CurrentBacklog()
    {
        BacklogSnapshot? current = Volatile.Read(ref backlog);
        if (current is null)
        {
            return null;
        }
        double seconds = clock.GetElapsedTime(current.Timestamp, clock.GetTimestamp()).TotalSeconds;
        double freshness = Math.Max(5, snapshot.Settings.IdlePollInterval.TotalSeconds * 3);
        return seconds >= 0 && seconds <= freshness ? current.Value : null;
    }

    internal static void Attempt(Action operation)
    {
        try
        {
            operation();
        }
        catch (Exception error) when (MetricsRuntime.IsOrdinary(error))
        {
            // Optional observation never replaces business, broker or cleanup evidence.
        }
    }

    private sealed record BacklogSnapshot(MessageStoreObservation Value, long Timestamp);

    private sealed record ExpirySnapshot(MessageExpiryBacklogObservation Value, long Timestamp);
}

internal sealed class MessagingMetrics
{
    private readonly ITimer publish;
    private readonly ITimer delivery;
    private readonly ITimer rpc;
    private readonly IUpDownCounter active;
    private readonly ICounter dispositions;
    private ICounter? expiryTransitions;

    internal MessagingMetrics(IMetrics metrics, Func<IReadOnlyList<MetricObservation>> pending,
        Func<IReadOnlyList<MetricObservation>> age)
    {
        publish = metrics.CreateTimer(new("cis.messaging.publish.duration", MetricUnit.Seconds,
            "One admitted native publication through its actual settlement.", ["route", "outcome"]));
        delivery = metrics.CreateTimer(new("cis.messaging.delivery.duration", MetricUnit.Seconds,
            "One admitted consumer attempt through transaction, disposition and native settlement.", ["subscription", "outcome"]));
        rpc = metrics.CreateTimer(new("cis.messaging.rpc.duration", MetricUnit.Seconds,
            "One admitted typed request through its final local settlement.", ["request", "outcome"]));
        active = metrics.CreateUpDownCounter(new("cis.messaging.active", description: "Admitted messaging work not yet settled.",
            allowedDimensionKeys: ["kind"]));
        dispositions = metrics.CreateCounter(new("cis.messaging.dispositions", description: "Known committed delivery responsibility dispositions.",
            allowedDimensionKeys: ["subscription", "disposition"]));
        metrics.RegisterObservableGauge(new("cis.messaging.outbox.pending", description: "Last fresh complete bounded outbox responsibility count.",
            allowedDimensionKeys: ["store"]), pending);
        metrics.RegisterObservableGauge(new("cis.messaging.outbox.oldest.age", MetricUnit.Seconds,
            "Last fresh bounded oldest eligible responsibility age.", ["store"]), age);
    }

    internal void RegisterExpiry(IMetrics metrics, Func<IReadOnlyList<MetricObservation>> pending,
        Func<IReadOnlyList<MetricObservation>> oldest, Func<IReadOnlyList<MetricObservation>> maintenanceAge)
    {
        expiryTransitions = metrics.CreateCounter(new("cis.messaging.expiry.transitions",
            description: "Observed committed finite source delivery expiry transitions.", allowedDimensionKeys: ["store", "action"]));
        metrics.RegisterObservableGauge(new("cis.messaging.expiry.pending",
            description: "Fresh bounded due finite source expiry work.", allowedDimensionKeys: ["store", "phase"]), pending);
        metrics.RegisterObservableGauge(new("cis.messaging.expiry.oldest.age", MetricUnit.Seconds,
            "Fresh oldest finite source expiry cutoff by phase.", ["store", "phase"]), oldest);
        metrics.RegisterObservableGauge(new("cis.messaging.expiry.maintenance.age", MetricUnit.Seconds,
            "Age since the latest known successful finite source maintenance.", ["store"]), maintenanceAge);
    }

    internal void ExpiryTransitions(string store, MessageExpiryMaintenanceCounts counts)
    {
        Add("responsibility_expired", counts.ResponsibilitiesExpired);
        Add("payload_cleared", counts.PayloadsCleared);
        Add("metadata_deleted", counts.MetadataDeleted);

        void Add(string action, int count)
        {
            if (count > 0)
            {
                expiryTransitions?.Add(count, new(("store", store), ("action", action)));
            }
        }
    }

    internal void Active(string kind, long amount) => active.Add(amount, new(("kind", kind)));
    internal void Disposition(string alias, string outcome) => dispositions.Add(1, new(("subscription", alias), ("disposition", outcome)));

    internal void Record(string kind, string alias, string outcome, double seconds)
    {
        bool known = kind switch
        {
            "publish" => outcome is "confirmed" or "rejected" or "unknown" or "cancelled" or "failed",
            "consume" => outcome is "handled" or "duplicate" or "retry" or "terminal" or "unknown" or "cancelled" or "failed",
            "rpc" => outcome is "response_received" or "timed_out" or "cancelled" or "not_submitted" or "submission_unknown"
                or "submission_not_confirmed" or "unavailable" or "overloaded" or "invalid_response" or "failed",
            _ => false
        };
        if (!known)
        {
            return;
        }
        ITimer timer = kind == "publish" ? publish : kind == "consume" ? delivery : rpc;
        string key = kind == "publish" ? "route" : kind == "consume" ? "subscription" : "request";
        timer.Record(seconds, new((key, alias), ("outcome", outcome)));
    }
}

internal sealed class MessageObservation : IDisposable
{
    private readonly MessagingMetrics? metrics;
    private readonly TimeProvider clock;
    private readonly string kind;
    private readonly string alias;
    private readonly long? started;
    private int completed;

    internal MessageObservation(MessagingMetrics? metrics, TimeProvider clock, string kind, string alias)
    {
        this.metrics = metrics;
        this.clock = clock;
        this.kind = kind;
        this.alias = alias;
        try
        {
            started = clock.GetTimestamp();
        }
        catch (Exception error) when (MetricsRuntime.IsOrdinary(error))
        {
        }
        MessagingInstrumentation.Attempt(() => metrics?.Active(kind, 1));
    }

    internal void Complete(string outcome)
    {
        if (Interlocked.Exchange(ref completed, 1) != 0)
        {
            return;
        }
        try
        {
            if (started is { } beginning)
            {
                MessagingInstrumentation.Attempt(() => metrics?.Record(kind, alias, outcome,
                    clock.GetElapsedTime(beginning, clock.GetTimestamp()).TotalSeconds));
            }
        }
        finally
        {
            MessagingInstrumentation.Attempt(() => metrics?.Active(kind, -1));
        }
    }

    public void Dispose() => Complete("failed");
}
