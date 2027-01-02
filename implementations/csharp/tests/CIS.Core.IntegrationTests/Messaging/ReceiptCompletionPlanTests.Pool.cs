using CIS.Messaging;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class ReceiptCompletionPlanTests
{
    private sealed partial class Worker
    {
        private int[]? sessions;

        /// <summary>Lease both pooled connectors on each round. Only distinct owners may execute concurrently.</summary>
        private async Task<T[]> OnBothAsync<T>(Func<ILocalTransaction, int, Task<T>> run, bool concurrent = true)
        {
            await using var first = await factory.BeginAsync("Messaging", token);
            await using var second = await factory.BeginAsync("Messaging", token);
            int a = await BackendAsync(first);
            int b = await BackendAsync(second);
            Assert.AreNotEqual(a, b);

            int[] current = [Math.Min(a, b), Math.Max(a, b)];
            sessions ??= current;
            CollectionAssert.AreEqual(sessions, current);
            if (!concurrent)
            {
                return [await run(first, a), await run(second, b)];
            }

            return await Task.WhenAll(run(first, a), run(second, b));
        }

        private Task<int> BackendAsync(ILocalTransaction owner) =>
            owner.Context.UseAdoNetAsync((connection, _, _) => Task.FromResult(((NpgsqlConnection)connection).ProcessID), token);

        internal async Task RoundAsync(bool concurrent)
        {
            await OnBothAsync(async (owner, _) =>
            {
                await ExecuteAsync(owner, $"SET LOCAL ROLE {Writer}");
                await ClaimAndCompleteAsync(owner);
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
                return true;
            }, concurrent);
        }

        internal Task<(int Backend, bool Bounded, object Evidence)[]> CapturePoolAsync(bool concurrent) =>
            OnBothAsync(async (owner, backend) =>
            {
                var plan = await CaptureOnOwnerAsync(owner);
                return (backend, plan.Bounded, plan.Evidence);
            }, concurrent);

        /// <summary>Drive normal driver eviction with more distinct, twice-used commands than cache entries.</summary>
        internal Task<int[]> TurnOverAsync() =>
            OnBothAsync(async (owner, _) =>
            {
                await ExecuteAsync(owner, $"SET LOCAL ROLE {Writer}");
                const string count = """
                    SELECT count(*)::integer FROM pg_prepared_statements
                    WHERE statement LIKE 'WITH %' AND statement LIKE '%processing%'
                    """;
                Assert.IsTrue((int)(await ExecuteAsync(owner, count))! >= 2);
                for (int i = 0; i < 136; i++)
                {
                    string text = $"SELECT {i} AS turnover";
                    await ExecuteAsync(owner, text);
                    await ExecuteAsync(owner, text);
                }

                Assert.AreEqual(0, (int)(await ExecuteAsync(owner, count))!);
                int replaced = (int)(await ExecuteAsync(owner, """
                    SELECT count(*)::integer FROM pg_prepared_statements WHERE statement LIKE 'SELECT % AS turnover'
                    """))!;
                Assert.IsTrue(replaced > 0);
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
                return replaced;
            });

        /// <summary>Observe physical reuse after cleanup outside the measured pairs. The location never authorizes completion.</summary>
        internal Task<int[]> ReuseBlocksAsync() =>
            OnBothAsync(async (owner, _) =>
            {
                await ExecuteAsync(owner, $"SET LOCAL ROLE {Writer}");
                var attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
                var claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt, token);
                Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
                int block = (int)(await ExecuteAsync(owner, $"""
                    SELECT (ctid::text::point)[0]::integer FROM {fixture.Table("processing")}
                    WHERE message_id='{attempt.Key.MessageId}' AND claim_xid=pg_current_xact_id()
                    """))!;
                var completion = new MessageProcessingCompletion(attempt.Key, claim.Record!.Version, attempt.DeliveryOrdinal, attempt.Generation);
                Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, completion, token));
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
                return block;
            });
    }
}
