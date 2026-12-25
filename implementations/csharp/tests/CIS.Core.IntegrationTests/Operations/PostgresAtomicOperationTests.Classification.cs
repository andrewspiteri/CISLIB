using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CIS.Metrics;
using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresAtomicOperationTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ClassificationUsesOnlyBoundedLookupOutcomesAndKeepsChangedIntentDistinct(bool accepted)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var service = provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            var request = PostgresOperationFixture.Request(key: "private-key", accepted: accepted);
            await using var intent = await PrepareAsync(scope, "private-key", accepted: accepted);
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var result = await intent.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, result.Execution.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);

            await using var lookups = new LookupMeasurements(provider);
            var replay = await service.ClassifyOriginalAsync(request);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Replayed, replay.Disposition);
            lookups.Expect(accepted ? "found_succeeded" : "found_rejected");
            var conflict = await service.ClassifyOriginalAsync(PostgresOperationFixture.Request(11, "private-key", accepted));
            Assert.AreEqual(PostgreSqlOriginalDisposition.KeyConflict, conflict.Disposition);
            Assert.IsNull(conflict.Decision);
            lookups.Expect("incompatible");
            var missing = await service.ClassifyOriginalAsync(PostgresOperationFixture.Request(key: "other"));
            Assert.AreEqual(PostgreSqlOriginalDisposition.NotObserved, missing.Disposition);
            lookups.Expect("not_found");
            client.Authorizer.Allowed = false;
            Assert.AreEqual(PostgreSqlOriginalDisposition.Denied, (await service.ClassifyOriginalAsync(request)).Disposition);
            lookups.Expect("denied");
            client.Authorizer.Allowed = true;
            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                service.ClassifyOriginalAsync(PostgresOperationFixture.Request(scope: "unknown")));
            lookups.Expect("failed");

            var boundary = client.CommitBoundary!;
            boundary.ExecuteReaderOverride = (command, behavior, token) =>
            {
                command.CommandText = "DO $$ BEGIN RAISE EXCEPTION 'read unavailable' USING ERRCODE='40001'; END $$";
                return command.ExecuteReaderAsync(behavior, token);
            };
            Assert.AreEqual(PostgreSqlOriginalDisposition.Unavailable, (await service.ClassifyOriginalAsync(request)).Disposition);
            lookups.Expect("unavailable");
            using var canceled = new CancellationTokenSource();
            boundary.ExecuteReaderOverride = async (command, behavior, token) =>
            {
                var reader = await command.ExecuteReaderAsync(behavior, token);
                canceled.Cancel();
                return reader;
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.ClassifyOriginalAsync(request, canceled.Token));
            lookups.Expect("cancelled");

            var caller = (OperationFixtureCaller)provider.GetRequiredService<ICallerContextAccessor>();
            boundary.ExecuteReaderOverride = async (command, behavior, token) =>
            {
                var reader = await command.ExecuteReaderAsync(behavior, token);
                caller.Current = new OperationFixtureCaller(true).Current;
                return reader;
            };
            int before = client.Authorizer.Calls;
            var changed = await service.ClassifyOriginalAsync(request);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Denied, changed.Disposition);
            Assert.AreEqual(before + 1, client.Authorizer.Calls);
            lookups.Expect("denied");
        }, boundary: true, phased: true);
    }

    [TestMethod]
    public async Task ClassificationRejectsOtherDeploymentsAndUnregisteredRequestIdentitiesBeforeDisclosure()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, login) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var request = PostgresOperationFixture.Request();
            var service = provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => service.ClassifyOriginalAsync(null!));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                service.ClassifyOriginalAsync(new("Other", "alpha", "key", request.Input)));
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.ClassifyOriginalAsync(request, new(true)));
            var invalid = new OperationRequest<DebitInput>("Other", "alpha", "key", request.Input);
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.ClassifyOriginalAsync(invalid, new(true)));
            var wrongStore = new PostgreSqlAtomicContract("Debit", "Elsewhere", "cislib_tests", admin.Schema, admin.Schema + "_m",
                admin.Schema, "apply_counter", login, Guid.NewGuid(), "updates", 12);
            foreach (var binding in new[] { wrongStore, Contract("other", login) })
            {
                var other = new PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(provider, binding, Encode);
                Assert.AreEqual(PostgreSqlOriginalDisposition.Incompatible, (await other.ClassifyOriginalAsync(request)).Disposition);
            }
            var wrongType = new PostgreSqlAtomicOperation<DebitInput, CounterUpdate, string, int>(provider, Contract(admin.Schema, login), Encode);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Incompatible, (await wrongType.ClassifyOriginalAsync(request)).Disposition);
            await using var empty = new ServiceCollection().BuildServiceProvider();
            var absent = new PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(empty, Contract(admin.Schema, login), Encode);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Incompatible, (await absent.ClassifyOriginalAsync(request)).Disposition);
            Assert.AreEqual(0, client.Authorizer.Calls);
        }, phased: true);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task ClassificationRequiresTheSameAuthorityAcrossBothCapabilityDecisions(int switchAt)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var caller = (OperationFixtureCaller)provider.GetRequiredService<ICallerContextAccessor>();
            var service = provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            int calls = 0;
            client.Authorizer.OnAuthorize = () =>
            {
                if (++calls == switchAt)
                {
                    caller.Current = new OperationFixtureCaller(true).Current;
                }
            };

            var denied = await service.ClassifyOriginalAsync(PostgresOperationFixture.Request());
            Assert.AreEqual(switchAt, calls);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Denied, denied.Disposition);
            Assert.AreEqual(switchAt == 2, denied.ReadScopeCompletion is not null);
            Assert.IsNull(denied.Decision);
            Assert.IsNull(denied.Reference);
        }, phased: true);
    }

    private sealed class LookupMeasurements : IAsyncDisposable
    {
        private readonly Meter meter = new("AtomicClassification");
        private readonly MeterListener listener = new();
        private readonly MetricsRuntime runtime;
        private readonly ConcurrentQueue<(string Name, double Seconds, KeyValuePair<string, object?>[] Tags)> samples = new();

        internal LookupMeasurements(IServiceProvider provider)
        {
            runtime = new MetricsRuntime(meter);
            listener.InstrumentPublished = (instrument, observer) =>
            {
                if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == "cis.operation.lookup.duration")
                {
                    observer.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<double>((instrument, seconds, tags, _) =>
                samples.Enqueue((instrument.Name, seconds, tags.ToArray())));
            listener.Start();
            provider.GetRequiredService<OperationInstrumentation>().AttachMetrics(runtime);
        }

        internal void Expect(string outcome)
        {
            Assert.IsTrue(samples.TryDequeue(out var sample));
            Assert.IsTrue(samples.IsEmpty);
            Assert.AreEqual("cis.operation.lookup.duration", sample.Name);
            Assert.IsTrue(double.IsFinite(sample.Seconds) && sample.Seconds >= 0);
            var dimensions = sample.Tags.ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.AreEqual(2, dimensions.Count);
            Assert.AreEqual("Debit", dimensions["operation"]);
            Assert.AreEqual(outcome, dimensions["outcome"]);
        }

        public async ValueTask DisposeAsync()
        {
            await runtime.DisposeAsync();
            listener.Dispose();
            meter.Dispose();
        }
    }
}
