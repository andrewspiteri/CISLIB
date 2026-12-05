using System.Data.Common;
using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed partial class PostgresOperationProtectionTests
{
    private static readonly OperationContract ReservationContract = new("reservation-retention", 1);
    private static readonly OperationContract ReviewContract = new("review-retention", 1);
    private static readonly TimeSpan ShortBase = TimeSpan.FromTicks(1);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task InitialAttachmentAfterBaseExpiryCommitsOrRollsBackWithBusinessAndOutgoingRows(bool commit)
    {
        await using PostgresOperationFixture fixture = await CreateAsync();
        await using AsyncServiceScope scope = fixture.CreateScope();
        IDurableOperationService operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IOperationProtectionService protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        OperationProtectionLocator lifecycle = Locator("atomic");
        OperationLookupRequest lookup = Lookup("receipt");
        AuthorizedProtectionChange change = await AuthorizeAsync(protections,
            OperationProtectionTarget.Initial(lookup), OperationProtectionChange.CreateAndAttach(lifecycle, ReservationContract));

        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger");
        OperationExecution<DebitReceipt> prepared = await PrepareAsync(fixture, operations, owner.Context, "receipt");
        await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using DbCommand time = connection.CreateCommand();
            time.Transaction = transaction;
            time.CommandText = $"SELECT result_expires_at <= clock_timestamp() FROM {fixture.JournalTable}";
            Assert.AreEqual(true, await time.ExecuteScalarAsync(token));
        });
        OperationProtectionChangeResult staged = await protections.ApplyAsync(owner.Context, change, initialOperation: prepared.Reference);
        Assert.IsTrue(staged.RequestedGuaranteeSatisfied);
        Assert.AreEqual(OperationProtectionChangeDisposition.Staged, staged.Changes.Single().Disposition);
        Assert.IsNull(owner.Completion);

        await using NpgsqlConnection observer = await fixture.Source.OpenConnectionAsync();
        Assert.AreEqual(new OperationTableCounts(0, 0, 0), await fixture.CountsAsync(observer));
        Assert.AreEqual((0L, 0L), await ProtectionCountsAsync(observer, fixture));
        TransactionCompletion completion = commit ? await owner.CommitAsync() : await owner.RollbackAsync();
        Assert.AreEqual(commit ? TransactionOutcome.Committed : TransactionOutcome.NotCommitted, completion.Outcome);
        long expected = commit ? 1 : 0;
        Assert.AreEqual(new OperationTableCounts(expected, expected, expected), await fixture.CountsAsync(observer));
        Assert.AreEqual((expected, expected), await ProtectionCountsAsync(observer, fixture));

        OperationLookup<DebitReceipt> recovered = await operations.GetResultAsync<DebitReceipt>(lookup);
        if (commit)
        {
            Assert.AreEqual(OperationLookupDisposition.Found, recovered.Disposition);
            Assert.AreEqual(prepared.Reference, recovered.Reference);
            Assert.AreEqual(prepared.Decision?.Value, recovered.Decision?.Value);
            Assert.AreEqual(TransactionOutcome.NotCommitted, recovered.ReadScopeCompletion?.Outcome);
        }
        else
        {
            Assert.AreEqual(OperationLookupDisposition.NotFound, recovered.Disposition);
        }
    }

    [TestMethod]
    public async Task TwoProtectionsPreserveOriginalRejectionAndLongerTailAcrossCommittedClosures()
    {
        TimeSpan reservationTail = TimeSpan.FromSeconds(30);
        TimeSpan reviewTail = TimeSpan.FromMinutes(2);
        await using PostgresOperationFixture fixture = await CreateAsync(new(
            new(ReservationContract, reservationTail, reservationTail),
            new(ReviewContract, reviewTail, reviewTail + reviewTail)));
        await using AsyncServiceScope scope = fixture.CreateScope();
        IDurableOperationService operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IOperationProtectionService protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        IOperationProtectionMaintenance anchoring = scope.ServiceProvider.GetRequiredService<IOperationProtectionMaintenance>();
        IOperationRetentionMaintenance cleanup = scope.ServiceProvider.GetRequiredService<IOperationRetentionMaintenance>();
        OperationProtectionLocator reservation = Locator("shared");
        OperationProtectionLocator review = Locator("shared", "Review");
        OperationLookupRequest lookup = Lookup("rejected");
        AuthorizedProtectionChange protect = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(lookup),
            OperationProtectionChange.CreateAndAttach(review, ReviewContract),
            OperationProtectionChange.CreateAndAttach(reservation, ReservationContract));
        OperationExecution<DebitReceipt> rejected;
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger"))
        {
            rejected = await PrepareAsync(fixture, operations, owner.Context, "rejected", accepted: false);
            Assert.AreEqual(OperationBusinessDecision.Rejected, rejected.Decision!.Decision);
            Assert.IsTrue((await protections.ApplyAsync(owner.Context, protect, initialOperation: rejected.Reference))
                .RequestedGuaranteeSatisfied);
            await CommitAsync(owner);
        }

        await using AsyncServiceScope otherScope = fixture.CreateScope();
        IDurableOperationService fresh = otherScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        await using (ILocalTransaction replayOwner = await fixture.Factory.BeginAsync("Ledger"))
        {
            OperationExecution<DebitReceipt> replayed = await fresh.ExecuteAsync<DebitInput, DebitReceipt>(replayOwner.Context,
                PostgresOperationFixture.Request(key: "rejected", accepted: false), NeverExecute);
            Assert.AreEqual(OperationExecutionDisposition.Replayed, replayed.Disposition);
            Assert.AreEqual(rejected.Reference, replayed.Reference);
            Assert.AreEqual(rejected.Decision.Error, replayed.Decision?.Error);
        }
        Assert.AreEqual(0, (await cleanup.RunAsync(new("Debit", "alpha"))).ConfirmedRowsDeleted);

        OperationProtectionLocator duplicate = Locator("duplicate");
        AuthorizedProtectionChange retry = await AuthorizeAsync(protections,
            OperationProtectionTarget.Existing(lookup, rejected.Reference!),
            OperationProtectionChange.CreateAndAttach(reservation, ReservationContract));
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger"))
        {
            LockedOperationTarget bound = await BindAsync(protections, owner.Context, retry);
            OperationProtectionChangeResult repeated = await protections.ApplyAsync(owner.Context, retry, lockedTarget: bound);
            Assert.IsTrue(repeated.RequestedGuaranteeSatisfied);
            Assert.AreEqual(OperationProtectionChangeDisposition.AlreadyAttached, repeated.Changes.Single().Disposition);
            await CommitAsync(owner);
        }
        await CloseAsync(fixture, protections, reservation);
        OperationProtectionInspection pending = await protections.InspectAsync(OperationProtectionInspectionRequest.Header(reservation));
        Assert.AreEqual(OperationProtectionState.ClosedPendingAnchor, pending.Header?.State);
        Assert.IsNull(pending.Header?.ReleaseObservedAtUtc);
        OperationProtectionAnchorResult first = await anchoring.AnchorReleasedAsync(new("Reservation", "alpha"));
        Assert.AreEqual(1, first.ConfirmedAnchors);

        OperationProtectionInspection stillActive = await protections.InspectAsync(
            OperationProtectionInspectionRequest.Operation(lookup, rejected.Reference!));
        Assert.IsNotNull(stillActive.Memberships);
        Assert.HasCount(2, stillActive.Memberships);
        Assert.IsNull(stillActive.EffectiveTimes?.ResultExpiresAtUtc);
        Assert.AreEqual(rejected.Decision.Error, (await fresh.GetResultAsync<DebitReceipt>(lookup)).Decision?.Error);

        await CloseAsync(fixture, protections, review);
        OperationProtectionAnchorResult second = await anchoring.AnchorReleasedAsync(new("Review", "alpha"));
        Assert.AreEqual(1, second.ConfirmedAnchors);
        OperationProtectionInspection anchored = await protections.InspectAsync(
            OperationProtectionInspectionRequest.Operation(lookup, rejected.Reference!));
        Assert.IsNotNull(anchored.Memberships);
        Assert.HasCount(2, anchored.Memberships);
        OperationProtectionHeader anchoredReview = anchored.Memberships.Single(item => item.Header.Reference.Kind == "Review").Header;
        Assert.AreEqual(OperationProtectionState.ClosedAnchored, anchoredReview.State);
        Assert.IsTrue(anchoredReview.ReleaseObservedAtUtc >= anchoredReview.ClosedRecordedAtUtc);
        Assert.AreEqual(anchoredReview.ReleaseObservedAtUtc + reviewTail, anchored.EffectiveTimes?.ResultExpiresAtUtc);
        Assert.AreEqual(anchoredReview.ReleaseObservedAtUtc + reviewTail + reviewTail, anchored.EffectiveTimes?.ProtectionExpiresAtUtc);
        Assert.IsTrue(anchored.BaseTimes?.IsResultExpired == true);
        Assert.AreEqual(0, (await anchoring.AnchorReleasedAsync(new("Review", "alpha"))).ConfirmedAnchors);
        Assert.AreEqual(anchoredReview.ReleaseObservedAtUtc, (await protections.InspectAsync(
            OperationProtectionInspectionRequest.Header(review))).Header?.ReleaseObservedAtUtc);

        fixture.Authorizer.Allowed = false;
        OperationProtectionAuthorization denied = await protections.AuthorizeChangeAsync(
            new([OperationProtectionChange.CloseAndRelease(duplicate)]));
        Assert.AreEqual(OperationProtectionAuthorizationDisposition.Denied, denied.Disposition);
        Assert.IsNull(denied.Change);
        Assert.AreEqual("account-alpha", fixture.Authorizer.Target?.ResourceIdentifier);
    }

    [TestMethod]
    public async Task CommittedReleaseGetsAnAnchorAfterTheOriginalCloseDelayAndRecoversUnknownWithoutRefreshingIt()
    {
        TimeSpan tail = TimeSpan.FromMilliseconds(40);
        await using PostgresOperationFixture fixture = await CreateAsync(
            new(new(ReservationContract, tail, tail), new(ReviewContract, tail, tail)), nativeCommitBoundary: true);
        await using AsyncServiceScope scope = fixture.CreateScope();
        IDurableOperationService operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IOperationProtectionService protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        IOperationProtectionMaintenance anchoring = scope.ServiceProvider.GetRequiredService<IOperationProtectionMaintenance>();
        NativeCommitBoundarySource boundary = fixture.CommitBoundary!;
        OperationProtectionLocator lifecycle = Locator("slow-close");
        await CreateProtectionAsync(fixture, operations, protections, lifecycle, "receipt");

        AuthorizedProtectionChange close = await AuthorizeAsync(protections, null, OperationProtectionChange.CloseAndRelease(lifecycle));
        await using ILocalTransaction closing = await fixture.Factory.BeginAsync("Ledger");
        OperationProtectionChangeResult staged = await protections.ApplyAsync(closing.Context, close);
        OperationProtectionHeader header = staged.Changes.Single().Header!;
        DateTimeOffset closedRecordedAt = header.ClosedRecordedAtUtc!.Value;
        Assert.IsNull(header.ReleaseObservedAtUtc);

        await using NpgsqlConnection observer = await fixture.Source.OpenConnectionAsync();
        await PastAsync(observer, closedRecordedAt + tail);
        Assert.AreEqual(OperationProtectionState.Active,
            (await protections.InspectAsync(OperationProtectionInspectionRequest.Header(lifecycle))).Header?.State);
        Assert.AreEqual(0, (await anchoring.AnchorReleasedAsync(new("Reservation", "alpha"))).ConfirmedAnchors);
        boundary.FailAfterNextCommit();
        TransactionCompletion unknownClose = await closing.CommitAsync();
        Assert.AreEqual(TransactionOutcome.Unknown, unknownClose.Outcome);
        Assert.AreEqual(OperationProtectionState.ClosedPendingAnchor,
            (await protections.InspectAsync(OperationProtectionInspectionRequest.Header(lifecycle))).Header?.State);
        Assert.AreEqual(OperationLookupDisposition.Found,
            (await operations.GetResultAsync<DebitReceipt>(Lookup("receipt"))).Disposition);

        boundary.FailAfterNextCommit();
        OperationProtectionAnchorResult unknownAnchor = await anchoring.AnchorReleasedAsync(new("Reservation", "alpha"));
        Assert.AreEqual(TransactionOutcome.Unknown, unknownAnchor.Completion?.Outcome);
        Assert.AreEqual(1, unknownAnchor.CandidateAnchors);
        Assert.IsNull(unknownAnchor.ConfirmedAnchors);
        OperationProtectionInspection observed = await protections.InspectAsync(OperationProtectionInspectionRequest.Header(lifecycle));
        Assert.AreEqual(OperationProtectionState.ClosedAnchored, observed.Header?.State);
        Assert.AreEqual(closedRecordedAt, observed.Header?.ClosedRecordedAtUtc);
        DateTimeOffset anchor = observed.Header!.ReleaseObservedAtUtc!.Value;
        Assert.IsTrue(anchor >= closedRecordedAt + tail);

        AuthorizedProtectionChange freshClose = await AuthorizeAsync(protections, null, OperationProtectionChange.CloseAndRelease(lifecycle));
        await using (ILocalTransaction retry = await fixture.Factory.BeginAsync("Ledger"))
        {
            OperationProtectionChangeResult repeated = await protections.ApplyAsync(retry.Context, freshClose);
            Assert.IsTrue(repeated.RequestedGuaranteeSatisfied);
            Assert.AreEqual(OperationProtectionChangeDisposition.AlreadyClosed, repeated.Changes.Single().Disposition);
            await CommitAsync(retry);
        }
        Assert.AreEqual(0, (await anchoring.AnchorReleasedAsync(new("Reservation", "alpha"))).ConfirmedAnchors);
        Assert.AreEqual(anchor, (await protections.InspectAsync(OperationProtectionInspectionRequest.Header(lifecycle))).Header?.ReleaseObservedAtUtc);
        await PastAsync(observer, anchor + tail);
        Assert.AreEqual(OperationLookupDisposition.ResultExpired,
            (await operations.GetResultAsync<DebitReceipt>(Lookup("receipt"))).Disposition);
        Assert.AreEqual(TransactionOutcome.Unknown, unknownClose.Outcome);
    }

    [TestMethod]
    public async Task CleanupPagesPastProtectedRowsAndOldReferencesCannotAttachToAReusedKey()
    {
        await using PostgresOperationFixture fixture = await CreateAsync(new(
            new(ReservationContract, ShortBase, ShortBase), new(ReviewContract, ShortBase, ShortBase)));
        await using AsyncServiceScope scope = fixture.CreateScope();
        IDurableOperationService operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IOperationProtectionService protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        IOperationProtectionMaintenance anchoring = scope.ServiceProvider.GetRequiredService<IOperationProtectionMaintenance>();
        IOperationRetentionMaintenance cleanup = scope.ServiceProvider.GetRequiredService<IOperationRetentionMaintenance>();
        OperationProtectionLocator original = Locator("original");
        OperationProtectionLocator holding = Locator("holding");
        await CreateProtectionAsync(fixture, operations, protections, holding, "a-protected");
        OperationReference old = await CreateProtectionAsync(fixture, operations, protections, original, "z-reusable");
        await CloseAsync(fixture, protections, original);
        Assert.AreEqual(1, (await anchoring.AnchorReleasedAsync(new("Reservation", "alpha"))).ConfirmedAnchors);

        OperationMaintenanceResult first = await cleanup.RunAsync(new("Debit", "alpha", maximumRows: 1));
        Assert.AreEqual(0, first.ConfirmedRowsDeleted);
        Assert.AreEqual(1, first.Traversal?.Considered);
        Assert.AreEqual(1, first.Traversal?.Protected);
        Assert.IsNotNull(first.Continuation);
        OperationMaintenanceResult second = await cleanup.RunAsync(new("Debit", "alpha", 1, first.Continuation));
        Assert.AreEqual(1, second.ConfirmedRowsDeleted);
        Assert.AreEqual(OperationLookupDisposition.NotFound,
            (await operations.GetResultAsync<DebitReceipt>(Lookup("z-reusable"))).Disposition);
        OperationProtectionInspection fence = await protections.InspectAsync(OperationProtectionInspectionRequest.Header(original));
        Assert.AreEqual(OperationProtectionState.ClosedAnchored, fence.Header?.State);
        OperationProtectionInspection members = await protections.InspectAsync(OperationProtectionInspectionRequest.Members(original));
        Assert.IsNotNull(members.Memberships);
        Assert.HasCount(0, members.Memberships);

        OperationProtectionLocator later = Locator("later");
        OperationReference replacement = await CreateProtectionAsync(fixture, operations, protections, later, "z-reusable");
        Assert.AreEqual(old.Identity, replacement.Identity);
        Assert.AreNotEqual(old.IncarnationId, replacement.IncarnationId);
        AuthorizedProtectionChange stale = await AuthorizeAsync(protections,
            OperationProtectionTarget.Existing(Lookup("z-reusable"), old),
            OperationProtectionChange.Attach(holding, ReservationContract));
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger"))
        {
            OperationProtectionLockResult binding = await protections.LockTargetAsync(owner.Context, stale);
            Assert.AreEqual(OperationProtectionChangeDisposition.StaleOperation, binding.Disposition);
            Assert.IsNull(binding.Target);
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
        }

        OperationProtectionLocator wrongGeneration = Locator("original");
        AuthorizedProtectionChange delayed = await AuthorizeAsync(protections, null,
            OperationProtectionChange.CloseAndRelease(wrongGeneration));
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger"))
        {
            OperationProtectionChangeResult refused = await protections.ApplyAsync(owner.Context, delayed);
            Assert.AreEqual(OperationProtectionChangeDisposition.GenerationMismatch, refused.Changes.Single().Disposition);
            Assert.IsFalse(refused.RequestedGuaranteeSatisfied);
            Assert.IsTrue(owner.Context.IsRollbackOnly);
        }
        Assert.AreEqual(replacement, (await operations.GetResultAsync<DebitReceipt>(Lookup("z-reusable"))).Reference);
    }

    [TestMethod]
    public async Task AttachmentWaitingOnAClosingHeaderRefusesTheNewMembershipAndPoisonsRelatedWrites()
    {
        await using PostgresOperationFixture fixture = await CreateAsync();
        await using AsyncServiceScope scope = fixture.CreateScope();
        IDurableOperationService operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IOperationProtectionService protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        OperationProtectionLocator closingHeader = Locator("a-close");
        OperationProtectionLocator heldHeader = Locator("z-keep");
        await CreateProtectionAsync(fixture, operations, protections, closingHeader, "first");
        OperationReference held = await CreateProtectionAsync(fixture, operations, protections, heldHeader, "second");
        AuthorizedProtectionChange close = await AuthorizeAsync(protections, null,
            OperationProtectionChange.CloseAndRelease(closingHeader));
        AuthorizedProtectionChange attach = await AuthorizeAsync(protections,
            OperationProtectionTarget.Existing(Lookup("second"), held),
            OperationProtectionChange.Attach(closingHeader, ReservationContract));

        await using ILocalTransaction closing = await fixture.Factory.BeginAsync("Ledger");
        await using ILocalTransaction attaching = await fixture.Factory.BeginAsync("Ledger");
        int closingPid = await PostgresOperationFixture.PidAsync(closing.Context);
        int attachingPid = await PostgresOperationFixture.PidAsync(attaching.Context);
        Assert.IsTrue((await protections.ApplyAsync(closing.Context, close)).RequestedGuaranteeSatisfied);
        LockedOperationTarget bound = await BindAsync(protections, attaching.Context, attach);
        await fixture.HandleAsync(attaching.Context, new("account-alpha", 25, true), CancellationToken.None);

        await using NpgsqlConnection observer = await fixture.Source.OpenConnectionAsync();
        using var cancellation = new CancellationTokenSource();
        Task<OperationProtectionChangeResult> waiter = protections.ApplyAsync(attaching.Context, attach,
            lockedTarget: bound, cancellationToken: cancellation.Token);
        try
        {
            await PostgresOperationFixture.ConfirmBlockedAsync(observer, attachingPid, closingPid);
            Assert.IsFalse(waiter.IsCompleted);
            await CommitAsync(closing);
            OperationProtectionChangeResult refusal = await waiter;
            Assert.AreEqual(OperationProtectionChangeDisposition.Closed, refusal.Changes.Single().Disposition);
            Assert.IsFalse(refusal.RequestedGuaranteeSatisfied);
            Assert.IsTrue(attaching.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await attaching.CommitAsync()).Outcome);
            Assert.AreEqual(new OperationTableCounts(2, 2, 2), await fixture.CountsAsync(observer));
            Assert.AreEqual((2L, 2L), await ProtectionCountsAsync(observer, fixture));
        }
        finally
        {
            await cancellation.CancelAsync();
            if (closing.Completion is null)
            {
                await closing.RollbackAsync();
            }
            try
            {
                await waiter;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
        }
    }

    [TestMethod]
    public async Task LookupWaitsForAnAttachmentAndObservesThePreservedOriginalAfterBaseExpiry()
    {
        TimeSpan baseDuration = TimeSpan.FromSeconds(6);
        await using PostgresOperationFixture fixture = await PostgresOperationFixture.CreateAsync(
            retention: new(baseDuration, baseDuration), lifecycle: Policies());
        await using AsyncServiceScope scope = fixture.CreateScope();
        await using AsyncServiceScope readerScope = fixture.CreateScope();
        IDurableOperationService operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IDurableOperationService reader = readerScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IOperationProtectionService protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        await using NpgsqlConnection observer = await fixture.Source.OpenConnectionAsync();
        OperationLookupRequest lookup = Lookup("receipt");
        OperationExecution<DebitReceipt> original;
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger"))
        {
            original = await PrepareAsync(fixture, operations, owner.Context, "receipt");
            await CommitAsync(owner);
        }

        OperationReference reference = original.Reference!;
        OperationProtectionInspection initial = await protections.InspectAsync(OperationProtectionInspectionRequest.Operation(lookup, reference));
        Assert.AreEqual(OperationProtectionInspectionDisposition.Found, initial.Disposition);
        DateTimeOffset baseDeadline = initial.BaseTimes?.ResultExpiresAtUtc
            ?? throw new AssertFailedException("The original operation has a finite database deadline.");
        Assert.AreEqual(baseDeadline, initial.EffectiveTimes?.ResultExpiresAtUtc);
        OperationProtectionLocator lifecycle = Locator("concurrent-attachment");
        AuthorizedProtectionChange change = await AuthorizeAsync(protections, OperationProtectionTarget.Existing(lookup, reference),
            OperationProtectionChange.CreateAndAttach(lifecycle, ReservationContract));
        await using ILocalTransaction attachment = await fixture.Factory.BeginAsync("Ledger");
        int attachmentPid = await PostgresOperationFixture.PidAsync(attachment.Context);
        LockedOperationTarget bound = await BindAsync(protections, attachment.Context, change);
        OperationProtectionChangeResult staged = await protections.ApplyAsync(attachment.Context, change, lockedTarget: bound);
        Assert.IsTrue(staged.RequestedGuaranteeSatisfied);
        Assert.AreEqual(OperationProtectionChangeDisposition.Staged, staged.Changes.Single().Disposition);

        using var cancellation = new CancellationTokenSource();
        Task<OperationLookup<DebitReceipt>> pending = reader.GetResultAsync<DebitReceipt>(lookup, cancellation.Token);
        try
        {
            await PostgresOperationFixture.FindBlockedBackendAsync(observer, attachmentPid);
            Assert.IsFalse(pending.IsCompleted);
            await PastAsync(observer, baseDeadline);
            Assert.IsFalse(pending.IsCompleted);
            await CommitAsync(attachment);

            OperationLookup<DebitReceipt> found = await pending;
            Assert.AreEqual(OperationLookupDisposition.Found, found.Disposition);
            Assert.AreEqual(reference, found.Reference);
            Assert.AreEqual(original.Decision?.Value, found.Decision?.Value);
            Assert.AreEqual(TransactionOutcome.NotCommitted, found.ReadScopeCompletion?.Outcome);
        }
        finally
        {
            await cancellation.CancelAsync();
            if (attachment.Completion is null)
            {
                await attachment.RollbackAsync();
            }
            try
            {
                await pending;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
        }
    }

    [TestMethod]
    public async Task MissingRequiredMembershipKeepsOriginalEvidenceAndBlocksReplayAndCleanup()
    {
        await using PostgresOperationFixture fixture = await CreateAsync();
        await using AsyncServiceScope scope = fixture.CreateScope();
        IDurableOperationService operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        IOperationProtectionService protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        IOperationRetentionMaintenance cleanup = scope.ServiceProvider.GetRequiredService<IOperationRetentionMaintenance>();
        OperationProtectionLocator lifecycle = Locator("corrupt");
        OperationReference retained = await CreateProtectionAsync(fixture, operations, protections, lifecycle, "receipt");
        await fixture.ExecuteAsync($"DELETE FROM {fixture.MembershipTable}");

        Assert.AreEqual(OperationLookupDisposition.Unavailable,
            (await operations.GetResultAsync<DebitReceipt>(Lookup("receipt"))).Disposition);
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger"))
        {
            OperationExecution<DebitReceipt> replay = await operations.ExecuteAsync<DebitInput, DebitReceipt>(owner.Context,
                PostgresOperationFixture.Request(key: "receipt"), NeverExecute);
            Assert.AreEqual(OperationExecutionDisposition.Incompatible, replay.Disposition);
        }
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger"))
        {
            OperationExecution<DebitReceipt> conflict = await operations.ExecuteAsync<DebitInput, DebitReceipt>(owner.Context,
                PostgresOperationFixture.Request(amount: 11, key: "receipt"), NeverExecute);
            Assert.AreEqual(OperationExecutionDisposition.KeyConflict, conflict.Disposition);
        }
        OperationMaintenanceResult batch = await cleanup.RunAsync(new("Debit", "alpha"));
        Assert.AreEqual(1, batch.Traversal?.Incompatible);
        Assert.AreEqual(0, batch.ConfirmedPayloadsCleared);
        Assert.AreEqual(0, batch.ConfirmedRowsDeleted);
        await using NpgsqlConnection observer = await fixture.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT octet_length(result_payload) FROM {fixture.JournalTable} WHERE incarnation_id = @incarnation
            """, observer);
        command.Parameters.AddWithValue("incarnation", retained.IncarnationId);
        Assert.AreEqual(20, await command.ExecuteScalarAsync());
    }

    [TestMethod]
    public async Task MigratingLegacyRowsPreservesOriginalEvidenceAndFencesOldAdapters()
    {
        await using PostgresOperationFixture original = await PostgresOperationFixture.CreateAsync();
        await using AsyncServiceScope originalScope = original.CreateScope();
        IDurableOperationService oldOperations = originalScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        OperationExecution<DebitReceipt> prepared;
        await using (ILocalTransaction owner = await original.Factory.BeginAsync("Ledger"))
        {
            prepared = await oldOperations.ExecuteAsync<DebitInput, DebitReceipt>(owner.Context,
                PostgresOperationFixture.Request(key: "legacy"), original.HandleAsync);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, prepared.Disposition);
            Assert.IsNull(prepared.Reference);
            await CommitAsync(owner);
        }

        await using NpgsqlConnection observer = await original.Source.OpenConnectionAsync();
        string oldEvidence = await OriginalEvidenceAsync(observer, original);
        await original.ExecuteAsync(PostgreSqlOperationSchema.GetLifecycleMigrationSql(original.Schema));
        Assert.AreEqual(oldEvidence, await OriginalEvidenceAsync(observer, original));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => oldOperations.GetResultAsync<DebitReceipt>(Lookup("legacy")));

        await using PostgresOperationFixture upgraded = await PostgresOperationFixture.ReopenAsync(original, Policies(acceptNew: false));
        await using AsyncServiceScope upgradedScope = upgraded.CreateScope();
        IDurableOperationService current = upgradedScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        OperationLookup<DebitReceipt> found = await current.GetResultAsync<DebitReceipt>(Lookup("legacy"));
        Assert.AreEqual(OperationLookupDisposition.Found, found.Disposition);
        Assert.AreEqual(prepared.Decision?.Value, found.Decision?.Value);
        Assert.IsNotNull(found.Reference);
        Assert.AreNotEqual(Guid.Empty, found.Reference.IncarnationId);
        IOperationProtectionService protections = upgradedScope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        OperationProtectionInspection status = await protections.InspectAsync(
            OperationProtectionInspectionRequest.Operation(Lookup("legacy"), found.Reference));
        Assert.IsNotNull(status.Memberships);
        Assert.HasCount(0, status.Memberships);
        Assert.IsNull(status.EffectiveTimes?.ResultExpiresAtUtc);
        Assert.IsNull(status.EffectiveTimes?.ProtectionExpiresAtUtc);
    }

    private static Task<PostgresOperationFixture> CreateAsync(OperationLifecycleFixtureOptions? options = null,
        bool nativeCommitBoundary = false) => PostgresOperationFixture.CreateAsync(
            retention: new(ShortBase, ShortBase), nativeCommitBoundary: nativeCommitBoundary, lifecycle: options ?? Policies());

    private static OperationLifecycleFixtureOptions Policies(bool acceptNew = true) => new(
        new(ReservationContract, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)),
        new(ReviewContract, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)), acceptNew);

    private static OperationLookupRequest Lookup(string key) => new("Debit", "alpha", key);

    private static OperationProtectionLocator Locator(string id, string kind = "Reservation") =>
        new(kind, "alpha", id, Guid.NewGuid());

    private static async Task<AuthorizedProtectionChange> AuthorizeAsync(IOperationProtectionService protections,
        OperationProtectionTarget? target, params OperationProtectionChange[] changes)
    {
        OperationProtectionAuthorization result = await protections.AuthorizeChangeAsync(new(changes, target));
        Assert.AreEqual(OperationProtectionAuthorizationDisposition.Authorized, result.Disposition);
        Assert.IsNotNull(result.Change);
        return result.Change;
    }

    private static async Task<LockedOperationTarget> BindAsync(IOperationProtectionService protections,
        ILocalTransactionContext context, AuthorizedProtectionChange change)
    {
        OperationProtectionLockResult result = await protections.LockTargetAsync(context, change);
        Assert.AreEqual(OperationProtectionChangeDisposition.Locked, result.Disposition);
        Assert.IsNotNull(result.Target);
        return result.Target;
    }

    private static async Task<OperationExecution<DebitReceipt>> PrepareAsync(PostgresOperationFixture fixture,
        IDurableOperationService operations, ILocalTransactionContext context, string key, bool accepted = true)
    {
        OperationExecution<DebitReceipt> prepared = await operations.ExecuteAsync<DebitInput, DebitReceipt>(context,
            PostgresOperationFixture.Request(key: key, accepted: accepted), fixture.HandleAsync);
        Assert.AreEqual(OperationExecutionDisposition.Prepared, prepared.Disposition);
        Assert.IsNotNull(prepared.Reference);
        return prepared;
    }

    private static async Task<OperationReference> CreateProtectionAsync(PostgresOperationFixture fixture,
        IDurableOperationService operations, IOperationProtectionService protections, OperationProtectionLocator locator, string key)
    {
        AuthorizedProtectionChange change = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(Lookup(key)),
            OperationProtectionChange.CreateAndAttach(locator, ReservationContract));
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger");
        OperationExecution<DebitReceipt> prepared = await PrepareAsync(fixture, operations, owner.Context, key);
        Assert.IsTrue((await protections.ApplyAsync(owner.Context, change, initialOperation: prepared.Reference)).RequestedGuaranteeSatisfied);
        await CommitAsync(owner);
        return prepared.Reference!;
    }

    private static async Task CloseAsync(PostgresOperationFixture fixture, IOperationProtectionService protections,
        OperationProtectionLocator locator)
    {
        AuthorizedProtectionChange change = await AuthorizeAsync(protections, null, OperationProtectionChange.CloseAndRelease(locator));
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Ledger");
        OperationProtectionChangeResult staged = await protections.ApplyAsync(owner.Context, change);
        Assert.IsTrue(staged.RequestedGuaranteeSatisfied);
        Assert.AreEqual(OperationProtectionChangeDisposition.Staged, staged.Changes.Single().Disposition);
        await CommitAsync(owner);
    }

    private static async Task CommitAsync(ILocalTransaction owner)
    {
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
    }

    private static Task<OperationDecision<DebitReceipt>> NeverExecute(ILocalTransactionContext context, DebitInput input,
        CancellationToken cancellationToken) => throw new AssertFailedException("The retained key must not invoke the handler.");

    private static async Task<(long Headers, long Memberships)> ProtectionCountsAsync(NpgsqlConnection observer,
        PostgresOperationFixture fixture)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT (SELECT count(*) FROM {fixture.ProtectionTable}), (SELECT count(*) FROM {fixture.MembershipTable})
            """, observer);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static async Task PastAsync(NpgsqlConnection observer, DateTimeOffset deadline)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var command = new NpgsqlCommand("SELECT clock_timestamp() >= @deadline", observer);
        command.Parameters.AddWithValue("deadline", deadline);
        while (await command.ExecuteScalarAsync(cancellation.Token) is false)
        {
            // The PostgreSQL clock decides eligibility. The delay only spaces observer traffic.
            await Task.Delay(TimeSpan.FromMilliseconds(5), cancellation.Token);
        }
    }

    private static async Task<string> OriginalEvidenceAsync(NpgsqlConnection observer, PostgresOperationFixture fixture)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT jsonb_build_array(recorded_at, result_expires_at, protection_expires_at, result_payload, fingerprint,
                result_contract, result_version, business_decision, error_code, error_message)::text FROM {fixture.JournalTable}
            """, observer);
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
