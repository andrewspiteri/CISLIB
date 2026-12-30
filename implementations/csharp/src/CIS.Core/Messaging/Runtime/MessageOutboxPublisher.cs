using System.Data.Common;
using System.Runtime.ExceptionServices;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Messaging;

internal sealed record MessagePublicationAttempt(Guid RecordId, bool Published, bool Deferred, bool Stale,
    MessagePublicationResult? Result = null, TransactionCompletion? ReadCompletion = null,
    TransactionCompletion? SettlementCompletion = null, bool UpdatePrepared = false)
{
    internal MessagePublicationBodyDisposition? BodyDisposition
    {
        get; init;
    }
    internal MessagePublicationAdmissionDisposition? AdmissionDisposition
    {
        get; init;
    }
    internal TransactionCompletion? AdmissionCompletion
    {
        get; init;
    }
    internal MessagePublicationNotInvokedReason? NotInvoked
    {
        get; init;
    }
    internal MessagePublicationOutcomeResult? FiniteSettlement
    {
        get; init;
    }
    internal Exception? SettlementFault
    {
        get; init;
    }
    internal bool PublicationCancellationRequested
    {
        get; init;
    }
}

internal sealed record MessagePumpResult(int Reserved, TransactionCompletion? ReservationCompletion,
    IReadOnlyList<MessagePublicationAttempt> Attempts, bool Unavailable = false)
{
    /// <summary>Whether this committed batch filled its effective limit without a zero-credit fallback.</summary>
    /// <example>Two reserved rows fill a grant of two even when the configured maximum is 32.</example>
    internal bool FilledBatch
    {
        get; init;
    }

    /// <summary>A partial grant of fresh ordered heads with recorded evidence under measured route credit.</summary>
    /// <remarks>The host must still verify every confirmation, fenced commit and current backlog observation.</remarks>
    internal bool OrderedPartialBatch
    {
        get; init;
    }

    internal int Attempted => Attempts.Count(item => item.Published);
    internal int Confirmed => Attempts.Count(item => item.Published && item.Result?.Disposition == MessagePublicationDisposition.Confirmed);
    internal int Rejected => Attempts.Count(item => item.Published && item.Result?.Disposition == MessagePublicationDisposition.Rejected);
    internal int Unknown => Attempts.Count(item => item.Published && item.Result?.Disposition == MessagePublicationDisposition.Unknown);
}

// A bounded publication operation, not a worker framework. Hosting invokes it and owns the poll loop.
internal sealed class MessageOutboxPublisher : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly MessagingSnapshot snapshot;
    private readonly IMessagingStore store;
    private readonly IMessageDeliveryExpiryStore? finiteStore;
    private readonly string? orderedRoute;
    private readonly ILocalTransactionFactory transactions;
    private readonly IMessagePublisher publisher;
    private readonly MessagingResourceBudget resources;
    private readonly LocalApplicationIdentity identity;
    private readonly TimeProvider clock;
    private readonly MessagingInstrumentation? instrumentation;
    private readonly string databaseName;
    private readonly Guid reservationOwner = Guid.NewGuid();
    private readonly CancellationTokenSource stopping = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool closing;
    private bool pumping;
    private bool waiting;
    private bool disposed;
    private int active;
    private Task? stopTask;

    internal MessageOutboxPublisher(MessagingSnapshot snapshot, IMessagingStore store, ILocalTransactionFactory transactions,
        IMessagePublisher publisher, MessagingResourceBudget resources, LocalApplicationIdentity identity, TimeProvider? timeProvider = null,
        MessagingInstrumentation? instrumentation = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(transactions);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(identity);
        snapshot.Validate();
        if (instrumentation is not null && !ReferenceEquals(instrumentation.RegistrationIdentity, snapshot.RegistrationIdentity))
        {
            throw new ArgumentException("Use the runtime's exact messaging observation snapshot.", nameof(instrumentation));
        }
        finiteStore = snapshot.ValidateDeliveryExpiryStore(store, identity);
        if (finiteStore is not null && publisher is not IMessageDeliveryExpiryPublisher)
        {
            throw new InvalidOperationException("A finite messaging store requires a publisher that joins actual native settlement.");
        }

        if (finiteStore is IOrderedMessagePublicationStore ordered)
        {
            orderedRoute = snapshot.GetDeliveryExpiryBinding(ordered.OrderedPublicationRoute)?.RouteAlias;
        }

        this.snapshot = snapshot;
        this.store = store;
        this.transactions = transactions;
        this.publisher = publisher;
        this.resources = resources;
        this.identity = identity;
        clock = timeProvider ?? TimeProvider.System;
        this.instrumentation = instrumentation;
        databaseName = snapshot.Stores.Single(item => item.Alias == snapshot.Settings.StoreAlias).DatabaseName;
    }

    internal Task<MessagePumpResult> PumpAsync(CancellationToken cancellationToken = default)
        => PumpAsync(null, cancellationToken);

    /// <summary>Limits an additional ordered search to the remaining head budget and a fresh measured grant.</summary>
    /// <example>With two heads left and fresh credit of eight, reserve at most two. This does not fill the grant of eight.</example>
    internal async Task<MessagePumpResult> PumpAsync(int? orderedLimit, CancellationToken cancellationToken)
    {
        if (!Enter(isPump: true))
        {
            return new(0, null, [], Unavailable: true);
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
            return await PumpCoreAsync(orderedLimit, linked.Token).ConfigureAwait(false);
        }
        finally
        {
            Exit(isPump: true);
        }
    }

    internal void Wake()
    {
        lock (gate)
        {
            if (!closing && wake.CurrentCount == 0)
            {
                wake.Release();
            }
        }
    }

    internal Task WaitForWorkAsync(CancellationToken cancellationToken = default)
        => WaitForWorkAsync(snapshot.Settings.IdlePollInterval, cancellationToken);

    /// <summary>Waits on the same coalesced wake used by dispatch and redrive, with a bounded fallback.</summary>
    internal async Task WaitForWorkAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!Enter(isPump: false))
        {
            return;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
            _ = await wake.WaitAsync(timeout, linked.Token).ConfigureAwait(false);
        }
        finally
        {
            Exit(isPump: false);
        }
    }

    internal Task StopAsync()
    {
        TaskCompletionSource completion;
        lock (gate)
        {
            if (stopTask is not null)
            {
                return stopTask;
            }
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            stopTask = completion.Task;
            closing = true;
            if (active == 0)
            {
                drained.TrySetResult();
            }
        }
        _ = StopCoreAsync(completion);
        return completion.Task;
    }

    private async Task StopCoreAsync(TaskCompletionSource completion)
    {
        ExceptionDispatchInfo? fault = null;
        try
        {
            await stopping.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            fault = ExceptionDispatchInfo.Capture(error);
        }
        await drained.Task.ConfigureAwait(false);
        if (fault is null)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(fault.SourceException);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        lock (gate)
        {
            if (!disposed)
            {
                disposed = true;
                wake.Dispose();
                stopping.Dispose();
            }
        }
    }

    private async Task<MessagePumpResult> PumpCoreAsync(int? orderedLimit, CancellationToken cancellationToken)
    {
        // Observe downstream pressure before taking a connection, a lease or an attempt.
        // At zero credit the ordinary reservation path still services non-finite work.
        int grant = snapshot.Settings.PublisherBatchSize;
        bool observedOrderedCredit = false;
        bool includeFinite = finiteStore is not null;
        if (includeFinite && publisher is IMessagePublicationCapacity capacity)
        {
            MessagePublicationCapacity credit = capacity is IObservedMessagePublicationCapacity probe
                ? await probe.ObserveFiniteCapacityAsync(cancellationToken).ConfigureAwait(false)
                : new(await capacity.GetFiniteCapacityAsync(cancellationToken).ConfigureAwait(false));
            ArgumentOutOfRangeException.ThrowIfNegative(credit.Allowance);
            includeFinite = credit.Allowance > 0;
            if (includeFinite)
            {
                grant = Math.Min(grant, credit.Allowance);
                observedOrderedCredit = orderedRoute is not null && credit.ObservedRoute == orderedRoute;
            }
        }

        if (orderedLimit is not null && (!observedOrderedCredit || orderedLimit <= 0))
        {
            // A fallback allowance can sustain normal polling but cannot extend a partial grant.
            return new(0, null, []);
        }

        int maximum = Math.Min(grant, orderedLimit ?? grant);
        (IReadOnlyList<MessageReservation> Rows, TransactionCompletion Completion) reserved = await UseAsync(async owner =>
        {
            var request = new MessageReservationRequest(identity.Application, identity.Environment, reservationOwner,
                maximum, snapshot.Settings.ReservationDuration);
            IReadOnlyList<MessageReservation> rows = includeFinite && finiteStore is { } finite
                ? await finite.ReserveForPublicationAsync(owner.Context, request with
                {
                    StoreAlias = snapshot.Settings.StoreAlias
                },
                    cancellationToken).ConfigureAwait(false)
                : await store.ReserveAsync(owner.Context, request, cancellationToken).ConfigureAwait(false);
            if (rows.Count > maximum)
            {
                throw new InvalidOperationException("The store exceeded its bounded metadata reservation batch.");
            }
            var ids = new HashSet<Guid>();
            foreach (MessageReservation row in rows)
            {
                if (row.RecordId == Guid.Empty || row.MessageId == Guid.Empty || row.Owner != reservationOwner
                    || row.Version < 1 || row.Application != identity.Application || row.Environment != identity.Environment
                    || row.Digest is null || !ids.Add(row.RecordId)
                    || (row.DeliveryExpiry is { } expiry && (!includeFinite || !ValidFiniteReservation(row, expiry))))
                {
                    throw new InvalidOperationException("The store returned inconsistent reservation ownership or immutable metadata.");
                }
            }
            TransactionCompletion completion = await owner.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (rows, completion);
        }, cancellationToken).ConfigureAwait(false);
        if (reserved.Completion.Outcome != TransactionOutcome.Committed || reserved.Rows.Count == 0)
        {
            return new(reserved.Rows.Count, reserved.Completion, []);
        }
        var results = new MessagePublicationAttempt[reserved.Rows.Count];
        int next = -1;
        Task[] workers = Enumerable.Range(0, Math.Min(snapshot.Settings.PublisherConcurrency, reserved.Rows.Count))
            .Select(_ => WorkAsync()).ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
        return new(reserved.Rows.Count, reserved.Completion, Array.AsReadOnly(results))
        {
            FilledBatch = reserved.Rows.Count == grant && (includeFinite || finiteStore is null),
            OrderedPartialBatch = observedOrderedCredit && reserved.Rows.Count < grant
                && reserved.Rows.All(row => row.DeliveryExpiry is not null && row.AttemptCount == 1
                    && row.Destination.RouteAlias == orderedRoute)
                && results.All(attempt => !attempt.PublicationCancellationRequested
                    && attempt.FiniteSettlement?.Evidence == MessagePublicationEvidenceDisposition.Recorded)
        };

        async Task WorkAsync()
        {
            int index;
            while ((index = Interlocked.Increment(ref next)) < reserved.Rows.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results[index] = await PublishOneAsync(reserved.Rows[index], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private bool ValidFiniteReservation(MessageReservation reservation, MessageDeliveryExpiry expiry)
        => finiteStore is not null && expiry.StoreAlias == snapshot.Settings.StoreAlias && expiry.Contract is not null
            && expiry.DatabaseRecordedAtUtc == reservation.CreatedAtUtc && reservation.ExpiresAtUtc <= expiry.DeadlineUtc
            && reservation.Purpose == MessageRecordPurpose.Application && reservation.Generation == 0 && reservation.DeliveryOrdinal == 1
            && reservation.ProcessingKey is null && reservation.TargetSubscription is null && reservation.Destination.ReplyRoute is null;

    private async Task<MessagePublicationAttempt> PublishOneAsync(MessageReservation reservation, CancellationToken cancellationToken)
    {
        if (reservation.EncodedLength < 1 || reservation.EncodedLength > snapshot.Settings.Limits.MaximumEnvelopeBytes)
        {
            return reservation.DeliveryExpiry is not null
                ? new(reservation.RecordId, false, false, false)
                {
                    BodyDisposition = MessagePublicationBodyDisposition.ContentUnavailable
                }
                : await SettleAsync(reservation, new(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Configuration,
                    "messaging.outbox_shape_invalid"), published: false, deferred: false, null).ConfigureAwait(false);
        }

        if (!resources.TryAcquirePublication(out IDisposable? publicationSlot))
        {
            return await DeferAsync(reservation).ConfigureAwait(false);
        }

        using (publicationSlot)
        {
            if (!resources.TryAcquireBytes(checked(2 * reservation.EncodedLength), out IDisposable? bytes))
            {
                return await DeferAsync(reservation).ConfigureAwait(false);
            }

            using (bytes)
            {
                return reservation.DeliveryExpiry is { } expiry
                    ? await PublishFiniteAsync(reservation, expiry, cancellationToken).ConfigureAwait(false)
                    : await PublishLegacyAsync(reservation, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<MessagePublicationAttempt> PublishLegacyAsync(MessageReservation reservation, CancellationToken cancellationToken)
    {
        (EncodedMessage? Body, TransactionCompletion Completion) loaded = await UseAsync(async owner =>
        {
            EncodedMessage? body = await store.ReadReservedMessageAsync(owner.Context, reservation, cancellationToken).ConfigureAwait(false);
            TransactionCompletion completion = await owner.RollbackAsync().ConfigureAwait(false);
            return (body, completion);
        }, cancellationToken).ConfigureAwait(false);
        if (loaded.Body is null)
        {
            return new(reservation.RecordId, false, false, true, ReadCompletion: loaded.Completion);
        }
        if (!MatchesBody(loaded.Body, reservation))
        {
            return await SettleAsync(reservation, new(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Configuration,
                "messaging.outbox_content_invalid"), false, false, loaded.Completion).ConfigureAwait(false);
        }

        return await InvokeNativeAsync(reservation, loaded.Body, loaded.Completion, snapshot.Settings.PublicationTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<MessagePublicationAttempt> PublishFiniteAsync(MessageReservation reservation, MessageDeliveryExpiry expiry,
        CancellationToken cancellationToken)
    {
        IMessageDeliveryExpiryStore finite = finiteStore
            ?? throw new InvalidOperationException("No finite publication path is configured for the reservation.");
        (MessagePublicationBodyRead Read, TransactionCompletion Completion, bool Usable) loaded = await UseAsync(async owner =>
        {
            ILocalTransactionContext context = owner.Context;
            MessagePublicationBodyRead read = await finite.ReadReservedPublicationAsync(context, reservation, cancellationToken)
                .ConfigureAwait(false) ?? throw new InvalidOperationException("The store returned no finite body observation.");
            if (!Enum.IsDefined(read.Disposition) || (read.Disposition == MessagePublicationBodyDisposition.Available) != (read.Body is not null))
            {
                throw new InvalidOperationException("The store returned inconsistent finite body evidence.");
            }

            if (finite.IsPublicationBodyReadOnly)
            {
                // Releasing just the read lock avoids a synchronous WAL flush. An explicit rollback
                // can still report success when the participant marked the owner rollback-only.
                TransactionCompletion release = await owner.RollbackAsync().ConfigureAwait(false);
                bool usable = release is
                {
                    Outcome: TransactionOutcome.NotCommitted, EndReason: TransactionEndReason.RollbackRequested,
                    RollbackConfirmed: true, Error: null, CleanupErrors.Count: 0
                } && !context.IsRollbackOnly;
                return (read, release, usable);
            }

            TransactionCompletion completion = await owner.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (read, completion, completion.Outcome == TransactionOutcome.Committed);
        }, cancellationToken).ConfigureAwait(false);
        var attempt = new MessagePublicationAttempt(reservation.RecordId, false, false,
            loaded.Read.Disposition == MessagePublicationBodyDisposition.StaleFence, ReadCompletion: loaded.Completion)
        {
            BodyDisposition = loaded.Read.Disposition
        };
        if (loaded.Read.Body is not { } body || !loaded.Usable || cancellationToken.IsCancellationRequested)
        {
            return attempt;
        }
        if (!MatchesBody(body, reservation) || body.Envelope.Kind != MessageKind.Event || body.Envelope.Contract != expiry.Contract)
        {
            return attempt with
            {
                BodyDisposition = MessagePublicationBodyDisposition.ContentUnavailable
            };
        }

        // Start the local conservative budget before the store can make its locked database-time decision.
        long admissionStarted = clock.GetTimestamp();
        (MessagePublicationAdmissionResult Result, TransactionCompletion Completion) authorized = await UseAsync(async owner =>
        {
            MessagePublicationAdmissionResult result = await finite.TryAdmitPublicationAsync(owner.Context, reservation, cancellationToken)
                .ConfigureAwait(false) ?? throw new InvalidOperationException("The store returned no finite publication admission decision.");
            ValidateAdmission(result, reservation, expiry);
            TransactionCompletion completion = await owner.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (result, completion);
        }, cancellationToken).ConfigureAwait(false);
        attempt = attempt with
        {
            AdmissionDisposition = authorized.Result.Disposition,
            AdmissionCompletion = authorized.Completion,
            Stale = authorized.Result.Disposition == MessagePublicationAdmissionDisposition.StaleFence
        };
        if (authorized.Result.Disposition != MessagePublicationAdmissionDisposition.Prepared
            || authorized.Result.Admission is not { } admission || authorized.Completion.Outcome != TransactionOutcome.Committed)
        {
            return attempt;
        }

        TimeSpan elapsed = clock.GetElapsedTime(admissionStarted);
        TimeSpan lifetimeRemaining = expiry.DeadlineUtc - admission.AdmittedAtUtc - elapsed;
        TimeSpan leaseRemaining = reservation.ExpiresAtUtc - admission.AdmittedAtUtc - elapsed;
        MessagePublicationNotInvokedReason? skip = lifetimeRemaining <= TimeSpan.Zero
            ? MessagePublicationNotInvokedReason.Expired
            : leaseRemaining <= TimeSpan.Zero ? MessagePublicationNotInvokedReason.StaleFence
            : cancellationToken.IsCancellationRequested ? MessagePublicationNotInvokedReason.Cancelled : null;
        if (skip is { } reason)
        {
            MessagePublicationAttempt skipped = await SettleFiniteAsync(admission, null, reason, loaded.Completion).ConfigureAwait(false);
            return skipped with
            {
                BodyDisposition = attempt.BodyDisposition,
                AdmissionDisposition = attempt.AdmissionDisposition,
                AdmissionCompletion = attempt.AdmissionCompletion
            };
        }

        TimeSpan timeout = Minimum(snapshot.Settings.PublicationTimeout, Minimum(lifetimeRemaining, leaseRemaining));
        MessagePublicationAttempt published = await InvokeNativeAsync(reservation, body, loaded.Completion, timeout, cancellationToken, admission)
            .ConfigureAwait(false);
        return published with
        {
            BodyDisposition = attempt.BodyDisposition,
            AdmissionDisposition = attempt.AdmissionDisposition,
            AdmissionCompletion = attempt.AdmissionCompletion
        };
    }

    private async Task<MessagePublicationAttempt> InvokeNativeAsync(MessageReservation reservation, EncodedMessage body,
        TransactionCompletion readCompletion, TimeSpan nativeTimeout, CancellationToken cancellationToken,
        MessagePublicationAdmission? admission = null)
    {
        var publication = new MessagePublication(body, reservation.Destination, reservation.Purpose,
            reservation.DeliveryOrdinal, reservation.RecordId, reservation.Generation,
            reservation.TargetSubscription ?? reservation.ProcessingKey?.Subscription, reservation.DiagnosticCode);
        using var timeout = new CancellationTokenSource(nativeTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        if (admission is not null && linked.IsCancellationRequested)
        {
            MessagePublicationNotInvokedReason reason = cancellationToken.IsCancellationRequested
                ? MessagePublicationNotInvokedReason.Cancelled
                : reservation.ExpiresAtUtc < reservation.DeliveryExpiry!.DeadlineUtc
                    ? MessagePublicationNotInvokedReason.StaleFence : MessagePublicationNotInvokedReason.Expired;
            return await SettleFiniteAsync(admission, null, reason, readCompletion).ConfigureAwait(false);
        }

        MessagePublicationResult result;
        using MessageObservation? observation = instrumentation?.Publish(reservation.Destination.RouteAlias);
        try
        {
            result = await publisher.PublishAsync(publication, linked.Token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The adapter returned no settled publication evidence.");
            observation?.Complete(result.Disposition switch
            {
                MessagePublicationDisposition.Confirmed => "confirmed",
                MessagePublicationDisposition.Rejected => "rejected",
                _ => "unknown"
            });
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            observation?.Complete("cancelled");
            result = new(MessagePublicationDisposition.Unknown, MessagePublicationFailure.Transient, "messaging.publication_cancelled");
        }
        catch
        {
            observation?.Complete("failed");
            try
            {
                _ = await SettleNativeAsync(reservation, new(MessagePublicationDisposition.Unknown, MessagePublicationFailure.Transient,
                    "messaging.publication_fault"), readCompletion, admission).ConfigureAwait(false);
            }
            catch
            {
                // Preserve the programming fault; an unsettled reservation remains recoverable until its captured cutoff.
            }
            throw;
        }

        bool cancelled = linked.IsCancellationRequested;
        MessagePublicationAttempt attempt = await SettleNativeAsync(reservation, result, readCompletion, admission).ConfigureAwait(false);
        return cancelled ? attempt with { PublicationCancellationRequested = true } : attempt;
    }

    private Task<MessagePublicationAttempt> SettleNativeAsync(MessageReservation reservation, MessagePublicationResult result,
        TransactionCompletion readCompletion, MessagePublicationAdmission? admission)
        => admission is not null
            ? SettleFiniteAsync(admission, result, null, readCompletion)
            : SettleAsync(reservation, result, true, false, readCompletion);

    private async Task<MessagePublicationAttempt> SettleFiniteAsync(MessagePublicationAdmission admission, MessagePublicationResult? result,
        MessagePublicationNotInvokedReason? notInvoked, TransactionCompletion readCompletion)
    {
        using var cleanup = new CancellationTokenSource(snapshot.Settings.DrainTimeout, clock);
        ILocalTransaction? opened = null;
        MessagePublicationOutcomeResult? prepared = null;
        TransactionCompletion? completion;
        Exception? fault = null;
        try
        {
            completion = await UseAsync<TransactionCompletion?>(async owner =>
            {
                opened = owner;
                try
                {
                    TimeSpan delay = result?.Failure == MessagePublicationFailure.Transient
                        ? Backoff(admission.Reservation.AttemptCount) : TimeSpan.Zero;
                    prepared = await finiteStore!.RecordPublicationOutcomeAsync(owner.Context, new(admission, result, delay, notInvoked),
                        cleanup.Token).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("The store returned no finite publication settlement.");
                    return await owner.CommitAsync(cleanup.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException error) when (cleanup.IsCancellationRequested)
                {
                    // Recover the owned deadline before disposal so an unexpected cleanup fault still propagates.
                    fault = error;
                    return null;
                }
            }, cleanup.Token).ConfigureAwait(false);
        }
        catch (DbException error) when (error.IsTransient)
        {
            // The adapter was already joined. Keep its actual broker fact and any owner-published completion.
            fault = error;
            completion = opened?.Completion;
        }
        catch (OperationCanceledException error) when (opened is null && cleanup.IsCancellationRequested)
        {
            fault = error;
            completion = null;
        }

        // Disposal may be the operation that publishes the owner's actual completion.
        completion = opened?.Completion ?? completion;

        bool updated = prepared?.Scheduling == MessagePublicationSchedulingDisposition.Updated;
        return new(admission.Reservation.RecordId, result is not null, false,
            prepared?.Scheduling == MessagePublicationSchedulingDisposition.StaleFence, result, readCompletion, completion, updated)
        {
            NotInvoked = notInvoked,
            FiniteSettlement = prepared ?? new(MessagePublicationSchedulingDisposition.RecordUnavailable,
                MessagePublicationEvidenceDisposition.EvidenceUnavailable),
            SettlementFault = fault
        };
    }

    private static bool MatchesBody(EncodedMessage body, MessageReservation reservation)
        => body.Length == reservation.EncodedLength && body.Digest.Equals(reservation.Digest)
            && body.Envelope.MessageId == reservation.MessageId;

    private static TimeSpan Minimum(TimeSpan first, TimeSpan second) => first <= second ? first : second;

    private static void ValidateAdmission(MessagePublicationAdmissionResult result, MessageReservation reservation, MessageDeliveryExpiry expiry)
    {
        bool carriesReceipt = result.Disposition is MessagePublicationAdmissionDisposition.Prepared or MessagePublicationAdmissionDisposition.AlreadyAdmitted;
        if (!Enum.IsDefined(result.Disposition) || (result.Disposition == MessagePublicationAdmissionDisposition.Prepared && result.Admission is null)
            || (result.Admission is { } admission && (!carriesReceipt || admission.Reservation != reservation || admission.Sequence < 1
                || admission.AdmittedAtUtc < expiry.DatabaseRecordedAtUtc || admission.AdmittedAtUtc >= expiry.DeadlineUtc
                || admission.AdmittedAtUtc >= reservation.ExpiresAtUtc)))
        {
            throw new InvalidOperationException("The store returned an inconsistent finite publication admission receipt.");
        }
    }

    private Task<MessagePublicationAttempt> DeferAsync(MessageReservation reservation)
        => reservation.DeliveryExpiry is not null
            ? Task.FromResult(new MessagePublicationAttempt(reservation.RecordId, false, true, false))
            : SettleAsync(reservation, new(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Transient,
                "messaging.publisher_capacity"), false, true, null);

    private async Task<MessagePublicationAttempt> SettleAsync(MessageReservation reservation, MessagePublicationResult result,
        bool published, bool deferred, TransactionCompletion? readCompletion)
    {
        using var cleanup = new CancellationTokenSource(snapshot.Settings.DrainTimeout, clock);
        (bool Updated, TransactionCompletion Completion) settled = await UseAsync(async owner =>
        {
            TimeSpan delay = result.Failure == MessagePublicationFailure.Transient ? Backoff(reservation.AttemptCount) : TimeSpan.Zero;
            bool updated = await store.RecordPublicationAsync(owner.Context, new(reservation, result, delay), cleanup.Token).ConfigureAwait(false);
            TransactionCompletion completion = await owner.CommitAsync(cleanup.Token).ConfigureAwait(false);
            return (updated, completion);
        }, cleanup.Token).ConfigureAwait(false);
        return new(reservation.RecordId, published, deferred, !settled.Updated, result,
            readCompletion, settled.Completion, settled.Updated);
    }

    private TimeSpan Backoff(int attempt)
    {
        double seconds = Math.Min(snapshot.Settings.MaximumPublicationBackoff.TotalSeconds,
            Math.Pow(2, Math.Clamp(attempt - 1, 0, 16)));
        return TimeSpan.FromSeconds(seconds * (0.8 + Random.Shared.NextDouble() * 0.2));
    }

    private async Task<T> UseAsync<T>(Func<ILocalTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        ILocalTransaction owner = await transactions.BeginAsync(databaseName,
            new LocalTransactionOptions { Isolation = TransactionIsolation.ReadCommitted }, cancellationToken).ConfigureAwait(false);
        return await MessagingTransaction.UseAsync(owner, databaseName, work).ConfigureAwait(false);
    }

    private bool Enter(bool isPump)
    {
        lock (gate)
        {
            if (closing)
            {
                return false;
            }
            if (isPump ? pumping : waiting)
            {
                throw new InvalidOperationException("One host owner invokes each messaging pump or idle wait sequentially.");
            }
            if (isPump)
            {
                pumping = true;
            }
            else
            {
                waiting = true;
            }
            active++;
            return true;
        }
    }

    private void Exit(bool isPump)
    {
        lock (gate)
        {
            if (isPump)
            {
                pumping = false;
            }
            else
            {
                waiting = false;
            }
            active--;
            if (closing && active == 0)
            {
                drained.TrySetResult();
            }
        }
    }
}
