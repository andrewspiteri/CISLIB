using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using CIS.Tests.IntegrationTests.Messaging;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

// Reuse the RM-03 definition, resolver, authorizer and exact 20-byte result. The application effect is a versioned counter.
[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed partial class PostgresAtomicOperationTests
{
    private static readonly OperationContract Policy = new("counter-policy", 1);
    private static readonly OperationProtectionPolicy Tails = new(Policy, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
    private static readonly OperationLifecycleFixtureOptions Lifecycle = new(Tails, Tails);

    [TestMethod]
    [TestCategory("PerformanceObservation")]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task MeasureOriginalOwnerAsync(bool composed, bool phased)
    {
        await using OwnedPostgresService database = await OwnedPostgresService.CreateDedicatedAsync(statistics: true);
        await using PostgresOperationFixture admin = await PostgresOperationFixture.CreateAsync(database: database, lifecycle: Lifecycle);
        await admin.ExecuteAsync("CREATE EXTENSION pg_stat_statements");
        await WithRuntimeAsync(admin, async (client, outbox, login) =>
        {
            for (int i = 0; i < 5; i++)
            {
                await MeasureOneAsync(client, outbox, i, composed);
            }

            await admin.ExecuteAsync("SELECT pg_stat_statements_reset()");
            using Process process = Process.GetCurrentProcess();
            var durations = new double[100];
            long dispatches = 0;
            using var observer = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = _ => Interlocked.Increment(ref dispatches)
            };
            ActivitySource.AddActivityListener(observer);
            long allocated = GC.GetTotalAllocatedBytes(true);
            TimeSpan cpu = process.TotalProcessorTime;
            for (int i = 0; i < durations.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                await MeasureOneAsync(client, outbox, i + 5, composed);
                durations[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            long bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            Array.Sort(durations);
            Console.WriteLine($"composed={composed} phased={phased} owners={durations.Length} ms={durations.Sum():F2} p50={durations[49]:F2} p95={durations[94]:F2} p99={durations[98]:F2} cpuMs={cpuMs:F1} allocated={bytes} activities={dispatches}");
            observer.Dispose();
            // The sequential owner dispatches claim, business update, outbox, finalization and first protection.
            Assert.AreEqual((composed ? 1L : 5L) * durations.Length, dispatches);
            await ReportAsync(admin, login);
            if (phased)
            {
                await using var connection = await admin.Source.OpenConnectionAsync();
                await using var command = new NpgsqlCommand($"SELECT count(*) FROM \"{admin.Schema}\".proof", connection);
                Assert.AreEqual(105L, await command.ExecuteScalarAsync());
            }
        }, phased: phased);
    }

    private static async Task ReportAsync(PostgresOperationFixture admin, string login)
    {
        await using NpgsqlConnection connection = await admin.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT toplevel, CASE
                WHEN query ILIKE '%cis_apply_v%_%' THEN 'atomic'
                WHEN query ILIKE '%operation_journal%' THEN 'journal'
                WHEN query ILIKE '%schema_version%' THEN 'version'
                WHEN query ILIKE '%storage_budget%' THEN 'budget'
                WHEN query ILIKE '%outbox%' THEN 'stage'
                WHEN query ILIKE '%operation_protection%' THEN 'header'
                WHEN query ILIKE '%counter%' THEN 'domain'
                WHEN query ILIKE '%clock_timestamp%' THEN 'clock'
                WHEN query ILIKE 'BEGIN%' OR query ILIKE 'COMMIT%' THEN 'transaction'
                ELSE 'other' END,
                sum(calls), sum(rows), round(sum(total_plan_time)::numeric,2), round(sum(total_exec_time)::numeric,2),
                sum(wal_bytes), sum(shared_blks_hit), sum(shared_blks_read), sum(shared_blks_dirtied)
            FROM pg_stat_statements WHERE userid = @login::regrole GROUP BY 1,2 ORDER BY 1,2;
            SELECT (SELECT count(*) FROM {admin.JournalTable}), (SELECT count(*) FROM {admin.MembershipTable}),
                (SELECT count(*) FROM {admin.ProtectionTable}), (SELECT count(*) FROM "{admin.Schema}_m".outbox),
                (SELECT revision FROM "{admin.Schema}".counter WHERE resource='account-alpha'),
                (SELECT retained_bytes FROM "{admin.Schema}_m".storage_budget) =
                    (SELECT sum(encoded_length) FROM "{admin.Schema}_m".outbox)
            """, connection);
        command.Parameters.AddWithValue("login", login);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            Console.WriteLine(string.Join(" ", Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue)));
        }
        Assert.IsTrue(await reader.NextResultAsync());
        Assert.IsTrue(await reader.ReadAsync());
        for (int i = 0; i < 5; i++)
        {
            Assert.AreEqual(105L, reader.GetInt64(i));
        }
        Assert.IsTrue(reader.GetBoolean(5));
    }

    private static async Task WithRuntimeAsync(PostgresOperationFixture admin,
        Func<PostgresOperationFixture, MessageOutbox, string, Task> test, long? capacity = 1048576, bool finite = false, bool boundary = false, bool online = false,
        OperationRetentionPolicy? retention = null, MessageRetentionPolicy? messageRetention = null,
        bool phased = false, int maximumMutationBytes = 12)
    {
        string login = "actor_" + Guid.NewGuid().ToString("N");
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string schema = admin.Schema;
        string messages = schema + "_m";
        try
        {
            await admin.ExecuteAsync($"CREATE ROLE {login} LOGIN PASSWORD '{password}'");
            if (online)
            {
                await using var runtime = admin.OpenClient(login, password, prepared: true);
                var operations = new PostgreSqlOperationLifecycleActivation(admin.Application.Application, admin.Application.Environment,
                    "tenant-alpha", login, []);
                var messaging = new PostgreSqlMessagingExpiryActivation(admin.Application.Application, admin.Application.Environment, login, []);
                var plan = new PostgreSqlMigrationPlan("atomic-online",
                    [PostgreSqlOperationSchema.GetMigrationModule(schema, activation: operations),
                     PostgreSqlMessagingSchema.GetMigrationModule(messages, activation: messaging)]);
                var installation = await plan.PrepareAsync(admin.Source, runtime.Source);
                Assert.IsTrue(installation.Succeeded, installation.Detail);
                Assert.IsTrue((await plan.ValidateAsync(runtime.Source)).Succeeded);
            }
            else
            {
                await admin.ExecuteAsync(finite ? PostgreSqlMessagingSchema.GetDeliveryExpiryInstallationSql(messages)
                    : PostgreSqlMessagingSchema.GetInstallationSql(messages));
            }

            await admin.ExecuteAsync($"""
                CREATE TABLE "{schema}".counter(resource text COLLATE "C" PRIMARY KEY, revision bigint NOT NULL, amount int NOT NULL);
                INSERT INTO "{schema}".counter VALUES ('account-alpha',0,0), ('account-beta',0,0);
                GRANT USAGE ON SCHEMA "{schema}", "{messages}" TO {login};
                GRANT SELECT ON "{schema}".schema_version, "{messages}".schema_version TO {login};
                GRANT SELECT, INSERT, UPDATE ON {admin.JournalTable}, {admin.ProtectionTable}, "{messages}".storage_budget TO {login};
                GRANT SELECT, INSERT ON {admin.MembershipTable}, "{messages}".outbox TO {login};
                GRANT SELECT, UPDATE ON "{schema}".counter TO {login};
                """);
            PostgreSqlAtomicContract contract = phased ? PhasedContract(schema, login, maximumMutationBytes) : Contract(schema, login);
            await admin.ExecuteAsync($"""
                BEGIN;
                CREATE FUNCTION "{schema}".apply_counter(text,text,text,text,text,text,text,uuid,bytea,smallint,bytea,text,uuid,uuid,bytea)
                RETURNS boolean LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $counter$
                DECLARE
                    expected bigint := (substring($9 from 1 for 8))::bigint;
                    delta integer := (substring($9 from 9 for 4))::integer;
                BEGIN
                    IF $10 = 1 THEN
                        PERFORM FROM "{schema}".counter WHERE resource=$7 AND revision=expected FOR UPDATE;
                        RETURN FOUND AND $12='counter.unchanged' AND $13 IS NULL;
                    END IF;
                    IF octet_length($9)<12 OR octet_length($9)>{maximumMutationBytes} OR (substring($11 from 17 for 4))::integer IS DISTINCT FROM delta
                        OR $13 IS NULL OR $14 IS NULL OR $15 IS NULL THEN
                        RAISE EXCEPTION 'Missing conditional evidence';
                    END IF;
                    UPDATE "{schema}".counter SET revision=revision+1, amount=counter.amount+delta
                        WHERE resource=$7 AND revision=expected;
                    RETURN FOUND;
                END
                $counter$;
                REVOKE ALL ON FUNCTION "{schema}".apply_counter FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION "{schema}".apply_counter TO {login};
                {(phased ? PhaseFunctions(admin, login) : "")}
                {contract.GetInstallationSql()}
                COMMIT;
                """);
            var codec = new DispositionIntegrationCodec();
            MessageDeliveryExpiryBinding[] bindings = finite
                ? [new(admin.Application.Application, admin.Application.Environment, "Messaging", "updates", codec.Contract,
                    new("counter.window", 1, TimeSpan.FromMinutes(2), TimeSpan.FromHours(1)), "fixture")]
                : [];
            messageRetention ??= new();
            var snapshot = new MessagingSnapshot(new MessagingOptions
            {
                Retention = messageRetention,
                DeliveryExpiryBindings = bindings,
                DeliveryExpiryMaintenance = finite ? new(TimeSpan.FromSeconds(1), 256, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)) : null,
                MaintenanceCapabilities = ["fixture.maintain"]
            }, [new MessageRouteDefinition<int>("updates", MessageKind.Event, codec, allowNoSubscribers: false, allowsFiniteDeliveryExpiry: finite)],
                [new("Messaging", "Ledger")]);
            var store = new PostgreSqlMessagingStore(new()
            {
                Schema = messages,
                Retention = messageRetention,
                MaximumRetainedEnvelopeBytes = capacity,
                DeliveryExpiryBindings = bindings,
                EnforceDeliveryExpiry = finite
            });
            await using var resources = new MessagingResourceBudget(snapshot.Settings);
            var outbox = new MessageOutbox(snapshot, store, resources, admin.Application);
            await using PostgresOperationFixture client = admin.OpenClient(login, password, retention, lifecycle: Lifecycle, prepared: online, pooled: true,
                nativeCommitBoundary: boundary, configure: services =>
                {
                    services.AddSingleton<IMessageOutbox>(outbox);
                    services.AddCisPostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(contract, Encode);
                });
            try
            {
                await test(client, outbox, login);
            }
            finally
            {
                await outbox.StopAsync();
            }
        }
        finally
        {
            await admin.ExecuteAsync($"""
                DROP SCHEMA IF EXISTS "{messages}" CASCADE;
                DO $$ BEGIN IF EXISTS (SELECT FROM pg_roles WHERE rolname='{login}') THEN
                    DROP OWNED BY {login};
                    DROP ROLE {login};
                END IF; END $$;
                """);
        }
    }

    private static OperationProtectionChangeRequest Protection(string key, Guid generation, string scope = "alpha")
        => new([OperationProtectionChange.CreateAndAttach(new("Reservation", scope, key, generation), Policy)],
            OperationProtectionTarget.Initial(new("Debit", scope, key)));

    private static PostgreSqlAtomicContract Contract(string schema, string login) =>
        new("Debit", "Ledger", "cislib_tests", schema, schema + "_m", schema, "apply_counter", login, Guid.NewGuid(), "updates", 12);

    private sealed record CounterUpdate(long Expected, int Amount);

    private static byte[] Encode(CounterUpdate update)
    {
        byte[] bytes = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes, update.Expected);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), update.Amount);
        return bytes;
    }

    private static async Task<PostgreSqlPreparedOperation<DebitReceipt>> PrepareAsync(AsyncServiceScope scope, string key,
        int expected = 0, int amount = 10, string requested = "alpha", bool accepted = true, OperationProtectionChangeRequest? protection = null)
    {
        var service = scope.ServiceProvider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
        var result = await service.PrepareAsync(PostgresOperationFixture.Request(amount, key, accepted, requested),
            input => new(new(expected, input.Amount), input.Accepted
                ? OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount))
                : OperationDecision<DebitReceipt>.Reject("counter.unchanged", "No change."),
                protection ?? Protection(key, Guid.NewGuid(), requested), input.Accepted ? new(input.Amount) : null));
        Assert.AreEqual(PostgreSqlAtomicFailure.None, result.Failure);
        Assert.IsNotNull(result.Prepared);
        return result.Prepared;
    }

    private static async Task MeasureOneAsync(PostgresOperationFixture client, MessageOutbox outbox, int expected, bool composed)
    {
        if (!composed)
        {
            await SequentialAsync(client, outbox, expected);
            return;
        }

        await using AsyncServiceScope scope = client.CreateScope();
        await using var prepared = await PrepareAsync(scope, $"counter-{expected:D4}", expected);
        await using ILocalTransaction owner = await client.Factory.BeginAsync("Ledger");
        var result = await prepared.ApplyAsync(owner.Context);
        Assert.AreEqual(PostgreSqlAtomicFailure.None, result.Failure);
        Assert.AreEqual(OperationExecutionDisposition.Prepared, result.Execution.Disposition);
        Assert.IsNotNull(result.Receipt);
        Assert.IsNotNull(result.Times?.RecordedAtUtc);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
    }

    private static async Task SequentialAsync(PostgresOperationFixture client, MessageOutbox outbox, int expected)
    {
        string key = $"counter-{expected:D4}";
        await using AsyncServiceScope scope = client.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var change = await protections.AuthorizeChangeAsync(Protection(key, Guid.NewGuid()));
        Assert.IsNotNull(change.Change);
        await using ILocalTransaction owner = await client.Factory.BeginAsync("Ledger");
        OperationExecution<DebitReceipt> execution = await operations.ExecuteAsync<DebitInput, DebitReceipt>(owner.Context,
            PostgresOperationFixture.Request(key: key), async (context, input, cancellation) =>
            {
                await context.UseAdoNetAsync(async (connection, transaction, token) =>
                {
                    await using DbCommand command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = $"""
                        UPDATE "{client.Schema}".counter SET revision=revision+1, amount=amount+@amount
                        WHERE resource=@resource AND revision=@expected
                        """;
                    PostgresOperationFixture.Add(command, "amount", input.Amount);
                    PostgresOperationFixture.Add(command, "resource", input.Account);
                    PostgresOperationFixture.Add(command, "expected", (long)expected);
                    Assert.AreEqual(1, await command.ExecuteNonQueryAsync(token));
                }, cancellation);
                Assert.AreEqual(MessageStageDisposition.Staged, (await outbox.PublishAsync(context, "updates", input.Amount,
                    cancellationToken: cancellation)).Disposition);
                return OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount));
            });
        Assert.AreEqual(OperationExecutionDisposition.Prepared, execution.Disposition);
        Assert.IsTrue((await protections.ApplyAsync(owner.Context, change.Change, execution.Reference)).RequestedGuaranteeSatisfied);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
    }
}
