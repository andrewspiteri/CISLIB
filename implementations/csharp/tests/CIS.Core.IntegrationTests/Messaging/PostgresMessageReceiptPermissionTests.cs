using System.Data.Common;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Exercise the receipt contract through an ordinary authenticated login on a private server.</summary>
/// <remarks>Only the dedicated fixture owner changes built-in permissions. No shared cluster participates.</remarks>
[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageReceiptPermissionTests
{
    /// <summary>Prepared commands and new sessions must work after removal of heap-size privileges.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginalAndRetryDoNotDependOnAHeapSizeGrant(bool expiry)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        CancellationToken token = limit.Token;
        await using OwnedPostgresService server = await OwnedPostgresService.CreateDedicatedAsync(statistics: true);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(
            deliveryExpirySchema: expiry, database: server);
        string login = "receiver_" + Guid.NewGuid().ToString("N");
        string password = Guid.NewGuid().ToString("N");
        string schema = fixture.Schema;
        await fixture.SqlAsync($"""
            CREATE ROLE {login} LOGIN PASSWORD '{password}';
            GRANT USAGE ON SCHEMA "{schema}" TO {login};
            GRANT SELECT ON "{schema}".schema_version TO {login};
            GRANT SELECT, INSERT, UPDATE, DELETE ON "{schema}".storage_budget, "{schema}".outbox,
                "{schema}".processing, "{schema}".rejections TO {login};
            """);
        var settings = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Username = login,
            Password = password,
            MaxPoolSize = 1,
            MaxAutoPrepare = 128,
            AutoPrepareMinUsages = 2
        };
        await using var pool = NpgsqlDataSource.Create(settings.ConnectionString);
        var services = new ServiceCollection();
        services.AddCisAdoNetDatabase("Messaging", _ => pool, new()
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<ILocalTransactionFactory>();
        int initial = await CheckLoginAsync(pool, login, true, token);
        await using (var connection = await pool.OpenConnectionAsync(token))
        {
            Assert.IsTrue(await fixture.Store.ConfigureReceiptPlansAsync(connection, token));
        }

        await fixture.SqlAsync($"REVOKE SELECT ON {schema}.processing FROM {login}");
        await using (var connection = await pool.OpenConnectionAsync(token))
        {
            Assert.IsFalse(await fixture.Store.ConfigureReceiptPlansAsync(connection, token));
        }

        await fixture.SqlAsync($"GRANT SELECT ON {schema}.processing TO {login}");
        await using (var connection = await pool.OpenConnectionAsync(token))
        {
            Assert.IsTrue(await fixture.Store.ConfigureReceiptPlansAsync(connection, token));
        }

        MessageProcessingAttempt retry = await ScheduleAsync();
        for (int i = 0; i < 8; i++)
        {
            await ProcessAsync(NewAttempt(), commit: true);
            await ProcessAsync(retry, commit: false);
        }

        await using (var statement = pool.CreateCommand("""
            SELECT count(*) FILTER (WHERE statement LIKE '%claimed.*, deployment.installed%') > 0
                AND count(*) FILTER (WHERE statement LIKE '%UPDATE %processing%SET state=0%') > 0
                AND count(*) FILTER (WHERE statement LIKE '%UPDATE %processing%SET state=1%') > 0
            FROM pg_prepared_statements WHERE statement NOT LIKE '%pg_prepared_statements%'
            """))
        {
            Assert.AreEqual(true, await statement.ExecuteScalarAsync(token));
        }

        await fixture.SqlAsync("""
            REVOKE EXECUTE ON FUNCTION pg_catalog.pg_relation_size(regclass),
                pg_catalog.pg_relation_size(regclass,text) FROM PUBLIC;
            """);
        Assert.AreEqual(initial, await CheckLoginAsync(pool, login, false, token));
        // The host drains and rechecks the affected pool before ownership resumes.
        await using (var connection = await pool.OpenConnectionAsync(token))
        {
            Assert.IsFalse(await fixture.Store.ConfigureReceiptPlansAsync(connection, token));
        }

        await ProcessAsync(retry, commit: true);
        MessageProcessingAttempt moved = NewAttempt();
        await ProcessAsync(moved, commit: true, move: true);

        // A new connection cannot depend on the old prepared plans or a prior grant.
        pool.Clear();
        Assert.AreNotEqual(initial, await CheckLoginAsync(pool, login, false, token));
        await using (var connection = await pool.OpenConnectionAsync(token))
        {
            Assert.IsFalse(await fixture.Store.ConfigureReceiptPlansAsync(connection, token));
        }

        await ProcessAsync(NewAttempt(), commit: true);
        MessageProcessingAttempt freshRetry = await ScheduleAsync();
        await ProcessAsync(freshRetry, commit: true);
        await using ILocalTransaction observer = await factory.BeginAsync("Messaging", token);
        foreach (MessageProcessingAttempt replay in new[] { retry, moved, freshRetry })
        {
            MessageProcessingClaim duplicate = await fixture.Store.ClaimProcessingAsync(observer.Context, replay, token);
            Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, duplicate.Disposition);
            Assert.AreEqual(replay.Key, duplicate.Record!.Key);
            Assert.AreEqual(replay.DeliveryOrdinal, duplicate.Record.DeliveryOrdinal);
            Assert.AreEqual(replay.HandoffRecordId, duplicate.Record.HandoffRecordId);
        }

        Assert.AreEqual(TransactionOutcome.Committed, (await observer.CommitAsync(token)).Outcome);

        static MessageProcessingAttempt NewAttempt() => PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());

        async Task<MessageProcessingAttempt> ScheduleAsync()
        {
            MessageProcessingAttempt attempt = NewAttempt();
            await using ILocalTransaction owner = await factory.BeginAsync("Messaging", token);
            MessageDispositionResult result = await fixture.Store.SecureDispositionAsync(owner.Context,
                new(attempt, MessageProcessingDisposition.RetryScheduled, PostgresMessageFixture.Handoff(attempt),
                    "messaging.test_failure"), token);
            Assert.AreEqual(MessageDispositionResultKind.Secured, result.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync(token)).Outcome);
            return attempt with
            {
                DeliveryOrdinal = 2,
                Purpose = MessageRecordPurpose.Retry,
                HandoffRecordId = result.HandoffRecordId
            };
        }

        async Task ProcessAsync(MessageProcessingAttempt attempt, bool commit, bool move = false)
        {
            await using ILocalTransaction owner = await factory.BeginAsync("Messaging", token);
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt, token);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            if (move)
            {
                // Force a new physical tuple without changing any input to the financial predicate.
                await owner.Context.UseAdoNetAsync(async (connection, transaction, ct) =>
                {
                    await using DbCommand command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = $"""
                        UPDATE "{schema}".processing SET provenance=provenance
                        WHERE claim_xid=pg_current_xact_id() AND state=0
                        RETURNING OLD.ctid <> NEW.ctid
                        """;
                    Assert.AreEqual(true, await command.ExecuteScalarAsync(ct));
                }, token);
            }

            var completion = new MessageProcessingCompletion(attempt.Key, claim.Record!.Version, attempt.DeliveryOrdinal);
            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, completion, token));
            if (commit)
            {
                Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync(token)).Outcome);
            }
            else
            {
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
            }
        }
    }

    private static async Task<int> CheckLoginAsync(NpgsqlDataSource pool, string login, bool allowed, CancellationToken token)
    {
        await using var command = pool.CreateCommand("""
            SELECT pg_backend_pid(),current_user,session_user,rolsuper,rolbypassrls,
                has_function_privilege('pg_catalog.pg_relation_size(regclass)','EXECUTE'),
                has_function_privilege('pg_catalog.pg_relation_size(regclass,text)','EXECUTE')
            FROM pg_roles WHERE rolname=current_user
            """);
        await using var row = await command.ExecuteReaderAsync(token);
        Assert.IsTrue(await row.ReadAsync(token));
        Assert.AreEqual(login, row.GetString(1));
        Assert.AreEqual(login, row.GetString(2));
        Assert.IsFalse(row.GetBoolean(3));
        Assert.IsFalse(row.GetBoolean(4));
        Assert.AreEqual(allowed, row.GetBoolean(5));
        Assert.AreEqual(allowed, row.GetBoolean(6));
        return row.GetInt32(0);
    }
}
