using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresAtomicOperationTests
{
    [TestMethod]
    public async Task RegistrationIsPassiveAndCannotReplaceAnExistingParticipantOrInventAProvider()
    {
        static PostgreSqlAtomicContract Build(Guid generation, int limit) =>
            new("Debit", "Ledger", "test", "ops", "messages", "participant", "update_counter", "actor", generation, "updates", limit);

        Assert.ThrowsExactly<ArgumentException>(() => Build(Guid.Empty, 12));
        Assert.ThrowsExactly<ArgumentException>(() => Build(Guid.NewGuid(), 0));
        Assert.ThrowsExactly<ArgumentException>(() => Build(Guid.NewGuid(), 20_971_521));
        var contract = Build(Guid.NewGuid(), 20_971_520);
        var services = new ServiceCollection();
        services.AddCisPostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(contract, Encode);
        Assert.ThrowsExactly<ArgumentException>(() =>
            services.AddCisPostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(contract, Encode));
        await using var container = services.BuildServiceProvider();
        await using var scope = container.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredKeyedService<
            PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
        var result = await service.PrepareAsync(PostgresOperationFixture.Request(), _ => throw new AssertFailedException());
        Assert.IsNull(result.Prepared);
        Assert.AreEqual(PostgreSqlAtomicFailure.Incompatible, result.Failure);

        var request = PostgresOperationFixture.Request();
        Assert.AreEqual(PostgreSqlOriginalDisposition.Incompatible, (await service.ClassifyOriginalAsync(request)).Disposition);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => service.ClassifyOriginalAsync(null!));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.ClassifyOriginalAsync(new("Other", "alpha", "other", request.Input)));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => service.ClassifyOriginalAsync(request, new(true)));
    }

    [TestMethod]
    public async Task PrepareRefusesMismatchedInputAbsentAuthorityAndPressureWithoutLeakingAdmission()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, outbox, login) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var service = provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            var contract = provider.GetRequiredKeyedService<PostgreSqlAtomicContract>("Debit");
            var request = PostgresOperationFixture.Request();
            static PostgreSqlAtomicPlan<CounterUpdate, DebitReceipt, int> Plan(DebitInput input) => new(new(0, input.Amount),
                OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount)), Outgoing: new(input.Amount));

            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                service.PrepareAsync(new("Other", "alpha", "other", request.Input), Plan));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(request, _ => null!));
            client.Authorizer.Allowed = false;
            var denied = await service.PrepareAsync(request, _ => throw new AssertFailedException());
            Assert.AreEqual(PostgreSqlAtomicFailure.Denied, denied.Failure);
            client.Authorizer.Allowed = true;
            client.Codec.RejectDecode = true;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(request, Plan));
            client.Codec.RejectDecode = false;
            client.Normalizer.ReturnNoInput = true;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                service.PrepareAsync(request, _ => throw new AssertFailedException("No normalized input should reach planning.")));
            client.Normalizer.ReturnNoInput = false;

            var oversized = new PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(provider, contract, _ => new byte[13]);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => oversized.PrepareAsync(request, Plan));
            var receiptOnly = new PostgreSqlAtomicContract("Debit", "Ledger", "cislib_tests", admin.Schema, admin.Schema + "_m",
                admin.Schema, "apply_counter", login, contract.Generation);
            var unregistered = new PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(provider, receiptOnly, Encode);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => unregistered.PrepareAsync(request, Plan));

            Assert.IsTrue(outbox.TryReserveOriginal(33_554_432, out var all));
            using (all)
            {
                Assert.AreEqual(PostgreSqlAtomicFailure.Capacity, (await service.PrepareAsync(request, Plan)).Failure);
            }

            // Leave room for only the encoded mutation and result. The event lease must fail and release those 32 bytes.
            Assert.IsTrue(outbox.TryReserveOriginal(33_554_432 - 32, out var almostAll));
            using (almostAll)
            {
                Assert.AreEqual(PostgreSqlAtomicFailure.Capacity, (await service.PrepareAsync(request, Plan)).Failure);
            }

            Assert.IsTrue(outbox.TryReserveOriginal(33_554_432, out var available));
            available!.Dispose();
            await using var prepared = await PrepareAsync(scope, "poisoned");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            owner.Context.MarkRollbackOnly("fixture.refused");
            Assert.AreEqual(OperationExecutionDisposition.RollbackOnly, (await prepared.ApplyAsync(owner.Context)).Execution.Disposition);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
        });
    }

    [TestMethod]
    [DataRow("permission")]
    [DataRow("binding")]
    [DataRow("serialization")]
    [DataRow("deadlock")]
    public async Task RefusalsAtApplyHaveDistinctAuthorityAndRetryFacts(string fault)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, login) =>
        {
            await using var scope = client.CreateScope();
            var change = fault == "binding" ? Protection("other-key", Guid.NewGuid()) : null;
            await using var prepared = await PrepareAsync(scope, "refused", protection: change);
            if (fault == "permission")
            {
                await admin.ExecuteAsync($"REVOKE UPDATE ON \"{admin.Schema}\".counter FROM {login}");
            }
            else if (fault is "serialization" or "deadlock")
            {
                // Server-raised signals test classification independently of actual contention.
                string state = fault == "serialization" ? "40001" : "40P01";
                await admin.ExecuteAsync($"""
                    CREATE FUNCTION "{admin.Schema}".abort_revision() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN RAISE EXCEPTION 'fixture retry' USING ERRCODE='{state}'; END $$;
                    CREATE TRIGGER abort_revision BEFORE UPDATE ON "{admin.Schema}".counter
                        FOR EACH ROW EXECUTE FUNCTION "{admin.Schema}".abort_revision();
                    """);
            }

            await using var owner = await client.Factory.BeginAsync("Ledger");
            var result = await prepared.ApplyAsync(owner.Context);
            Assert.AreEqual(fault is "serialization" or "deadlock" ? OperationExecutionDisposition.RetryRequired : OperationExecutionDisposition.Denied,
                result.Execution.Disposition);
            Assert.AreEqual(fault is "serialization" or "deadlock" ? PostgreSqlAtomicFailure.None : PostgreSqlAtomicFailure.Denied, result.Failure);
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
        });
    }

    [TestMethod]
    [DataRow("scope")]
    [DataRow("type")]
    [DataRow("resource")]
    [DataRow("caller")]
    public async Task PreparedIntentCannotFollowAChangedTargetOrCallerIntoTheNativeOwner(string change)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var service = provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            var admission = await service.PrepareAsync(PostgresOperationFixture.Request(key: "captured"),
                input => new(new(0, input.Amount), OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount)),
                    Outgoing: new(input.Amount)));
            Assert.IsNotNull(admission.Prepared);
            await using var prepared = admission.Prepared;

            int before = client.Authorizer.Calls;
            if (change == "caller")
            {
                var caller = (OperationFixtureCaller)provider.GetRequiredService<ICallerContextAccessor>();
                client.Authorizer.OnAuthorize = () => caller.Current = new OperationFixtureCaller(true).Current;
            }
            else
            {
                client.Resolver.CurrentScope = new OperationScope(change == "scope" ? "tenant-beta" : "tenant-alpha",
                    change == "type" ? "portfolio" : "account", change == "resource" ? "account-beta" : "account-alpha");
            }

            await using var owner = await client.Factory.BeginAsync("Ledger");
            var applied = await prepared.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Denied, applied.Execution.Disposition);
            Assert.AreEqual(PostgreSqlAtomicFailure.Denied, applied.Failure);
            Assert.AreEqual(change == "caller" ? before + 1 : before, client.Authorizer.Calls);
            Assert.IsNull(applied.Receipt);
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
        }, phased: true);
    }

    [TestMethod]
    public async Task OriginalLockTimeoutReturnsContendedWithAnAbortedOwner()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var first = await PrepareAsync(scope, "timeout");
            await using var second = await PrepareAsync(scope, "timeout");
            await using var holder = await client.Factory.BeginAsync("Ledger");
            await using var waiter = await client.Factory.BeginAsync("Ledger");
            Assert.AreEqual(OperationExecutionDisposition.Prepared, (await first.ApplyAsync(holder.Context)).Execution.Disposition);
            await waiter.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SET LOCAL lock_timeout='100ms'";
                await command.ExecuteNonQueryAsync(token);
            });

            var observed = await second.ApplyAsync(waiter.Context);
            Assert.AreEqual(OperationExecutionDisposition.Contended, observed.Execution.Disposition);
            Assert.IsTrue(waiter.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await waiter.CommitAsync()).Outcome);
            await holder.RollbackAsync();
            await CountsAsync(admin, 0, 0, 0, 0);
        });
    }
}
