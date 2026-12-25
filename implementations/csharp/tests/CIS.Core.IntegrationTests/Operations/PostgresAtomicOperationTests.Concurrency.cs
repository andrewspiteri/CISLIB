using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresAtomicOperationTests
{
    [TestMethod]
    [DataRow(true, true, false)]
    [DataRow(true, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, true, true)]
    [DataRow(true, false, true)]
    [DataRow(false, true, true)]
    public async Task ContendingOriginalOrDomainRevisionObservesTheActualWinner(bool sameKey, bool commit, bool phased)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var otherScope = client.CreateScope();
            await using var first = await PrepareAsync(scope, "race");
            await using var second = await PrepareAsync(otherScope, sameKey ? "race" : "competitor");
            await using var observer = await admin.Source.OpenConnectionAsync();
            await using var winner = await client.Factory.BeginAsync("Ledger");
            await using var contender = await client.Factory.BeginAsync("Ledger");
            int blocker = await PostgresOperationFixture.PidAsync(winner.Context);
            int waiter = await PostgresOperationFixture.PidAsync(contender.Context);
            var proposed = await first.ApplyAsync(winner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, proposed.Execution.Disposition);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task<PostgreSqlAtomicResult<DebitReceipt>> waiting = second.ApplyAsync(contender.Context, timeout.Token);
            try
            {
                await PostgresOperationFixture.ConfirmBlockedAsync(observer, waiter, blocker);
                Assert.IsFalse(waiting.IsCompleted);
                if (commit)
                {
                    Assert.AreEqual(TransactionOutcome.Committed, (await winner.CommitAsync()).Outcome);
                }
            }
            finally
            {
                if (winner.Completion is null)
                {
                    await winner.RollbackAsync();
                }

                await waiting;
            }

            var actual = await waiting;
            if (!sameKey)
            {
                Assert.AreEqual(PostgreSqlAtomicFailure.Stale, actual.Failure);
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await contender.CommitAsync()).Outcome);
            }
            else if (commit)
            {
                Assert.AreEqual(OperationExecutionDisposition.Replayed, actual.Execution.Disposition);
                Assert.AreEqual(proposed.Execution.Decision!.Value, actual.Execution.Decision!.Value);
                Assert.IsNull(actual.Receipt);
                await contender.RollbackAsync();
            }
            else
            {
                Assert.AreEqual(OperationExecutionDisposition.Prepared, actual.Execution.Disposition);
                Assert.AreEqual(TransactionOutcome.Committed, (await contender.CommitAsync()).Outcome);
            }

            await CountsAsync(admin, 1, 1, 1, 1);
        }, phased: phased);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ConcurrentFiniteFirstUseAccountsOnlyCommittedEnvelopes(bool commitFirst)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var otherScope = client.CreateScope();
            await using var first = await PrepareAsync(scope, "create-alpha");
            await using var second = await PrepareAsync(otherScope, "create-beta", requested: "beta");
            await using var observer = await admin.Source.OpenConnectionAsync();
            await using var owner = await client.Factory.BeginAsync("Ledger");
            await using var other = await client.Factory.BeginAsync("Ledger");
            int blocker = await PostgresOperationFixture.PidAsync(owner.Context);
            int waiter = await PostgresOperationFixture.PidAsync(other.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, (await first.ApplyAsync(owner.Context)).Execution.Disposition);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var pending = second.ApplyAsync(other.Context, timeout.Token);
            try
            {
                await PostgresOperationFixture.ConfirmBlockedAsync(observer, waiter, blocker);
                if (commitFirst)
                {
                    Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
                }
            }
            finally
            {
                if (owner.Completion is null)
                {
                    await owner.RollbackAsync();
                }
                await pending;
            }

            Assert.AreEqual(OperationExecutionDisposition.Prepared, (await pending).Execution.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await other.CommitAsync()).Outcome);
            long count = commitFirst ? 2 : 1;
            await CountsAsync(admin, count, count, count, count);
        });
    }

    [TestMethod]
    public async Task IndependentScopesProgressWhileAnotherOriginalOwnsLocks()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, outbox, _) =>
        {
            await SequentialAsync(client, outbox, 0);
            await using var scope = client.CreateScope();
            await using var first = await PrepareAsync(scope, "same", expected: 1);
            await using var second = await PrepareAsync(scope, "same", requested: "beta");
            await using var held = await client.Factory.BeginAsync("Ledger");
            await using var independent = await client.Factory.BeginAsync("Ledger");
            Assert.AreEqual(OperationExecutionDisposition.Prepared, (await first.ApplyAsync(held.Context)).Execution.Disposition);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.AreEqual(OperationExecutionDisposition.Prepared, (await second.ApplyAsync(independent.Context, limit.Token)).Execution.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await independent.CommitAsync()).Outcome);
            await CountsAsync(admin, 2, 2, 2, 2);
            await held.RollbackAsync();
        }, capacity: null);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SharedHeaderUsesExactGenerationAndClosesWithLastAttachment(bool phased)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            var header = new OperationProtectionLocator("Reservation", "alpha", "shared", Guid.NewGuid());
            await using var first = await PrepareAsync(scope, "shared", protection: Protection("shared", header.GenerationId));
            await using var owner = await client.Factory.BeginAsync("Ledger");
            Assert.AreEqual(OperationExecutionDisposition.Prepared, (await first.ApplyAsync(owner.Context)).Execution.Disposition);
            await owner.CommitAsync();

            foreach (bool mismatch in new[] { true, false })
            {
                var target = mismatch ? new OperationProtectionLocator("Reservation", "alpha", "shared", Guid.NewGuid()) : header;
                var change = new OperationProtectionChangeRequest(
                    [OperationProtectionChange.CloseAndRelease(target), OperationProtectionChange.Attach(target, Policy)],
                    OperationProtectionTarget.Initial(new("Debit", "alpha", "last")));
                await using var final = await PrepareAsync(scope, "last", expected: 1, protection: change);
                await using var closing = await client.Factory.BeginAsync("Ledger");
                var execution = await final.ApplyAsync(closing.Context);
                Assert.AreEqual(mismatch ? PostgreSqlAtomicFailure.Protection : PostgreSqlAtomicFailure.None, execution.Failure);
                Assert.AreEqual(mismatch ? TransactionOutcome.NotCommitted : TransactionOutcome.Committed, (await closing.CommitAsync()).Outcome);
            }

            await using var observer = await admin.Source.OpenConnectionAsync();
            await using var query = observer.CreateCommand();
            query.CommandText = $"""
                SELECT count(*) FROM {admin.MembershipTable} m JOIN {admin.ProtectionTable} h USING(protection_id,generation_id)
                WHERE h.closed_recorded_at IS NOT NULL AND h.release_observed_at IS NULL
                """;
            Assert.AreEqual(2L, await query.ExecuteScalarAsync());
            var lookup = await scope.ServiceProvider.GetRequiredService<IDurableOperationService>()
                .GetResultAsync<DebitReceipt>(new("Debit", "alpha", "last"));
            Assert.AreEqual(OperationLookupDisposition.Found, lookup.Disposition);
        }, phased: phased);
    }
}
