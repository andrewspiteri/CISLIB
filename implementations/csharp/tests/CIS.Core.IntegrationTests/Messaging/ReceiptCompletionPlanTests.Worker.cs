using System.Data.Common;
using CIS.Messaging;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class ReceiptCompletionPlanTests
{
    /// <summary>One physical session reused by distinct ReadCommitted transaction owners.</summary>
    private sealed partial class Worker : IAsyncDisposable
    {
        private readonly PostgresMessageFixture fixture;
        private readonly CancellationToken token;
        private readonly ServiceProvider services;
        private readonly ILocalTransactionFactory factory;
        private readonly NpgsqlDataSource source;
        private readonly string mode;
        private readonly int poolSize;

        internal int? Backend
        {
            get; private set;
        }
        internal List<string> Commands { get; } = [];

        internal Worker(PostgresMessageFixture fixture, string mode, CancellationToken token, int poolSize = 1)
        {
            this.fixture = fixture;
            this.mode = mode;
            this.token = token;
            this.poolSize = poolSize;
            var options = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
            {
                MaxPoolSize = poolSize,
                MaxAutoPrepare = 128,
                AutoPrepareMinUsages = 2
            };
            if (mode != "auto")
            {
                options.Options = "-c plan_cache_mode=" + mode;
            }

            var builder = new NpgsqlDataSourceBuilder(options.ConnectionString);
            builder.ConfigureTracing(tracing => tracing.ConfigureCommandEnrichmentCallback((_, command) =>
            {
                lock (Commands)
                {
                    Commands.Add(command.CommandText);
                }
            }));
            source = builder.Build();
            var collection = new ServiceCollection();
            collection.AddCisAdoNetDatabase("Messaging", _ => source, new()
            {
                SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
            });
            services = collection.BuildServiceProvider();
            factory = services.GetRequiredService<ILocalTransactionFactory>();
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            await source.DisposeAsync();
        }

        private Task<object?> ExecuteAsync(ILocalTransaction owner, string text)
        {
            return owner.Context.UseAdoNetAsync(async (connection, transaction, ct) =>
            {
                if (poolSize == 1)
                {
                    int backend = ((NpgsqlConnection)connection).ProcessID;
                    Backend ??= backend;
                    Assert.AreEqual(Backend.Value, backend);
                }

                await using DbCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = text;
                return await command.ExecuteScalarAsync(ct);
            }, token);
        }

        /// <summary>Only the startup pair commits. All subsequent valid probes must leave history intact.</summary>
        internal async Task PairAsync(bool commit = false)
        {
            await using var owner = await factory.BeginAsync("Messaging", token);
            await ExecuteAsync(owner, $"SET LOCAL ROLE {Writer}");
            await ClaimAndCompleteAsync(owner);

            if (commit)
            {
                Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync(token)).Outcome);
            }
            else
            {
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
            }
        }

        private async Task ClaimAndCompleteAsync(ILocalTransaction owner)
        {
            var attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt, token);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            Assert.IsNotNull(claim.Record);
            Assert.AreEqual(1L, claim.Record.Version);
            Assert.AreEqual(attempt.Key, claim.Record.Key);
            Assert.AreEqual(attempt.Message.Digest, claim.Record.Digest);

            var completion = new MessageProcessingCompletion(attempt.Key, claim.Record.Version, attempt.DeliveryOrdinal, attempt.Generation);
            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, completion, token));
        }

        /// <summary>Run one extra pair under the same runtime role after timing and collect its real plans.</summary>
        internal async Task<(bool Bounded, object Evidence)> CaptureAsync()
        {
            await using var owner = await factory.BeginAsync("Messaging", token);
            return await CaptureOnOwnerAsync(owner);
        }

        private async Task<(bool Bounded, object Evidence)> CaptureOnOwnerAsync(ILocalTransaction owner)
        {
            // Only the test supervisor can enable auto_explain. The application SQL still runs as the writer.
            await ExecuteAsync(owner, """
                LOAD 'auto_explain';
                SET LOCAL auto_explain.log_nested_statements = off;
                SET LOCAL auto_explain.log_level = notice;
                SET LOCAL auto_explain.log_format = json;
                SET LOCAL auto_explain.log_analyze = on;
                SET LOCAL auto_explain.log_buffers = on;
                SET LOCAL auto_explain.log_timing = off;
                SET LOCAL auto_explain.log_parameter_max_length = 0;
                SET LOCAL auto_explain.log_min_duration = 0;
                """);
            await ExecuteAsync(owner, $"SET LOCAL ROLE {Writer}");

            // Npgsql suppresses callback exceptions, so validate the notices after detaching.
            var notices = new List<string>();
            void Capture(object _, NpgsqlNoticeEventArgs args) => notices.Add(args.Notice.MessageText);

            await owner.Context.UseAdoNetAsync((connection, _, _) =>
            {
                ((NpgsqlConnection)connection).Notice += Capture;
                return Task.CompletedTask;
            }, token);
            try
            {
                await ClaimAndCompleteAsync(owner);
            }
            finally
            {
                await owner.Context.UseAdoNetAsync((connection, _, _) =>
                {
                    ((NpgsqlConnection)connection).Notice -= Capture;
                    return Task.CompletedTask;
                }, token);
            }

            var plans = notices.Where(text => text.Contains("\"Query Text\"", StringComparison.Ordinal)).ToArray();
            Assert.HasCount(2, plans);
            Assert.IsTrue(plans[0].Contains(ClaimMarker, StringComparison.Ordinal));
            var prepared = ReadPrepared((string)(await ExecuteAsync(owner, Prepared(fixture.Schema)))!, mode);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);

            var claim = ReadPlan(plans[0], fixture.Schema, insert: true);
            var completion = ReadPlan(plans[1], fixture.Schema, insert: false);
            return (claim.Bounded && completion.Bounded, new
            {
                claim = claim.Evidence,
                complete = completion.Evidence,
                prepared
            });
        }
    }
}
