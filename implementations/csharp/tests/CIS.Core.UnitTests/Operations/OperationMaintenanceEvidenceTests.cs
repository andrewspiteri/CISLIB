using CIS.Operations;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Disposition = CIS.Operations.OperationMaintenanceDisposition;

namespace CIS.Tests.UnitTests.Operations;

[TestClass]
public sealed class OperationMaintenanceEvidenceTests
{
    private static readonly TransactionCompletion Committed = new(TransactionOutcome.Committed,
        TransactionEndReason.CommitRequested, true, false, false);
    private static readonly OperationMaintenanceContinuation Cursor =
        new(new("ledger", "production"), "Ledger", "operations", "scope", "Debit", "key");

    [TestMethod]
    public void OnlyCommittedCountsAreConfirmedEvenAtTheFullPageLimit()
    {
        var traversal = new OperationMaintenanceTraversal(256, 1, 2, 3);
        foreach (var completion in new[]
        {
            Committed,
            new TransactionCompletion(TransactionOutcome.Unknown, TransactionEndReason.CommitRequested, true, true, true),
            new TransactionCompletion(TransactionOutcome.NotCommitted, TransactionEndReason.RollbackRequested, false, true, true)
        })
        {
            var result = new OperationMaintenanceResult(Disposition.Executed, 249, 1, completion, traversal, Cursor);
            Assert.AreSame(Cursor, result.Continuation);
            Assert.AreEqual(249, result.CandidatePayloadsCleared);
            Assert.AreEqual(1, result.CandidateRowsDeleted);
            Assert.AreEqual(completion == Committed ? 249 : (int?)null, result.ConfirmedPayloadsCleared);
            Assert.AreEqual(completion == Committed ? 1 : (int?)null, result.ConfirmedRowsDeleted);
        }
        Assert.AreEqual(256, new OperationMaintenanceResult(Disposition.Executed, 0, 256, Committed).ConfirmedRowsDeleted);
        Assert.AreEqual(256, new OperationMaintenanceResult(Disposition.Executed, 256, 0, Committed).ConfirmedPayloadsCleared);
    }

    [TestMethod]
    public void TraversalCannotLoseDoubleCountOrOverflowACandidate()
    {
        foreach (var (count, skipped, held, incompatible) in new[]
        {
            (-1, 0, 0, 0), (257, 0, 0, 0), (1, -1, 0, 0), (1, 0, -1, 0), (1, 0, 0, -1),
            (2, 1, 1, 1), (255, int.MaxValue, 1, int.MaxValue)
        })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OperationMaintenanceTraversal(count, skipped, held, incompatible));
        }
        foreach (int limit in new[] { 0, 257 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OperationMaintenanceRequest("Debit", "scope", limit));
        }
        foreach (var (cleared, deleted) in new (int?, int?)[] { (null, 1), (1, null), (-1, 0), (0, -1), (257, 0), (0, 257), (128, 129) })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(Disposition.Executed, cleared, deleted, Committed));
        }
        Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(Disposition.Executed, 0, 0));
        Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(Disposition.Executed, 0, 0, Committed, null, Cursor));
        Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(Disposition.Executed, 1, 0, Committed, new(3, 0, 1, 0), Cursor));
    }

    [TestMethod]
    public void DeniedAndDisabledCallsCannotDiscloseCountsOrResumePositions()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OperationMaintenanceResult((Disposition)999));
        foreach (var disposition in new[] { Disposition.Denied, Disposition.Disabled })
        {
            var result = new OperationMaintenanceResult(disposition);
            Assert.IsNull(result.ConfirmedRowsDeleted);
            Assert.IsNull(result.ConfirmedPayloadsCleared);
            Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(disposition, 0));
            Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(disposition, null, 0));
            Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(disposition, null, null, Committed));
            Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(disposition, null, null, null, new(0, 0, 0, 0), null));
            Assert.ThrowsExactly<ArgumentException>(() => new OperationMaintenanceResult(disposition, null, null, null, null, Cursor));
        }
    }
}
