using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresAtomicOperationTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginalReceiptAndReplayAreIndependentOfCurrentDomainState(bool finite)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, login) =>
        {
            await using var scope = client.CreateScope();
            var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            await using var prepared = await PrepareAsync(scope, "exact");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var result = await prepared.ApplyAsync(owner.Context);
            Assert.AreEqual(PostgreSqlAtomicFailure.None, result.Failure);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, result.Execution.Disposition);
            Assert.IsNotNull(result.Receipt);
            Assert.AreEqual(finite, result.Receipt.DeliveryExpiry is not null);
            Assert.AreEqual(result.Times!.IncarnationId, result.Execution.Reference!.IncarnationId);
            Assert.IsNull(owner.Completion);
            await CountsAsync(admin, 0, 0, 0, 0);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => prepared.ApplyAsync(owner.Context));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => operations.ExecuteAsync<DebitInput, DebitReceipt>(
                owner.Context, PostgresOperationFixture.Request(key: "another"), client.HandleAsync));
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 1, 1, 1, 1);

            await using NpgsqlConnection connection = await admin.Source.OpenConnectionAsync();
            await using var evidence = new NpgsqlCommand($"""
                SELECT o.record_id=@record AND o.message_id=@message AND o.digest=@digest AND o.digest=sha256(o.envelope)
                    AND o.staged_xid=j.claim_xid AND j.incarnation_id=@incarnation AND j.recorded_at=@recorded
                    AND m.attached_at>=j.recorded_at AND j.membership_count=1
                FROM "{admin.Schema}_m".outbox o CROSS JOIN {admin.JournalTable} j
                JOIN {admin.MembershipTable} m USING(incarnation_id)
                """, connection);
            evidence.Parameters.AddWithValue("record", result.Receipt.RecordId);
            evidence.Parameters.AddWithValue("message", result.Receipt.MessageId);
            evidence.Parameters.AddWithValue("digest", result.Receipt.Digest.CopyBytes());
            evidence.Parameters.AddWithValue("incarnation", result.Execution.Reference.IncarnationId);
            evidence.Parameters.AddWithValue("recorded", result.Times.RecordedAtUtc!.Value);
            Assert.AreEqual(true, await evidence.ExecuteScalarAsync());
            await admin.ExecuteAsync($"REVOKE ALL ON \"{admin.Schema}\".counter FROM \"{login}\";");

            foreach (int amount in new[] { 10, 11 })
            {
                await using var replay = await PrepareAsync(scope, "exact", expected: 999, amount: amount);
                await using var second = await client.Factory.BeginAsync("Ledger");
                var again = await replay.ApplyAsync(second.Context);
                Assert.AreEqual(amount == 10 ? OperationExecutionDisposition.Replayed : OperationExecutionDisposition.KeyConflict,
                    again.Execution.Disposition);
                Assert.IsNull(again.Receipt);
                if (amount == 10)
                {
                    Assert.AreEqual(result.Execution.Decision!.Value, again.Execution.Decision!.Value);
                }
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await second.RollbackAsync()).Outcome);
            }

            var lookup = await operations.GetResultAsync<DebitReceipt>(new("Debit", "alpha", "exact"));
            Assert.AreEqual(OperationLookupDisposition.Found, lookup.Disposition);
            Assert.AreEqual(result.Execution.Decision!.Value, lookup.Decision!.Value);
            await CountsAsync(admin, 1, 1, 1, 1);
        }, capacity: finite ? 1048576 : null, finite: finite);
    }

    [TestMethod]
    public async Task StaleDeniedAbandonedRefusedAndWrongOwnerDoNotBecomeSuccessfulWork()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var abandoned = await PrepareAsync(scope, "abandoned");
            await abandoned.DisposeAsync();
            await using var stale = await PrepareAsync(scope, "refusal", expected: 3, accepted: false);
            await using var first = await client.Factory.BeginAsync("Ledger");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => abandoned.ApplyAsync(first.Context));
            Assert.AreEqual(PostgreSqlAtomicFailure.Stale, (await stale.ApplyAsync(first.Context)).Failure);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await first.CommitAsync()).Outcome);

            await using var denied = await PrepareAsync(scope, "denied");
            await using var second = await client.Factory.BeginAsync("Ledger");
            client.Authorizer.Allowed = false;
            Assert.AreEqual(PostgreSqlAtomicFailure.Denied, (await denied.ApplyAsync(second.Context)).Failure);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await second.CommitAsync()).Outcome);
            client.Authorizer.Allowed = true;

            await using var foreign = await PrepareAsync(scope, "wrong");
            await using var third = await admin.Factory.BeginAsync("Ledger");
            Assert.AreEqual(PostgreSqlAtomicFailure.Incompatible, (await foreign.ApplyAsync(third.Context)).Failure);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await third.CommitAsync()).Outcome);

            await using var cancelled = await PrepareAsync(scope, "early");
            await using var fourth = await client.Factory.BeginAsync("Ledger");
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.ApplyAsync(fourth.Context, new(true)));
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await fourth.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);

            await using var valid = await PrepareAsync(scope, "refusal", accepted: false);
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var refusal = await valid.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, refusal.Execution.Disposition);
            Assert.AreEqual(OperationBusinessDecision.Rejected, refusal.Execution.Decision!.Decision);
            Assert.IsNull(refusal.Receipt);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 1, 1, 0, 0);
        });
    }

    [TestMethod]
    [DataRow("capacity")]
    [DataRow("protection")]
    [DataRow("deployment")]
    [DataRow("cancel")]
    [DataRow("rollback")]
    [DataRow("finalize")]
    [DataRow("membership")]
    [DataRow("outbox")]
    public async Task FailureAtEachNativeTierRollsBackTheWholeOwner(string failure)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, login) =>
        {
            await using var scope = client.CreateScope();
            OperationProtectionChangeRequest? protection = failure == "protection"
                ? new([OperationProtectionChange.Attach(new("Reservation", "alpha", "missing", Guid.NewGuid()), Policy)],
                    OperationProtectionTarget.Initial(new("Debit", "alpha", "failed")))
                : null;
            await using var intent = await PrepareAsync(scope, "failed", protection: protection);
            if (failure == "deployment")
            {
                await admin.ExecuteAsync("BEGIN; " + Contract(admin.Schema, login).GetInstallationSql() + " COMMIT;");
            }
            if (failure is "finalize" or "membership" or "outbox")
            {
                string trigger = failure switch
                {
                    "finalize" => "UPDATE ON " + admin.JournalTable,
                    "membership" => "INSERT ON " + admin.MembershipTable,
                    _ => $"INSERT ON \"{admin.Schema}_m\".outbox"
                };
                await admin.ExecuteAsync($"""
                    CREATE FUNCTION "{admin.Schema}".abort_stage() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN RAISE EXCEPTION 'fixture failure'; END $$;
                    CREATE TRIGGER abort_stage BEFORE {trigger} FOR EACH ROW EXECUTE FUNCTION "{admin.Schema}".abort_stage();
                    """);
            }
            await using var owner = await client.Factory.BeginAsync("Ledger");
            if (failure is "finalize" or "membership" or "outbox")
            {
                var error = await Assert.ThrowsExactlyAsync<PostgresException>(() => intent.ApplyAsync(owner.Context));
                Assert.AreEqual("P0001", error.SqlState);
            }
            else
            {
                var result = await intent.ApplyAsync(owner.Context);
                Assert.AreEqual(failure switch
                {
                    "capacity" => PostgreSqlAtomicFailure.Capacity,
                    "protection" => PostgreSqlAtomicFailure.Protection,
                    "deployment" => PostgreSqlAtomicFailure.Incompatible,
                    _ => PostgreSqlAtomicFailure.None
                }, result.Failure);
            }

            if (failure == "cancel")
            {
                Assert.IsFalse((await owner.CommitAsync(new(true))).CommitAttempted);
            }
            else if (failure == "rollback")
            {
                await owner.RollbackAsync();
            }
            else
            {
                Assert.IsTrue(owner.Context.IsRollbackOnly);
                await owner.CommitAsync();
            }
            Assert.AreEqual(TransactionOutcome.NotCommitted, owner.Completion!.Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
        }, capacity: failure == "capacity" ? 1 : 1048576);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ActualCommitSurvivesLostAcknowledgementOrCleanupFault(bool lost)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var prepared = await PrepareAsync(scope, "recover");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var result = await prepared.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, result.Execution.Disposition);
            if (lost)
            {
                client.CommitBoundary!.FailAfterNextCommit();
            }
            else
            {
                client.CommitBoundary!.FailAfterNextTransactionDisposal();
            }
            var completion = await owner.CommitAsync();
            Assert.AreEqual(lost ? TransactionOutcome.Unknown : TransactionOutcome.Committed, completion.Outcome);
            Assert.AreEqual(1, client.CommitBoundary!.CommitInvocations);
            Assert.HasCount(1, completion.CleanupErrors);
            // After a real commit the simulated lost acknowledgement also makes the cleanup rollback fail.
            Assert.AreEqual(lost ? TransactionErrorPhase.Rollback : TransactionErrorPhase.TransactionDispose,
                completion.CleanupErrors[0].Phase);
            Assert.AreEqual(lost, completion.RollbackAttempted);
            var recovered = await scope.ServiceProvider.GetRequiredService<IDurableOperationService>()
                .GetResultAsync<DebitReceipt>(new("Debit", "alpha", "recover"));
            Assert.AreEqual(OperationLookupDisposition.Found, recovered.Disposition);
            Assert.AreEqual(result.Execution.Decision!.Value, recovered.Decision!.Value);
            await CountsAsync(admin, 1, 1, 1, 1);
        }, boundary: true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ActivatedOwnerUsesBothPreparedLayoutsAndRefusesAnInactiveScope(bool phased)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync();
        await WithRuntimeAsync(admin, async (client, outbox, _) =>
        {
            await using var scope = client.CreateScope();
            await using var denied = await PrepareAsync(scope, "pending", requested: "beta");
            await using var inactive = await client.Factory.BeginAsync("Ledger");
            Assert.AreEqual(PostgreSqlAtomicFailure.Incompatible, (await denied.ApplyAsync(inactive.Context)).Failure);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await inactive.CommitAsync()).Outcome);
            await SequentialAsync(client, outbox, 0);
            await MeasureOneAsync(client, outbox, 1, true);
            await using var replay = await PrepareAsync(scope, "counter-0000");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            Assert.AreEqual(OperationExecutionDisposition.Replayed, (await replay.ApplyAsync(owner.Context)).Execution.Disposition);
            await owner.RollbackAsync();
            await CountsAsync(admin, 2, 2, 2, 2);
        }, finite: true, online: true, phased: phased);
    }

    private static async Task CountsAsync(PostgresOperationFixture admin, long journals, long memberships, long messages, long revisions)
    {
        await using var connection = await admin.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT (SELECT count(*) FROM {admin.JournalTable}), (SELECT count(*) FROM {admin.MembershipTable}),
                (SELECT count(*) FROM "{admin.Schema}_m".outbox), (SELECT sum(revision)::bigint FROM "{admin.Schema}".counter),
                (SELECT count(*) FROM {admin.ProtectionTable}),
                (SELECT count(*) FROM "{admin.Schema}_m".storage_budget WHERE maximum_bytes IS NOT NULL AND retained_bytes<>
                    (SELECT coalesce(sum(encoded_length),0) FROM "{admin.Schema}_m".outbox))
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        Assert.AreEqual(journals, reader.GetInt64(0));
        Assert.AreEqual(memberships, reader.GetInt64(1));
        Assert.AreEqual(messages, reader.GetInt64(2));
        Assert.AreEqual(revisions, reader.GetInt64(3));
        Assert.AreEqual(memberships, reader.GetInt64(4));
        Assert.AreEqual(0L, reader.GetInt64(5));
    }
}
