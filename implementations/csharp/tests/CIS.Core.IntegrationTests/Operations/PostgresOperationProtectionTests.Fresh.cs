using CIS.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresOperationProtectionTests
{
    [TestMethod]
    [DataRow("closed", OperationProtectionChangeDisposition.Closed)]
    [DataRow("fingerprint", OperationProtectionChangeDisposition.InvalidBinding)]
    [DataRow("version", OperationProtectionChangeDisposition.Incompatible)]
    [DataRow("codec", OperationProtectionChangeDisposition.Incompatible)]
    [DataRow("missing", OperationProtectionChangeDisposition.InvalidBinding)]
    public async Task InitialMembershipRefusesAClosedOrUnverifiableOriginal(
        string fault, OperationProtectionChangeDisposition expected)
    {
        await using var fixture = await CreateAsync();
        await using var scope = fixture.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var header = Locator("guarded");
        if (fault == "closed")
        {
            await CreateProtectionAsync(fixture, operations, protections, header, "previous");
            await CloseAsync(fixture, protections, header);
        }

        var change = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(Lookup("new")),
            OperationProtectionChange.CreateAndAttach(header, ReservationContract));
        await using var owner = await fixture.Factory.BeginAsync("Ledger");
        var prepared = await PrepareAsync(fixture, operations, owner.Context, "new");
        if (fault == "codec")
        {
            fixture.Codec.RejectDecode = true;
        }
        else if (fault != "closed")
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
        int committed = fault == "closed" ? 1 : 0;
        Assert.AreEqual(new OperationTableCounts(committed, committed, committed), await fixture.CountsAsync(observer));
    }
}
