using CIS.Operations;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresOperationProtectionTests
{
    [TestMethod]
    public async Task MemberPagesExposeOnlyTheExactProtectedIncarnationsAndRetainedRepresentations()
    {
        await using var fixture = await CreateAsync();
        await using var scope = fixture.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var lifecycle = Locator("paged");
        var missing = await protections.InspectAsync(OperationProtectionInspectionRequest.Members(lifecycle, 1));
        Assert.AreEqual(OperationProtectionInspectionDisposition.Missing, missing.Disposition);

        var first = await CreateProtectionAsync(fixture, operations, protections, lifecycle, "accepted");
        var change = await AuthorizeAsync(protections, OperationProtectionTarget.Initial(Lookup("rejected")),
            OperationProtectionChange.Attach(lifecycle, ReservationContract));
        await using var owner = await fixture.Factory.BeginAsync("Ledger");
        var rejected = await PrepareAsync(fixture, operations, owner.Context, "rejected", accepted: false);
        var staged = await protections.ApplyAsync(owner.Context, change, initialOperation: rejected.Reference);
        Assert.IsTrue(staged.RequestedGuaranteeSatisfied);
        await CommitAsync(owner);
        await CreateProtectionAsync(fixture, operations, protections, Locator("unrelated"), "unrelated");

        var page = await protections.InspectAsync(OperationProtectionInspectionRequest.Members(lifecycle, 1));
        Assert.AreEqual(OperationProtectionInspectionDisposition.Found, page.Disposition);
        Assert.IsNotNull(page.Continuation);
        var next = await protections.InspectAsync(OperationProtectionInspectionRequest.Members(lifecycle, 2, page.Continuation));
        Assert.AreEqual(OperationProtectionInspectionDisposition.Found, next.Disposition);
        Assert.IsNull(next.Continuation);
        var members = new[] { page.Memberships!.Single(), next.Memberships!.Single() };
        CollectionAssert.AreEquivalent(new[] { first, rejected.Reference! }, members.Select(row => row.Operation).ToArray());
        foreach (var member in members)
        {
            Assert.AreEqual(lifecycle.GenerationId, member.Header.Reference.GenerationId);
            Assert.AreEqual(new OperationContract("debit-input", 1), member.Representation?.FingerprintContract);
            Assert.AreEqual(new OperationContract("debit-receipt", 1), member.Representation?.ResultContract);
            Assert.IsTrue(member.Representation?.ResultBytes > 0);
        }

        Assert.AreEqual(20, members.Single(member => member.Operation == first).Representation!.ResultBytes);
        var replacement = await protections.InspectAsync(OperationProtectionInspectionRequest.Members(Locator("paged")));
        Assert.AreEqual(OperationProtectionInspectionDisposition.Incompatible, replacement.Disposition);
        Assert.IsNull(replacement.Memberships);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            protections.InspectAsync(OperationProtectionInspectionRequest.Members(Locator("unrelated"), 1, page.Continuation)));
    }

    [TestMethod]
    [DataRow("application")]
    [DataRow("environment")]
    [DataRow("scope")]
    [DataRow("authority_database")]
    [DataRow("resource_type")]
    [DataRow("resource_identifier")]
    [DataRow("allowed_operation_names")]
    [DataRow("duplicate-name")]
    [DataRow("retention_format")]
    [DataRow("base_retention_format")]
    [DataRow("base_duplicate_microseconds")]
    [DataRow("base_result_microseconds")]
    public async Task ForeignMembershipAndInconsistentBaseTermsBlockReplayAndDeletion(string change)
    {
        await using var fixture = await CreateAsync();
        await using var scope = fixture.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var cleanup = scope.ServiceProvider.GetRequiredService<IOperationRetentionMaintenance>();
        var retained = await CreateProtectionAsync(fixture, operations, protections, Locator("original"), "receipt");
        if (change.StartsWith("base_", StringComparison.Ordinal))
        {
            string assignment = change switch
            {
                "base_retention_format" => "base_retention_format = 2",
                "base_duplicate_microseconds" => "base_duplicate_microseconds = 2",
                "base_result_microseconds" => "base_result_microseconds = 2, base_duplicate_microseconds = 2",
                _ => throw new AssertFailedException()
            };
            await fixture.ExecuteAsync($"UPDATE {fixture.JournalTable} SET {assignment}");
        }
        else
        {
            // Keep the permanent header, its trigger and both foreign keys intact.
            // Simulate an inconsistent import by linking to a second, valid header.
            string Field(string column) => column == change ? "'Other'" : column;
            string names = change switch
            {
                "allowed_operation_names" => "ARRAY['Other']",
                "duplicate-name" => "ARRAY['Debit','Debit']",
                _ => "allowed_operation_names"
            };
            string format = change == "retention_format" ? "2" : "retention_format";
            await fixture.ExecuteAsync($"""
                WITH replacement AS (
                    INSERT INTO {fixture.ProtectionTable}
                        (application, environment, scope, protection_kind, lifecycle_id, generation_id,
                         authority_database, resource_type, resource_identifier, allowed_operation_names,
                         policy_id, policy_version, retention_format, result_tail_microseconds, duplicate_tail_microseconds)
                    SELECT {Field("application")}, {Field("environment")}, {Field("scope")},
                           protection_kind, 'replacement', gen_random_uuid(), {Field("authority_database")},
                           {Field("resource_type")}, {Field("resource_identifier")}, {names},
                           policy_id, policy_version, {format}, result_tail_microseconds, duplicate_tail_microseconds
                    FROM {fixture.ProtectionTable} WHERE lifecycle_id = 'original'
                    RETURNING protection_id, generation_id
                )
                UPDATE {fixture.MembershipTable} AS membership
                SET protection_id = replacement.protection_id, generation_id = replacement.generation_id
                FROM replacement
                """);
        }

        Assert.AreEqual(OperationLookupDisposition.Unavailable,
            (await operations.GetResultAsync<DebitReceipt>(Lookup("receipt"))).Disposition);
        foreach (int amount in new[] { 10, 11 })
        {
            await using var owner = await fixture.Factory.BeginAsync("Ledger");
            var result = await operations.ExecuteAsync<DebitInput, DebitReceipt>(owner.Context,
                PostgresOperationFixture.Request(amount, "receipt"), NeverExecute);
            Assert.AreEqual(amount == 10 ? OperationExecutionDisposition.Incompatible : OperationExecutionDisposition.KeyConflict,
                result.Disposition);
            Assert.IsNull(result.Decision);
            await owner.RollbackAsync();
        }

        var batch = await cleanup.RunAsync(new("Debit", "alpha"));
        Assert.AreEqual(1, batch.Traversal?.Incompatible);
        Assert.AreEqual(0, batch.ConfirmedPayloadsCleared);
        Assert.AreEqual(0, batch.ConfirmedRowsDeleted);
        await using var observer = await fixture.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT octet_length(result_payload) FROM {fixture.JournalTable} WHERE incarnation_id = @incarnation
            """, observer);
        command.Parameters.AddWithValue("incarnation", retained.IncarnationId);
        Assert.AreEqual(20, await command.ExecuteScalarAsync());
    }

    [TestMethod]
    [DataRow("application")]
    [DataRow("environment")]
    [DataRow("scope")]
    [DataRow("authority_database")]
    [DataRow("resource_type")]
    [DataRow("resource_identifier")]
    [DataRow("operation_name")]
    public async Task MemberInspectionRefusesJournalIdentityDriftWithoutReturningPartialRows(string column)
    {
        await using var fixture = await CreateAsync();
        await using var scope = fixture.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        var protections = scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();
        var lifecycle = Locator("drift");
        await CreateProtectionAsync(fixture, operations, protections, lifecycle, "observed");
        await fixture.ExecuteAsync($"UPDATE {fixture.JournalTable} SET {column} = 'Other' WHERE idempotency_key = 'observed'");

        var result = await protections.InspectAsync(OperationProtectionInspectionRequest.Members(lifecycle));
        Assert.AreEqual(OperationProtectionInspectionDisposition.Incompatible, result.Disposition);
        Assert.IsNull(result.Header);
        Assert.IsNull(result.Memberships);
        Assert.IsNull(result.Continuation);
    }
}
