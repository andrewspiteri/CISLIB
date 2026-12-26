using System.Diagnostics;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageClaimReturnTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginalClaimReturnsThePersistedRecordAndTheDuplicateKeepsIt(bool expirySchema)
    {
        using ActivityListener listener = ListenForPostgreSqlCommands();
        var commands = new List<string>();
        var retention = new MessageRetentionPolicy(inboxProtectionRetention: TimeSpan.FromHours(2),
            supportedRedriveHorizon: TimeSpan.FromHours(1), maximumDeliveryAge: TimeSpan.FromHours(1));
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(retention,
            deliveryExpirySchema: expirySchema, observeCommand: commands.Add);
        string processingTable = fixture.Table("processing");
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging"))
        {
            commands.Clear();
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            MessageProcessingRecord? record = claim.Record;
            Assert.IsNotNull(record);
            Assert.AreEqual(attempt.Key, record.Key);
            Assert.AreEqual(attempt.Message.Digest, record.Digest);
            Assert.AreEqual(attempt.Provenance, record.Provenance);
            Assert.AreEqual(attempt.DeliveryOrdinal, record.DeliveryOrdinal);
            Assert.AreEqual(attempt.Generation, record.Generation);
            Assert.AreEqual(MessageProcessingDisposition.Ready, record.Disposition);
            Assert.AreEqual(1L, record.Version);
            Assert.IsTrue(record.HasPayload);
            Assert.HasCount(1, commands);
            string insert = commands.Single();
            StringAssert.Contains(insert, $"INSERT INTO {processingTable}");
            StringAssert.Contains(insert, fixture.Table("schema_version"));
            StringAssert.Contains(insert, fixture.Table("storage_budget"));
            StringAssert.Contains(insert, "RETURNING");
            Assert.AreEqual(record, await fixture.Store.ReadProcessingAsync(owner.Context, attempt.Key));
            commands.Clear();
            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, new(attempt.Key, record.Version, record.DeliveryOrdinal)));
            Assert.HasCount(1, commands);
            StringAssert.Contains(commands[0], $"UPDATE {processingTable}");
            StringAssert.Contains(commands[0], fixture.Table("schema_version"));
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }

        await using ILocalTransaction repeated = await fixture.Factory.BeginAsync("Messaging");
        commands.Clear();
        MessageProcessingClaim duplicate = await fixture.Store.ClaimProcessingAsync(repeated.Context, attempt);
        Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, duplicate.Disposition);
        Assert.AreEqual(2L, duplicate.Record!.Version);
        Assert.AreEqual(attempt.Message.Digest, duplicate.Record.Digest);
        Assert.IsNotNull(duplicate.Record.ProtectionExpiresAtUtc);
        Assert.HasCount(2, commands);
        StringAssert.Contains(commands[0], $"INSERT INTO {processingTable}");
        StringAssert.Contains(commands[1], processingTable);
        StringAssert.EndsWith(commands[1], "FOR UPDATE");
        Assert.AreEqual(1L, await fixture.CountAsync("processing"));
        Assert.AreEqual(TransactionOutcome.Committed, (await repeated.CommitAsync()).Outcome);

        await fixture.SqlAsync($"UPDATE {processingTable} SET provenance='invalid-json'");
        await using ILocalTransaction malformed = await fixture.Factory.BeginAsync("Messaging");
        Assert.AreEqual(MessageClaimDisposition.Corrupt, (await fixture.Store.ClaimProcessingAsync(malformed.Context, attempt)).Disposition);
    }

    /// <summary>A failed guard must prevent the insert itself, even when the owner later rolls back.</summary>
    /// <remarks>The nontransactional sequence exposes any attempt to insert an inadmissible row.</remarks>
    [TestMethod]
    [DataRow("missing-version", null, 4096)]
    [DataRow("wrong-version", 4096, null)]
    [DataRow("budget", 4096, null)]
    [DataRow("budget", null, 4096)]
    [DataRow("budget", 4096, 8192)]
    [DataRow("missing-budget-after-initialization", null, null)]
    [DataRow("missing-version-after-initialization", null, null)]
    public async Task OriginalClaimValidatesVersionBeforeModeAndCannotInsertWithoutBoth(string failure, int? persisted, int? configured)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(capacity: persisted);
        await fixture.SqlAsync($"""
            CREATE SEQUENCE {fixture.Table("claim_attempts")};
            CREATE FUNCTION {fixture.Table("count_claim")}() RETURNS trigger LANGUAGE plpgsql
            AS $$ BEGIN PERFORM nextval('{fixture.Table("claim_attempts")}'); RETURN NEW; END $$;
            CREATE TRIGGER count_claim BEFORE INSERT ON {fixture.Table("processing")}
            FOR EACH ROW EXECUTE FUNCTION {fixture.Table("count_claim")}();
            """);
        if (failure == "missing-version")
        {
            await fixture.SqlAsync($"DELETE FROM {fixture.Table("schema_version")}");
        }
        if (failure.EndsWith("-after-initialization", StringComparison.Ordinal))
        {
            string remove = fixture.Table(failure.Contains("version", StringComparison.Ordinal) ? "schema_version" : "storage_budget");
            await fixture.SqlAsync($"""
                DELETE FROM {fixture.Table("storage_budget")};
                CREATE FUNCTION {fixture.Table("lose_guard")}() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN DELETE FROM {remove}; RETURN NEW; END $$;
                CREATE TRIGGER lose_guard AFTER INSERT ON {fixture.Table("storage_budget")}
                FOR EACH ROW EXECUTE FUNCTION {fixture.Table("lose_guard")}();
                """);
        }

        PostgreSqlMessagingStore store = new(new()
        {
            Schema = fixture.Schema,
            SchemaVersion = failure == "wrong-version" ? PostgreSqlMessagingSchema.DeliveryExpiryVersion : PostgreSqlMessagingSchema.Version,
            MaximumRetainedEnvelopeBytes = configured
        });
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.ClaimProcessingAsync(owner.Context, attempt));
        Assert.AreEqual(failure.Contains("version", StringComparison.Ordinal)
            ? "The selected messaging schema version is unsupported."
            : "Messaging storage capacity mode differs from the owner's immutable deployed mode.", error.Message);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        await using var observation = fixture.Source.CreateCommand($"SELECT is_called FROM {fixture.Table("claim_attempts")}");
        Assert.AreEqual(false, (bool?)await observation.ExecuteScalarAsync());
        Assert.AreEqual(0L, await fixture.CountAsync("processing"));
    }

    /// <summary>Concurrent first claims share the committed budget mode, or initialize their own after rollback.</summary>
    [TestMethod]
    [DataRow(true, null)]
    [DataRow(true, 4096)]
    [DataRow(false, 4096)]
    public async Task OriginalClaimArbitratesMissingBudgetBeforeClaimingTheMessage(bool firstCommits, int? secondMode)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await fixture.SqlAsync($"DELETE FROM {fixture.Table("storage_budget")}");
        PostgreSqlMessagingStore secondStore = new(new()
        {
            Schema = fixture.Schema,
            MaximumRetainedEnvelopeBytes = secondMode
        });
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using ILocalTransaction first = await fixture.Factory.BeginAsync("Messaging", limit.Token);
        await using ILocalTransaction second = await fixture.Factory.BeginAsync("Messaging", limit.Token);
        MessageProcessingClaim original = await fixture.Store.ClaimProcessingAsync(first.Context, attempt, limit.Token);
        Assert.AreEqual(MessageClaimDisposition.Acquired, original.Disposition);
        Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(first.Context, new(attempt.Key, original.Record!.Version, 1), limit.Token));

        int backend = await fixture.BackendAsync(second.Context);
        Task<MessageProcessingClaim> waiting = secondStore.ClaimProcessingAsync(second.Context, attempt, limit.Token);
        await fixture.WaitForLockAsync(backend);
        Assert.IsFalse(waiting.IsCompleted);
        Assert.AreEqual(0L, await fixture.CountAsync("processing"));
        TransactionCompletion completed = firstCommits ? await first.CommitAsync() : await first.RollbackAsync();
        Assert.AreEqual(firstCommits ? TransactionOutcome.Committed : TransactionOutcome.NotCommitted, completed.Outcome);
        if (firstCommits && secondMode.HasValue)
        {
            var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => waiting);
            Assert.AreEqual("Messaging storage capacity mode differs from the owner's immutable deployed mode.", error.Message);
            Assert.IsTrue(second.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await second.RollbackAsync()).Outcome);
        }
        else
        {
            MessageProcessingClaim winner = await waiting;
            Assert.AreEqual(firstCommits ? MessageClaimDisposition.HandledDuplicate : MessageClaimDisposition.Acquired, winner.Disposition);
            if (!firstCommits)
            {
                Assert.IsTrue(await secondStore.CompleteProcessingAsync(second.Context, new(attempt.Key, winner.Record!.Version, 1), limit.Token));
            }
            Assert.AreEqual(TransactionOutcome.Committed, (await second.CommitAsync()).Outcome);
        }

        Assert.AreEqual(1L, await fixture.CountAsync("processing"));
        await using var check = fixture.Source.CreateCommand($"SELECT retained_bytes FROM {fixture.Table("storage_budget")}");
        Assert.AreEqual(firstCommits ? 0L : attempt.Message.Length, (long?)await check.ExecuteScalarAsync());
    }

    /// <summary>Proves the local lock is transactional, enforces the configured limit and never charges bytes.</summary>
    [TestMethod]
    public async Task EarlyLocalBudgetLockLeavesAccountingToTheActualEnvelope()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(capacity: 4096);
        await fixture.SqlAsync($"DELETE FROM {fixture.Table("storage_budget")}");
        var unlimited = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema
        });
        await using (ILocalTransaction noLimit = await fixture.Factory.BeginAsync("Messaging"))
        {
            await unlimited.LockLocalStorageBudgetAsync(noLimit.Context);
            Assert.AreEqual(TransactionOutcome.Committed, (await noLimit.CommitAsync()).Outcome);
        }

        await using (ILocalTransaction aborted = await fixture.Factory.BeginAsync("Messaging"))
        {
            await fixture.Store.LockLocalStorageBudgetAsync(aborted.Context);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await aborted.RollbackAsync()).Outcome);
        }
        Assert.AreEqual(0L, await fixture.CountAsync("storage_budget"));

        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            await fixture.Store.LockLocalStorageBudgetAsync(original.Context);
            await fixture.Store.LockLocalStorageBudgetAsync(original.Context);
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }

        var mismatch = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            MaximumRetainedEnvelopeBytes = 8192
        });
        await using (ILocalTransaction other = await fixture.Factory.BeginAsync("Messaging"))
        {
            InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => mismatch.LockLocalStorageBudgetAsync(other.Context));
            Assert.AreEqual("Messaging storage capacity mode differs from the owner's immutable deployed mode.", error.Message);
            Assert.IsTrue(other.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await other.RollbackAsync()).Outcome);
        }

        Assert.AreEqual(1L, await fixture.CountAsync("storage_budget"));
        await using var check = fixture.Source.CreateCommand($"""
            SELECT retained_bytes FROM {fixture.Table("storage_budget")}
            WHERE application=@application AND environment=@environment AND maximum_bytes=4096
            """);
        check.Parameters.AddWithValue("application", EnvironmentOptions.ApplicationName);
        check.Parameters.AddWithValue("environment", EnvironmentOptions.EnvironmentName);
        Assert.AreEqual(0L, (long?)await check.ExecuteScalarAsync());
    }

    [TestMethod]
    public async Task OriginalClaimChargesFiniteCapacityOnceBeforeAnotherIdentityCanEnter()
    {
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(capacity: attempt.Message.Length);
        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(original.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(original.Context, new(attempt.Key, claim.Record!.Version, 1)));
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }
        await using (ILocalTransaction repeated = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageProcessingClaim duplicate = await fixture.Store.ClaimProcessingAsync(repeated.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, duplicate.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await repeated.CommitAsync()).Outcome);
        }
        await using ILocalTransaction rejected = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingAttempt another = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await Assert.ThrowsExactlyAsync<MessageStorageCapacityException>(() => fixture.Store.ClaimProcessingAsync(rejected.Context, another));
        Assert.IsTrue(rejected.Context.IsRollbackOnly);
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await rejected.RollbackAsync()).Outcome);
        Assert.AreEqual(1L, await fixture.CountAsync("processing"));
    }

    [TestMethod]
    [DataRow("NEW.application := 'different-application';", MessageClaimDisposition.Corrupt)]
    [DataRow("NEW.environment := 'different-environment';", MessageClaimDisposition.Corrupt)]
    [DataRow("NEW.subscription := 'OtherSubscription';", MessageClaimDisposition.Corrupt)]
    [DataRow("NEW.message_id := gen_random_uuid();", MessageClaimDisposition.Corrupt)]
    [DataRow("NEW.state := 1;", MessageClaimDisposition.Corrupt)]
    [DataRow("NEW.version := 2;", MessageClaimDisposition.Corrupt)]
    [DataRow("NEW.provenance := 'invalid-json';", MessageClaimDisposition.Corrupt)]
    [DataRow("NEW.digest := decode(repeat('00', 32), 'hex');", MessageClaimDisposition.ContentConflict)]
    public async Task AlteredFreshRowCannotAcquireAnInboxClaim(string adjustment, MessageClaimDisposition expected)
    {
        using ActivityListener listener = ListenForPostgreSqlCommands();
        var commands = new List<string>();
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(capacity: attempt.Message.Length,
            observeCommand: commands.Add);
        await fixture.SqlAsync($"""
            CREATE FUNCTION {fixture.Table("alter_fresh_claim")}() RETURNS trigger LANGUAGE plpgsql
            AS $$ BEGIN {adjustment} RETURN NEW; END $$;
            CREATE TRIGGER alter_fresh_claim BEFORE INSERT ON {fixture.Table("processing")}
            FOR EACH ROW EXECUTE FUNCTION {fixture.Table("alter_fresh_claim")}();
            """);
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging"))
        {
            commands.Clear();
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
            Assert.AreEqual(expected, claim.Disposition);
            Assert.AreEqual(1, commands.Count(sql => sql.Contains(fixture.Table("processing"), StringComparison.Ordinal)));
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }
        Assert.AreEqual(0L, await fixture.CountAsync("processing"));
        await fixture.SqlAsync($"DROP TRIGGER alter_fresh_claim ON {fixture.Table("processing")}");
        await using ILocalTransaction retry = await fixture.Factory.BeginAsync("Messaging");
        Assert.AreEqual(MessageClaimDisposition.Acquired, (await fixture.Store.ClaimProcessingAsync(retry.Context, attempt)).Disposition);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompletionWithMissingOrWrongSchemaVersionCannotRunItsUpdate(bool missing)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await fixture.SqlAsync($"""
            CREATE SEQUENCE {fixture.Table("completion_updates")};
            CREATE FUNCTION {fixture.Table("count_completion")}() RETURNS trigger LANGUAGE plpgsql
            AS $$ BEGIN PERFORM nextval('{fixture.Table("completion_updates")}'); RETURN NEW; END $$;
            CREATE TRIGGER count_completion BEFORE UPDATE OF state ON {fixture.Table("processing")}
            FOR EACH ROW EXECUTE FUNCTION {fixture.Table("count_completion")}();
            """);
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
        Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
        PostgreSqlMessagingStore completionStore = fixture.Store;
        if (missing)
        {
            await fixture.SqlAsync($"DELETE FROM {fixture.Table("schema_version")}");
        }
        else
        {
            completionStore = new(new()
            {
                Schema = fixture.Schema,
                SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion
            });
        }
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => completionStore.CompleteProcessingAsync(
            owner.Context, new(attempt.Key, claim.Record!.Version, attempt.DeliveryOrdinal)));
        Assert.AreEqual("The selected messaging schema version is unsupported.", error.Message);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        await using var observation = fixture.Source.CreateCommand($"SELECT is_called FROM {fixture.Table("completion_updates")}");
        Assert.AreEqual(false, (bool?)await observation.ExecuteScalarAsync());
        Assert.AreEqual(0L, await fixture.CountAsync("processing"));
    }

    [TestMethod]
    public async Task ClaimAndCompletionRejectUnsupportedIsolationBeforeSendingSql()
    {
        using ActivityListener listener = ListenForPostgreSqlCommands();
        var commands = new List<string>();
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(observeCommand: commands.Add);
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging",
            new LocalTransactionOptions { Isolation = TransactionIsolation.RepeatableRead });
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        commands.Clear();
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => fixture.Store.ClaimProcessingAsync(owner.Context, attempt));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => fixture.Store.CompleteProcessingAsync(
            owner.Context, new(attempt.Key, 1, attempt.DeliveryOrdinal)));
        Assert.IsEmpty(commands);
        Assert.IsFalse(owner.Context.IsRollbackOnly);
    }

    private static ActivityListener ListenForPostgreSqlCommands()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
