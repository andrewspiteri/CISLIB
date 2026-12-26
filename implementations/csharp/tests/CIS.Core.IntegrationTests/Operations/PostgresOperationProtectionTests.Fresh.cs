using CIS.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresOperationProtectionTests
{
    /// <summary>Observes the provider dispatch and verifies the committed journal, generation and attachment clock.</summary>
    /// <example>Both a successful debit and a retained rejection can acquire one new protection on their original owner.</example>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task InitialCreationAndMembershipUseOneDispatchOnTheOriginalOwner(bool accepted)
    {
        await using var fixture = await CreateAsync(nativeCommitBoundary: true);
        await using var scope = fixture.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var header = Locator("fresh");
        var change = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(Lookup("debit")),
            OperationProtectionChange.CreateAndAttach(header, ReservationContract));
        await using var owner = await fixture.Factory.BeginAsync("Ledger");
        var prepared = await PrepareAsync(fixture, operations, owner.Context, "debit", accepted);
        var boundary = fixture.CommitBoundary!;
        int dispatches = 0;
        boundary.ExecuteScalarOverride = (command, token) =>
        {
            dispatches++;
            return command.ExecuteScalarAsync(token);
        };
        boundary.ExecuteReaderOverride = (command, behavior, token) =>
        {
            dispatches++;
            return command.ExecuteReaderAsync(behavior, token);
        };
        var result = await protections.ApplyAsync(owner.Context, change, initialOperation: prepared.Reference);
        Assert.AreEqual(1, dispatches);
        Assert.IsTrue(result.RequestedGuaranteeSatisfied);
        Assert.AreEqual(OperationProtectionChangeDisposition.Staged, result.Changes.Single().Disposition);
        Assert.AreEqual(header.GenerationId, result.Changes.Single().Header!.Reference.GenerationId);
        Assert.IsNull(owner.Completion);

        await using var observer = await fixture.Source.OpenConnectionAsync();
        Assert.AreEqual((0L, 0L), await ProtectionCountsAsync(observer, fixture));
        await CommitAsync(owner);
        Assert.AreEqual((1L, 1L), await ProtectionCountsAsync(observer, fixture));
        await using var receipt = new NpgsqlCommand($"""
            SELECT j.incarnation_id, m.generation_id, j.finalized AND j.membership_count=1
                AND m.attached_at >= j.recorded_at AND m.attached_at <= clock_timestamp()
                AND p.lifecycle_id='fresh' AND p.closed_recorded_at IS NULL
            FROM {fixture.JournalTable} AS j
            JOIN {fixture.MembershipTable} AS m USING (incarnation_id)
            JOIN {fixture.ProtectionTable} AS p USING (protection_id, generation_id)
            """, observer);
        await using var row = await receipt.ExecuteReaderAsync();
        Assert.IsTrue(await row.ReadAsync());
        Assert.AreEqual(prepared.Reference!.IncarnationId, row.GetGuid(0));
        Assert.AreEqual(header.GenerationId, row.GetGuid(1));
        Assert.IsTrue(row.GetBoolean(2));
        Assert.IsFalse(await row.ReadAsync());
    }

    /// <summary>Proves a concurrent creator sees the winning header under ReadCommitted and only attaches a compatible generation.</summary>
    /// <example>A waiter may create its own generation when the first creator rolls back.</example>
    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public async Task InitialCreationWaitsForTheWinnerBeforeResolvingItsGeneration(bool commitFirst, bool sameGeneration)
    {
        await using var fixture = await CreateAsync();
        await using var scope = fixture.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var firstHeader = Locator("shared");
        var nextHeader = sameGeneration ? firstHeader : Locator("shared");
        var firstChange = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(Lookup("first")),
            OperationProtectionChange.CreateAndAttach(firstHeader, ReservationContract));
        var nextChange = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(Lookup("next")),
            OperationProtectionChange.CreateAndAttach(nextHeader, ReservationContract));

        await using var first = await fixture.Factory.BeginAsync("Ledger");
        await using var next = await fixture.Factory.BeginAsync("Ledger");
        int firstPid = await PostgresOperationFixture.PidAsync(first.Context);
        int nextPid = await PostgresOperationFixture.PidAsync(next.Context);
        var original = await PrepareAsync(fixture, operations, first.Context, "first");
        var contender = await PrepareAsync(fixture, operations, next.Context, "next");
        Assert.IsTrue((await protections.ApplyAsync(first.Context, firstChange, initialOperation: original.Reference))
            .RequestedGuaranteeSatisfied);

        await using var observer = await fixture.Source.OpenConnectionAsync();
        using var cancellation = new CancellationTokenSource();
        var waiter = protections.ApplyAsync(next.Context, nextChange, initialOperation: contender.Reference,
            cancellationToken: cancellation.Token);
        try
        {
            await PostgresOperationFixture.ConfirmBlockedAsync(observer, nextPid, firstPid);
            Assert.IsFalse(waiter.IsCompleted);
            if (commitFirst)
            {
                await CommitAsync(first);
            }
            else
            {
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await first.RollbackAsync()).Outcome);
            }

            var result = await waiter;
            bool attach = !commitFirst || sameGeneration;
            Assert.AreEqual(attach, result.RequestedGuaranteeSatisfied);
            Assert.AreEqual(attach ? OperationProtectionChangeDisposition.Staged : OperationProtectionChangeDisposition.GenerationMismatch,
                result.Changes.Single().Disposition);
            Assert.AreEqual(!attach, next.Context.IsRollbackOnly);
            Assert.AreEqual(attach ? TransactionOutcome.Committed : TransactionOutcome.NotCommitted, (await next.CommitAsync()).Outcome);

            long committed = commitFirst && attach ? 2L : 1L;
            Assert.AreEqual(new OperationTableCounts(committed, committed, committed), await fixture.CountsAsync(observer));
            Assert.AreEqual((1L, committed), await ProtectionCountsAsync(observer, fixture));
            await using var retained = new NpgsqlCommand($"SELECT generation_id FROM {fixture.ProtectionTable}", observer);
            Assert.AreEqual(commitFirst ? firstHeader.GenerationId : nextHeader.GenerationId, await retained.ExecuteScalarAsync());
        }
        finally
        {
            await cancellation.CancelAsync();
            if (first.Completion is null)
            {
                await first.RollbackAsync();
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
    [DataRow("closed", OperationProtectionChangeDisposition.Closed)]
    [DataRow("fingerprint", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("version", OperationProtectionChangeDisposition.Incompatible)]
    [DataRow("codec", OperationProtectionChangeDisposition.Incompatible)]
    [DataRow("missing", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("wrong-owner", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("count", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("conflict-count", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("existing-member", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("missing-member", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("changed-policy", OperationProtectionChangeDisposition.PolicyMismatch)]
    [DataRow("changed-lifecycle", OperationProtectionChangeDisposition.InvalidBinding)]
    public async Task InitialMembershipRefusesAClosedOrUnverifiableOriginal(
        string fault, OperationProtectionChangeDisposition expected)
    {
        await using var fixture = await CreateAsync();
        await using var scope = fixture.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var header = Locator("guarded");
        if (fault is "closed" or "conflict-count")
        {
            await CreateProtectionAsync(fixture, operations, protections, header, "previous");
            if (fault == "closed")
            {
                await CloseAsync(fixture, protections, header);
            }
        }
        else if (fault == "existing-member")
        {
            await CreateProtectionAsync(fixture, operations, protections, Locator("other"), "previous");
        }
        else if (fault is "missing-member" or "changed-policy" or "changed-lifecycle")
        {
            // Make the database suppress the attachment or return a header with different policy or identity.
            string table = fault == "missing-member" ? fixture.MembershipTable : fixture.ProtectionTable;
            string action = fault switch
            {
                "missing-member" => "RETURN NULL;",
                "changed-lifecycle" => "NEW.lifecycle_id := 'different'; RETURN NEW;",
                _ => "NEW.policy_version := 27; RETURN NEW;"
            };
            await fixture.ExecuteAsync($"""
                CREATE FUNCTION "{fixture.Schema}".intercept_insert() RETURNS trigger LANGUAGE plpgsql
                    AS $fault$ BEGIN {action} END; $fault$;
                CREATE TRIGGER intercept_insert BEFORE INSERT ON {table}
                    FOR EACH ROW EXECUTE FUNCTION "{fixture.Schema}".intercept_insert();
                """);
        }

        var change = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(Lookup("new")),
            OperationProtectionChange.CreateAndAttach(header, ReservationContract));
        await using var owner = await fixture.Factory.BeginAsync("Ledger");
        var prepared = await PrepareAsync(fixture, operations, owner.Context, "new");
        if (fault == "codec")
        {
            fixture.Codec.RejectDecode = true;
        }
        else if (fault is not ("closed" or "missing-member" or "changed-policy" or "changed-lifecycle"))
        {
            // Fault injection by the fixture's table owner between finalization and the first attachment.
            await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = fault switch
                {
                    "missing" => $"DELETE FROM {fixture.JournalTable} WHERE idempotency_key='new'",
                    "version" => $"UPDATE {fixture.JournalTable} SET result_version=27 WHERE idempotency_key='new'",
                    "wrong-owner" => $"UPDATE {fixture.JournalTable} SET claim_xid='0'::xid8 WHERE idempotency_key='new'",
                    "count" or "conflict-count" => $"UPDATE {fixture.JournalTable} SET membership_count=1 WHERE idempotency_key='new'",
                    "existing-member" => $"""
                        INSERT INTO {fixture.MembershipTable} (incarnation_id, protection_id, generation_id, attached_at)
                        SELECT j.incarnation_id, p.protection_id, p.generation_id, clock_timestamp()
                        FROM {fixture.JournalTable} AS j CROSS JOIN {fixture.ProtectionTable} AS p
                        WHERE j.idempotency_key='new'
                        """,
                    _ => $"UPDATE {fixture.JournalTable} SET fingerprint_version=27 WHERE idempotency_key='new'"
                };
                Assert.AreEqual(1, await command.ExecuteNonQueryAsync(token));
            });
        }

        var result = await protections.ApplyAsync(owner.Context, change, initialOperation: prepared.Reference);
        Assert.IsFalse(result.RequestedGuaranteeSatisfied);
        Assert.AreEqual(expected, result.Changes.Single().Disposition);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
        await using var observer = await fixture.Source.OpenConnectionAsync();
        int committed = fault is "closed" or "existing-member" or "conflict-count" ? 1 : 0;
        Assert.AreEqual(new OperationTableCounts(committed, committed, committed), await fixture.CountsAsync(observer));
        Assert.AreEqual(((long)committed, (long)committed), await ProtectionCountsAsync(observer, fixture));
    }
}
