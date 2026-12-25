using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresAtomicOperationTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PhasedSealBindsActualOriginalAndOptionalStageOnce(bool accepted)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var intent = await PrepareAsync(scope, "sealed", accepted: accepted);
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var result = await intent.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, result.Execution.Disposition);
            Assert.AreEqual(accepted, result.Receipt is not null);
            await AssertProofAsync(admin, null, null);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
            await using var repeat = await PrepareAsync(scope, "sealed", expected: 99, accepted: accepted);
            await using var other = await client.Factory.BeginAsync("Ledger");
            var replay = await repeat.ApplyAsync(other.Context);
            Assert.AreEqual(OperationExecutionDisposition.Replayed, replay.Execution.Disposition);
            Assert.AreEqual(result.Execution.Decision!.Value, replay.Execution.Decision!.Value);
            Assert.IsNull(replay.Receipt);
            await other.RollbackAsync();
            var service = scope.ServiceProvider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            var classified = await service.ClassifyOriginalAsync(PostgresOperationFixture.Request(key: "sealed", accepted: accepted));
            Assert.AreEqual(PostgreSqlOriginalDisposition.Replayed, classified.Disposition);
            Assert.AreEqual(result.Execution.Decision.Decision, classified.Decision!.Decision);
            await AssertProofAsync(admin, result.Receipt?.MessageId, 12);
            await CountsAsync(admin, 1, 1, accepted ? 1 : 0, accepted ? 1 : 0);
        }, finite: accepted, phased: true);
    }

    [TestMethod]
    [DataRow("seal-stale", PostgreSqlAtomicFailure.Stale)]
    [DataRow("seal-missing", PostgreSqlAtomicFailure.Incompatible)]
    [DataRow("seal-error", PostgreSqlAtomicFailure.None)]
    public async Task PhasedFailureAfterFinalizationRollsBackAllEffects(string key, PostgreSqlAtomicFailure failure)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var intent = await PrepareAsync(scope, key);
            await using var owner = await client.Factory.BeginAsync("Ledger");
            if (failure == PostgreSqlAtomicFailure.None)
            {
                var error = await Assert.ThrowsExactlyAsync<PostgresException>(() => intent.ApplyAsync(owner.Context));
                Assert.AreEqual("Unable to seal", error.MessageText);
            }
            else
            {
                var result = await intent.ApplyAsync(owner.Context);
                Assert.AreEqual(failure, result.Failure);
                Assert.IsNull(result.Receipt);
                Assert.IsNull(result.Execution.Reference);
            }
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
            await AssertProofAsync(admin, null, null);
        }, phased: true);
    }

    [TestMethod]
    [DataRow("commit")]
    [DataRow("rollback")]
    [DataRow("deactivate")]
    public async Task PhasedGroupFencePrecedesOriginalEvenWithALegacyWriter(string action)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var first = client.CreateScope();
            await using var next = client.CreateScope();
            await using var observer = await admin.Source.OpenConnectionAsync();
            await using var legacy = await client.Factory.BeginAsync("Ledger");
            await using var composed = await client.Factory.BeginAsync("Ledger");
            int blocker = await PostgresOperationFixture.PidAsync(legacy.Context);
            int waiter = await PostgresOperationFixture.PidAsync(composed.Context);
            await legacy.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"UPDATE \"{admin.Schema}\".counter_group SET active=@enabled WHERE resource='account-alpha' AND bucket=0";
                PostgresOperationFixture.Add(command, "enabled", action != "deactivate");
                Assert.AreEqual(1, await command.ExecuteNonQueryAsync(token));
            });
            await using var repeat = await PrepareAsync(next, "overlap");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var waiting = repeat.ApplyAsync(composed.Context, timeout.Token);
            try
            {
                await PostgresOperationFixture.ConfirmBlockedAsync(observer, waiter, blocker);
                await using var independent = client.CreateScope();
                await using var secondGroup = await PrepareAsync(independent, "other", amount: 11);
                await using var other = await client.Factory.BeginAsync("Ledger");
                Assert.AreEqual(OperationExecutionDisposition.Prepared, (await secondGroup.ApplyAsync(other.Context, timeout.Token)).Execution.Disposition);
                await other.RollbackAsync();

                // The lock holder can claim this exact original while the composed writer waits.
                if (action != "deactivate")
                {
                    var operations = first.ServiceProvider.GetRequiredService<IDurableOperationService>();
                    var original = await operations.ExecuteAsync<DebitInput, DebitReceipt>(legacy.Context,
                        PostgresOperationFixture.Request(key: "overlap"), (_, input, _) =>
                            Task.FromResult(OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount))),
                        timeout.Token);
                    Assert.AreEqual(OperationExecutionDisposition.Prepared, original.Disposition);
                }

                Assert.IsFalse(waiting.IsCompleted);
                if (action != "rollback")
                {
                    Assert.AreEqual(TransactionOutcome.Committed, (await legacy.CommitAsync()).Outcome);
                }
            }
            finally
            {
                if (legacy.Completion is null)
                {
                    await legacy.RollbackAsync();
                }
                await waiting;
            }

            var result = await waiting;
            if (action == "rollback")
            {
                Assert.AreEqual(OperationExecutionDisposition.Prepared, result.Execution.Disposition);
                Assert.AreEqual(TransactionOutcome.Committed, (await composed.CommitAsync()).Outcome);
                await CountsAsync(admin, 1, 1, 1, 1);
                await AssertProofAsync(admin, result.Receipt!.MessageId, 12);
            }
            else
            {
                if (action == "commit")
                {
                    Assert.AreEqual(OperationExecutionDisposition.Replayed, result.Execution.Disposition);
                }
                else
                {
                    Assert.AreEqual(PostgreSqlAtomicFailure.Stale, result.Failure);
                    Assert.IsTrue(composed.Context.IsRollbackOnly);
                }
                await composed.RollbackAsync();
                await CountsAsync(admin, action == "commit" ? 1 : 0, 0, 0, 0);
                await AssertProofAsync(admin, null, null);
            }
        }, phased: true);
    }

    [TestMethod]
    public async Task PhasedRecoveryComparesIntentWhenPreparationAndProtectionCannotProceed()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, outbox, _) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var service = provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            var contract = provider.GetRequiredKeyedService<PostgreSqlAtomicContract>("Debit");
            var readOnly = new PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(provider, contract,
                _ => throw new AssertFailedException("A recovery must never encode a mutation."));
            var request = PostgresOperationFixture.Request(key: "known");
            var changed = PostgresOperationFixture.Request(11, "known");
            var fresh = PostgresOperationFixture.Request(key: "fresh");
            await using var intent = await PrepareAsync(scope, "known");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var original = await intent.ApplyAsync(owner.Context);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
            foreach (var candidate in new[] { request, changed })
            {
                await using var denied = await PrepareAsync(scope, "known", amount: candidate.Input.Amount,
                    protection: Protection("another", Guid.NewGuid()));
                await using var writer = await client.Factory.BeginAsync("Ledger");
                Assert.AreEqual(PostgreSqlAtomicFailure.Denied, (await denied.ApplyAsync(writer.Context)).Failure);
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await writer.CommitAsync()).Outcome);
                Assert.AreEqual(candidate == request ? PostgreSqlOriginalDisposition.Replayed : PostgreSqlOriginalDisposition.KeyConflict,
                    (await readOnly.ClassifyOriginalAsync(candidate)).Disposition);
            }

            Assert.IsTrue(outbox.TryReserveOriginal(33_554_432, out var all));
            using (all)
            {
                foreach (var candidate in new[] { request, changed, fresh })
                {
                    var attempt = await service.PrepareAsync(candidate, input => new(new(1, input.Amount),
                        OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount)), Outgoing: new(input.Amount)));
                    Assert.AreEqual(PostgreSqlAtomicFailure.Capacity, attempt.Failure);
                    Assert.IsNull(attempt.Prepared);
                }

                var replay = await readOnly.ClassifyOriginalAsync(request);
                Assert.AreEqual(PostgreSqlOriginalDisposition.Replayed, replay.Disposition);
                Assert.AreEqual(original.Execution.Decision!.Value, replay.Decision!.Value);
                Assert.AreEqual(original.Execution.Reference!.IncarnationId, replay.Reference!.IncarnationId);
                Assert.IsNotNull(replay.ReadScopeCompletion);
                CollectionAssert.AreEquivalent(new[] { "debit.submit", "debit.read" }, client.Authorizer.Capabilities!.ToArray());
                var conflict = await readOnly.ClassifyOriginalAsync(changed);
                Assert.AreEqual(PostgreSqlOriginalDisposition.KeyConflict, conflict.Disposition);
                Assert.IsNull(conflict.Decision);
                Assert.AreEqual(PostgreSqlOriginalDisposition.NotObserved, (await readOnly.ClassifyOriginalAsync(fresh)).Disposition);
                var lookup = await provider.GetRequiredService<IDurableOperationService>()
                    .GetResultAsync<DebitReceipt>(new("Debit", "alpha", "known"));
                Assert.AreEqual(original.Execution.Decision.Value, lookup.Decision!.Value);

                client.Authorizer.Allowed = false;
                Assert.AreEqual(PostgreSqlOriginalDisposition.Denied, (await service.ClassifyOriginalAsync(request)).Disposition);
                client.Authorizer.Allowed = true;
                client.Codec.RejectDecode = true;
                Assert.AreEqual(PostgreSqlOriginalDisposition.Incompatible, (await service.ClassifyOriginalAsync(request)).Disposition);
                client.Codec.RejectDecode = false;
                await admin.ExecuteAsync($"UPDATE {admin.JournalTable} SET fingerprint_version=27 WHERE idempotency_key='known'");
                Assert.AreEqual(PostgreSqlOriginalDisposition.Incompatible, (await service.ClassifyOriginalAsync(changed)).Disposition);
            }
            Assert.IsTrue(outbox.TryReserveOriginal(33_554_432, out var available));
            available!.Dispose();
            await CountsAsync(admin, 1, 1, 1, 1);
            await AssertProofAsync(admin, original.Receipt!.MessageId, 12);
        }, phased: true);
    }

    [TestMethod]
    public async Task PhasedFullDocumentPlusProofUsesFiniteAdmissionAndRejectsOneExtraByte()
    {
        const int envelope = 20 * 1024 * 1024 + 4 * 1024 * 1024;
        const int budget = 32 * 1024 * 1024;
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, outbox, _) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var contract = provider.GetRequiredKeyedService<PostgreSqlAtomicContract>("Debit");
            var request = PostgresOperationFixture.Request(key: "maximum");
            static PostgreSqlAtomicPlan<CounterUpdate, DebitReceipt, int> Plan(DebitInput input) => new(new(0, input.Amount),
                OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount)),
                Protection("maximum", Guid.NewGuid()), new(input.Amount));
            int length = envelope + 1;
            using var cancellation = new CancellationTokenSource();
            bool cancel = false;
            var service = new PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>(provider, contract, update =>
            {
                var bytes = new byte[length];
                Encode(update).CopyTo(bytes, 0);
                if (cancel)
                {
                    cancellation.Cancel();
                }
                return bytes;
            });

            var overflow = await service.PrepareAsync(request, Plan);
            Assert.AreEqual(PostgreSqlAtomicFailure.Capacity, overflow.Failure);
            Assert.IsNull(overflow.Prepared);
            length = envelope;
            cancel = true;
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => service.PrepareAsync(request, Plan, cancellation.Token));
            cancel = false;
            Assert.IsTrue(outbox.TryReserveOriginal(budget - envelope - 19, out var pressure));
            using (pressure)
            {
                Assert.AreEqual(PostgreSqlAtomicFailure.Capacity, (await service.PrepareAsync(request, Plan)).Failure);
            }
            await using (var abandoned = (await service.PrepareAsync(request, Plan)).Prepared!)
            {
                Assert.IsNotNull(abandoned);
                Assert.IsFalse(outbox.TryReserveOriginal(budget - envelope, out IDisposable? _));
            }
            Assert.IsTrue(outbox.TryReserveOriginal(budget, out var released));
            released!.Dispose();
            await CountsAsync(admin, 0, 0, 0, 0);

            await using var prepared = (await service.PrepareAsync(request, Plan)).Prepared!;
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var applied = await prepared.ApplyAsync(owner.Context);
            Assert.AreEqual(PostgreSqlAtomicFailure.None, applied.Failure);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
            Assert.IsTrue(outbox.TryReserveOriginal(budget, out var available));
            available!.Dispose();
            await AssertProofAsync(admin, applied.Receipt!.MessageId, envelope);
            await CountsAsync(admin, 1, 1, 1, 1);
        }, phased: true, maximumMutationBytes: envelope);
    }

    [TestMethod]
    public async Task PhasedInstallerAndFinalGateRejectIncompatibleEvidence()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, login) =>
        {
            await using var scope = client.CreateScope();
            var contract = scope.ServiceProvider.GetRequiredKeyedService<PostgreSqlAtomicContract>("Debit");
            await admin.ExecuteAsync($"REVOKE EXECUTE ON FUNCTION \"{admin.Schema}\".seal_counter FROM {login}");
            var refused = await Assert.ThrowsExactlyAsync<PostgresException>(() => admin.ExecuteAsync(contract.GetInstallationSql()));
            StringAssert.Contains(refused.MessageText, "v2 domain owner and final proof");

            // Make the persisted record disagree with the proposed identity inside the actual INSERT.
            await admin.ExecuteAsync($"""
                GRANT EXECUTE ON FUNCTION "{admin.Schema}".seal_counter TO {login};
                CREATE FUNCTION "{admin.Schema}".rewrite_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    NEW.record_id := gen_random_uuid();
                    RETURN NEW;
                END $$;
                CREATE TRIGGER change_identity BEFORE INSERT ON "{admin.Schema}_m".outbox
                    FOR EACH ROW EXECUTE FUNCTION "{admin.Schema}".rewrite_receipt();
                """);
            await using var intent = await PrepareAsync(scope, "contradiction");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var result = await intent.ApplyAsync(owner.Context);
            Assert.AreEqual(PostgreSqlAtomicFailure.Incompatible, result.Failure);
            Assert.IsNull(result.Receipt);
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
            await AssertProofAsync(admin, null, null);
        }, phased: true);
    }

    private static string PhaseFunctions(PostgresOperationFixture admin, string login) => $"""
        CREATE TABLE "{admin.Schema}".counter_group(resource text, bucket int, active boolean NOT NULL DEFAULT true,
            PRIMARY KEY(resource,bucket));
        INSERT INTO "{admin.Schema}".counter_group(resource,bucket)
            SELECT resource,bucket FROM "{admin.Schema}".counter CROSS JOIN generate_series(0,1) bucket;
        GRANT SELECT, UPDATE ON "{admin.Schema}".counter_group TO {login};
        CREATE TABLE "{admin.Schema}".proof (
            incarnation uuid PRIMARY KEY, message uuid UNIQUE, mutation_bytes integer NOT NULL);
        GRANT INSERT ON "{admin.Schema}".proof TO {login};
        CREATE FUNCTION "{admin.Schema}".lock_counter(text,text,text,text,text,text,text,bytea)
        RETURNS boolean LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $group$
        DECLARE enabled boolean;
        BEGIN
            -- The low bit in the amount field selects one of two groups within a resource.
            IF $5 IS NULL OR octet_length($8)<12 THEN RETURN NULL; END IF;
            SELECT active INTO enabled FROM "{admin.Schema}".counter_group
                WHERE resource=$7 AND bucket=(get_byte($8,11) & 1) FOR UPDATE;
            RETURN enabled;
        END
        $group$;
        CREATE FUNCTION "{admin.Schema}".seal_counter(
            text,text,text,text,text,text,text,uuid,bytea,smallint,bytea,text,uuid,uuid,bytea,
            timestamptz,timestamptz,timestamptz,timestamptz,timestamptz,timestamptz,uuid[],uuid[],uuid[])
        RETURNS boolean LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $proof$
        BEGIN
            IF NOT EXISTS (SELECT FROM {admin.JournalTable} j
                WHERE j.application=$1 AND j.environment=$2 AND j.scope=$3 AND j.operation_name=$4 AND j.idempotency_key=$5
                AND j.resource_type=$6 AND j.resource_identifier=$7 AND j.incarnation_id=$8 AND j.finalized
                AND j.claim_xid=pg_current_xact_id() AND j.business_decision=$10 AND j.result_payload IS NOT DISTINCT FROM $11
                AND j.error_code IS NOT DISTINCT FROM $12 AND j.recorded_at=$16 AND j.result_expires_at IS NOT DISTINCT FROM $17
                AND j.protection_expires_at IS NOT DISTINCT FROM $18 AND j.membership_count=cardinality($22))
                OR cardinality($22)<>(SELECT count(*) FROM {admin.MembershipTable} m JOIN unnest($22,$23) ids(id,generation)
                    ON m.protection_id=ids.id AND m.generation_id=ids.generation WHERE incarnation_id=$8)
                OR cardinality($24)<>(SELECT count(*) FROM {admin.ProtectionTable}
                    WHERE protection_id=ANY($24) AND closed_recorded_at IS NOT NULL) THEN
                RAISE EXCEPTION 'Missing finalized original or protection evidence';
            END IF;
            IF $10=1 THEN
                IF $13 IS NOT NULL OR $14 IS NOT NULL OR $15 IS NOT NULL OR $19 IS NOT NULL OR $20 IS NOT NULL OR $21 IS NOT NULL THEN
                    RAISE EXCEPTION 'Unexpected event';
                END IF;
            ELSIF NOT EXISTS (SELECT FROM "{admin.Schema}_m".outbox o WHERE o.record_id=$13 AND o.message_id=$14
                AND o.staged_xid=pg_current_xact_id() AND o.digest=$15 AND o.digest=sha256(o.envelope) AND o.created_at=$19)
                OR NOT EXISTS (SELECT FROM "{admin.Schema}_m".storage_budget WHERE retained_bytes>0) THEN
                RAISE EXCEPTION 'Missing actual stage';
            END IF;
            INSERT INTO "{admin.Schema}".proof VALUES ($8,$14,octet_length($9));
            IF $5='seal-stale' THEN RETURN false; END IF;
            IF $5='seal-missing' THEN RETURN NULL; END IF;
            IF $5='seal-error' THEN RAISE EXCEPTION 'Unable to seal'; END IF;
            RETURN true;
        END
        $proof$;
        REVOKE ALL ON FUNCTION "{admin.Schema}".lock_counter, "{admin.Schema}".seal_counter FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION "{admin.Schema}".lock_counter, "{admin.Schema}".seal_counter TO {login};
        """;

    private static async Task AssertProofAsync(PostgresOperationFixture admin, Guid? message, int? length)
    {
        await using var connection = await admin.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"SELECT message,mutation_bytes FROM \"{admin.Schema}\".proof", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.AreEqual(length.HasValue, await reader.ReadAsync());
        if (length.HasValue)
        {
            Assert.AreEqual(message, await reader.IsDBNullAsync(0) ? (Guid?)null : reader.GetGuid(0));
            Assert.AreEqual(length.Value, reader.GetInt32(1));
            Assert.IsFalse(await reader.ReadAsync());
        }
    }

    private static PostgreSqlAtomicContract PhasedContract(string schema, string login, int maximumMutationBytes)
        => new("Debit", "Ledger", "cislib_tests", schema, schema + "_m", schema, "apply_counter", login,
            Guid.NewGuid(), "updates", maximumMutationBytes, new("lock_counter", "seal_counter"));
}
