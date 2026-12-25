using CIS.Operations;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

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
