using CIS.CommonTesting;
using CIS.Operations;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.CommonTesting;

[TestClass]
public sealed class ScriptedOperationProtectionServiceTests
{
    [TestMethod]
    public async Task ExistingTargetRequiresTheSameScriptIssuerAdmissionAndContext()
    {
        var scripts = new ScriptedOperationProtectionService();
        var otherScripts = new ScriptedOperationProtectionService();
        var transactions = new ScriptedLocalTransactionFactory();
        transactions.Enqueue();
        transactions.Enqueue();
        await using ILocalTransaction original = await transactions.BeginAsync("Ledger");
        await using ILocalTransaction other = await transactions.BeginAsync("Ledger");
        var lookup = new OperationLookupRequest("Debit", "account", "key");
        var reference = new OperationReference(new("LedgerApp", "Development", "account", "Debit", "key"), Guid.NewGuid());
        var request = new OperationProtectionChangeRequest(
            [OperationProtectionChange.Attach(Locator(), new("retention", 1))], OperationProtectionTarget.Existing(lookup, reference));
        var outcome = new OperationProtectionChangeResult([new(OperationProtectionChangeDisposition.Staged, true)]);

        scripts.EnqueueAuthorization(OperationProtectionAuthorizationDisposition.Authorized);
        scripts.EnqueueLock(OperationProtectionChangeDisposition.Locked);
        scripts.EnqueueApply(outcome);
        otherScripts.EnqueueApply(outcome);

        var authorization = await scripts.AuthorizeChangeAsync(request);
        Assert.IsNotNull(authorization.Change);
        var locked = await scripts.LockTargetAsync(original.Context, authorization.Change);
        Assert.IsNotNull(locked.Target);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            otherScripts.ApplyAsync(original.Context, authorization.Change, lockedTarget: locked.Target));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            scripts.ApplyAsync(other.Context, authorization.Change, lockedTarget: locked.Target));
        Assert.AreEqual(1, scripts.PendingScripts);
        Assert.AreEqual(1, otherScripts.PendingScripts);
        Assert.IsEmpty(otherScripts.Calls);

        var staged = await scripts.ApplyAsync(original.Context, authorization.Change, lockedTarget: locked.Target);
        Assert.AreSame(outcome, staged);
        CollectionAssert.AreEqual(new[] { ScriptedOperationProtectionCallKind.Authorize, ScriptedOperationProtectionCallKind.LockTarget,
            ScriptedOperationProtectionCallKind.Apply }, scripts.Calls.Select(call => call.Kind).ToArray());
        Assert.AreSame(original.Context, scripts.Calls[1].Context);
        Assert.AreSame(original.Context, scripts.Calls[2].Context);
        Assert.IsNull(original.Completion);
        Assert.IsFalse(original.Context.IsRollbackOnly);

        scripts.EnqueueApply(outcome);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            scripts.ApplyAsync(original.Context, authorization.Change, lockedTarget: locked.Target));
        Assert.AreEqual(1, scripts.PendingScripts);
    }

    [TestMethod]
    public async Task BoundsWrongMethodAndPreCancellationPreservePendingScripts()
    {
        var scripts = new ScriptedOperationProtectionService(scriptCapacity: 1, recordingCapacity: 1);
        var locator = Locator();
        var request = new OperationProtectionChangeRequest([OperationProtectionChange.CloseAndRelease(locator)]);
        var inspection = OperationProtectionInspectionRequest.Header(locator);
        var missing = new OperationProtectionInspection(OperationProtectionInspectionDisposition.Missing);
        scripts.EnqueueAuthorization(OperationProtectionAuthorizationDisposition.Denied);
        Assert.ThrowsExactly<InvalidOperationException>(() => scripts.EnqueueInspection(missing));

        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var cancellation = await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => scripts.AuthorizeChangeAsync(request, canceled.Token));
        Assert.AreEqual(canceled.Token, cancellation.CancellationToken);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => scripts.InspectAsync(inspection));
        Assert.AreEqual(1, scripts.PendingScripts);
        Assert.IsEmpty(scripts.Calls);

        var denied = await scripts.AuthorizeChangeAsync(request);
        Assert.AreEqual(OperationProtectionAuthorizationDisposition.Denied, denied.Disposition);
        Assert.IsNull(denied.Change);
        var recorded = scripts.Calls;
        scripts.EnqueueInspection(missing);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => scripts.InspectAsync(inspection));
        Assert.AreEqual(1, scripts.PendingScripts);
        Assert.AreSame(recorded.Single(), scripts.Calls.Single());
    }

    [TestMethod]
    public async Task AcknowledgedScriptFaultRetainsItsOriginalIdentityAndFaultedState()
    {
        var scripts = new ScriptedOperationProtectionService();
        var fault = new OperationCanceledException("Cancellation reported by the script.");
        scripts.EnqueueFailure(ScriptedOperationProtectionCallKind.Inspect, fault);

        Task<OperationProtectionInspection> attempt = scripts.InspectAsync(OperationProtectionInspectionRequest.Header(Locator()));
        Assert.AreSame(fault, await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => attempt));
        Assert.IsTrue(attempt.IsFaulted);
        Assert.AreEqual(ScriptedOperationProtectionCallKind.Inspect, scripts.Calls.Single().Kind);
        Assert.AreEqual(0, scripts.PendingScripts);
    }

    private static OperationProtectionLocator Locator() => new("Reservation", "account", "reservation", Guid.NewGuid());
}
