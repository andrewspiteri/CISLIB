using System.Text;
using CIS.CommonTesting;
using CIS.Management;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementSchedulerDeliveryTests
{
    private const string App = "11111111-1111-1111-1111-111111111111";
    private const string ObjectId = "22222222-2222-2222-2222-222222222222";
    private const string Attempt = "33333333-3333-3333-3333-333333333333";
    private const string Registration = "44444444-4444-4444-4444-444444444444";
    private const string Time = "2026-11-28T12:00:00.0000000Z";

    [TestMethod]
    public async Task EventBridgeRechecksCurrentNativeApplicationAndExactSourceAuthorityAfterTheAwaitedHandoff()
    {
        var client = new ScriptedManagementSchedulerClient();
        var policy = new DeliveryPolicy();
        using ServiceProvider services = Services(policy);
        await using ILocalTransaction owner = await Owner();
        var command = new ManagementSchedulerEventCommand(1, Attempt, Time, new("ledger.event", 1), "{}");
        var submission = new ManagementSchedulerEventSubmission(App, ObjectId, command);
        var handler = new ManagementSchedulerEventMessageHandler(client, "Ledger", "Development", "Management", "Development");
        PendingManagementCall pending = client.EnqueuePending(ScriptedManagementSchedulerCallKind.SubmitEvent,
            ManagementSchedulerWorkerTests.Success(new ManagementSchedulerEventReceipt(App, ObjectId, Attempt, "accepted", Time)));
        Task handoff = handler.HandleAsync(Context(owner, services, new ManagementSchedulerEventSubmissionCodec().Contract), submission);
        await pending.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        policy.Allowed = false;
        pending.Release();
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => handoff);
        Assert.HasCount(1, client.Calls);
        Assert.AreEqual(ManagementSchedulerDeliveryAuthority.EventTarget("Management", "Development", App, ObjectId), policy.Targets[0]);
        Assert.AreEqual(ManagementSchedulerDeliveryAuthority.EventSubmit, policy.Capabilities[0]);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        Assert.IsNull(owner.Completion, "The bridge never owns inbox transaction completion.");
    }

    [TestMethod]
    public async Task CommittedOutcomeBridgeEstablishesOriginalBusinessThenItsDurableActualEntryWithoutDependingOnNewJobsAdmission()
    {
        var client = new ScriptedManagementSchedulerClient();
        var policy = new DeliveryPolicy();
        using ServiceProvider services = Services(policy);
        await using ILocalTransaction owner = await Owner();
        ManagementSchedulerOutcomeIntent intent = Outcome();
        client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            ManagementSchedulerWorkerTests.Success(new ManagementReportReceipt(Registration, "scheduler-attempt", "3", "4", "replayed", Time)));
        client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            ManagementSchedulerWorkerTests.Success(new ManagementReportReceipt(Registration, "scheduler-attempt", "2", "4", "replayed", Time)));
        await new ManagementSchedulerOutcomeMessageHandler(client, "Management", "Development")
            .HandleAsync(Context(owner, services, new ManagementSchedulerOutcomeIntentCodec().Contract), intent);
        Assert.HasCount(2, client.Calls);
        Assert.IsTrue(client.Calls.All(call => call.ApplicationId == App && call.ResourceId == ObjectId && call.RelatedId == Attempt));
        Assert.HasCount(4, policy.Targets);
        Assert.IsTrue(policy.Targets.All(target => target == ManagementSchedulerDeliveryAuthority.OutcomeTarget("Management", "Development", App, ObjectId)));
        Assert.IsTrue(policy.Capabilities.All(capability => capability == ManagementSchedulerDeliveryAuthority.OriginalReport));
        Assert.IsFalse(owner.Context.IsRollbackOnly);
        Assert.IsNull(owner.Completion);
        Assert.IsFalse(intent.Report.CallbackSettled);
        Assert.IsNull(intent.Report.CleanupSucceeded);
    }

    [TestMethod]
    [DataRow("human")]
    [DataRow("foreign")]
    [DataRow("denied")]
    public async Task RetainedExecutorMetadataNeverSuppliesTheCurrentDeliveryOwnerOrItsNativeGrant(string denial)
    {
        var client = new ScriptedManagementSchedulerClient();
        var policy = new DeliveryPolicy();
        if (denial == "human")
        {
            policy.Current = Caller(SecurityActorKind.User, null);
        }
        else if (denial == "foreign")
        {
            policy.Current = Caller(SecurityActorKind.Application, "AnotherApplication");
        }
        else
        {
            policy.Allowed = false;
        }
        using ServiceProvider services = Services(policy);
        await using ILocalTransaction owner = await Owner();
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => new ManagementSchedulerOutcomeMessageHandler(client, "Management", "Development")
            .HandleAsync(Context(owner, services, new ManagementSchedulerOutcomeIntentCodec().Contract), Outcome()));
        Assert.IsEmpty(client.Calls);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CheckpointDeliveryConfirmsActualEntryAndAcceptsOnlyTheExplicitKnownProgressCoalescingReceipt(bool coalesced)
    {
        var client = new ScriptedManagementSchedulerClient();
        using ServiceProvider services = Services(new());
        await using ILocalTransaction owner = await Owner();
        ManagementSchedulerOutcomeIntent checkpoint = Outcome() with
        {
            Report = new(1, "5", Time, "progress", Progress: new("7", null, "Committed checkpoint"))
        };
        client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            ManagementSchedulerWorkerTests.Success(new ManagementReportReceipt(Registration, "scheduler-attempt", "2", "2", "accepted", Time)));
        client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            ManagementSchedulerWorkerTests.Success(new ManagementReportReceipt(Registration, "scheduler-attempt", "5", coalesced ? "2" : "5",
                coalesced ? "replayed" : "accepted", Time)));
        await new ManagementSchedulerOutcomeMessageHandler(client, "Management", "Development")
            .HandleAsync(Context(owner, services, new ManagementSchedulerOutcomeIntentCodec().Contract), checkpoint);
        Assert.HasCount(2, client.Calls);
        Assert.IsFalse(owner.Context.IsRollbackOnly);
        Assert.IsNull(owner.Completion);
        Assert.IsNull(checkpoint.Report.BusinessOutcome);
        Assert.IsNull(checkpoint.Report.BusinessCompletion);
    }

    [TestMethod]
    public async Task AnUnrelatedNativeReceiptCannotAcknowledgeTheOriginalOutcomeIntent()
    {
        var client = new ScriptedManagementSchedulerClient();
        using ServiceProvider services = Services(new());
        await using ILocalTransaction owner = await Owner();
        client.EnqueueResult(ScriptedManagementSchedulerCallKind.ReportAttempt,
            ManagementSchedulerWorkerTests.Success(new ManagementReportReceipt(Guid.NewGuid().ToString("D"), "scheduler-attempt", "3", "3", "accepted", Time)));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new ManagementSchedulerOutcomeMessageHandler(client, "Management", "Development")
            .HandleAsync(Context(owner, services, new ManagementSchedulerOutcomeIntentCodec().Contract), Outcome()));
        Assert.HasCount(1, client.Calls);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
    }

    [TestMethod]
    public void OutcomeFramingRejectsDuplicateFieldsAndAnyInventedCleanupOrMissingDurableEntry()
    {
        var codec = new ManagementSchedulerOutcomeIntentCodec();
        ManagementSchedulerOutcomeIntent intent = Outcome();
        byte[] valid = codec.Encode(intent);
        Assert.IsTrue(codec.TryDecode(codec.Contract, valid, out ManagementSchedulerOutcomeIntent? decoded));
        Assert.AreEqual(intent, decoded);
        Assert.ThrowsExactly<ArgumentException>(() => codec.Encode(intent with { Report = intent.Report with { CallbackSettled = true } }));
        Assert.ThrowsExactly<ArgumentException>(() => codec.Encode(intent with { Report = intent.Report with { CleanupSucceeded = false } }));
        Assert.ThrowsExactly<ArgumentException>(() => codec.Encode(intent with { Entered = intent.Entered with { Phase = "progress" } }));
        ManagementSchedulerOutcomeIntent checkpoint = intent with
        {
            Report = new(1, "5", Time, "progress", Progress: new("7", null, "Checkpoint committed"))
        };
        Assert.IsTrue(codec.TryDecode(codec.Contract, codec.Encode(checkpoint), out ManagementSchedulerOutcomeIntent? observed));
        Assert.IsNull(observed!.Report.BusinessCompletion);
        Assert.IsNull(observed.Report.BusinessOutcome);
        Assert.ThrowsExactly<ArgumentException>(() => codec.Encode(checkpoint with { Report = checkpoint.Report with { Sequence = "4" } }));
        Assert.ThrowsExactly<ArgumentException>(() => codec.Encode(checkpoint with { Report = checkpoint.Report with { BusinessCompletion = "committed" } }));
        string duplicate = Encoding.UTF8.GetString(valid).Replace("\"sequence\":\"2\"", "\"sequence\":\"2\",\"sequence\":\"2\"", StringComparison.Ordinal);
        Assert.IsFalse(codec.TryDecode(codec.Contract, Encoding.UTF8.GetBytes(duplicate), out _));
    }

    private static ManagementSchedulerOutcomeIntent Outcome() => new(App, ObjectId, Attempt, Registration,
        new("Ledger", "Development", "issuer", "original-worker", "binding", "native"),
        new(1, "2", Time, "entered"), new(1, "3", Time, "settled", "failed", "committed", false));

    private static ServiceProvider Services(DeliveryPolicy policy) => new ServiceCollection()
        .AddSingleton<ICallerContextAccessor>(policy).AddSingleton<ICapabilityAuthorizer>(policy).BuildServiceProvider();
    private static Task<ILocalTransaction> Owner()
    {
        var factory = new ScriptedLocalTransactionFactory();
        factory.Enqueue();
        return factory.BeginAsync("inbox");
    }
    private static MessageHandlerContext Context(ILocalTransaction owner, IServiceProvider services, MessageContract contract)
        => new(owner.Context, services, new(Guid.NewGuid(), MessageKind.Event, contract, "reported-publisher", "reported-environment",
            DateTimeOffset.UtcNow, "{}"u8.ToArray()));
    private static CallerContext Caller(SecurityActorKind kind = SecurityActorKind.Application, string? application = "Ledger")
        => new("unit", "unit", new("native-broker-issuer", "native-publisher"), kind, application,
            application is null ? null : "Development", new(DateTimeOffset.UnixEpoch), "unit-policy");

    private sealed class DeliveryPolicy : ICallerContextAccessor, ICapabilityAuthorizer
    {
        internal bool Allowed = true;
        internal readonly List<CapabilityTarget> Targets = [];
        internal readonly List<string> Capabilities = [];
        public CallerContext Current { get; set; } = Caller();
        public ValueTask<AuthorizationDecision> AuthorizeAsync(IReadOnlyList<string> capabilities, CapabilityTarget target,
            CancellationToken cancellationToken = default)
        {
            Targets.Add(target);
            Capabilities.AddRange(capabilities);
            return ValueTask.FromResult(Allowed ? AuthorizationDecision.Allow
                : AuthorizationDecision.Deny(new(SecurityFailureKind.CapabilityDenied, "The unit policy is closed.")));
        }
    }
}
