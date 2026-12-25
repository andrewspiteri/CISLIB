using CIS.Management;
using CIS.Management.Wire;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementKnownValueTests
{
    [TestMethod]
    public void MetadataKeepsOriginalOutcomeCurrentAttemptAndBusinessRejectionIndependent()
    {
        var decision = new ManagementMetadataDecision(1, App, "applied", "accepted", new("Orders"), "1", "tag", At);
        var receipt = new ManagementMetadataResult(new("metadata", "orders", "key"), "found", decision, "committed", new("unknown", false));
        Check(value => (receipt with { ResultSource = value }).KnownResultSource, "prepared", "replayed", "found");
        Check(value => (receipt with { OriginalCompletion = value }).KnownOriginalCompletion, "committed", "notCommitted", "unknown");
        Check(value => (receipt with { Result = decision with { Decision = value } }).KnownBusinessDecision, "applied", "rejected");
        Assert.AreEqual(new ManagementKnownValue("unknown", false), (receipt with
        {
            Result = null
        }).KnownBusinessDecision);
        var refused = receipt with
        {
            Result = null,
            Rejection = new("denied", "Refused")
        };
        Assert.AreEqual(new ManagementKnownValue("rejected", true), refused.KnownBusinessDecision);
        Assert.AreEqual("unknown", refused.AttemptCompletion!.Outcome);
        Check(intent => new ManagementConfigurationAssignmentCommand(1, intent, Id, [], "approved").KnownIntent, "replace", "promote", "rollback");
    }

    [TestMethod]
    public void CalendarTriggerTaskAndEventStatesDoNotInheritEachOthersVocabulary()
    {
        var actor = new ManagementSchedulerActor("application", "issuer", "worker");
        var trigger = new ManagementSchedulerTrigger(App, Id, "1", "tag", new("Refresh", Job), "enabled", actor, At);
        var draft = new ManagementSchedulerTaskDraft("Refresh", new(App, Id), Job, new("constant", "orders"), [],
            new(App, "orders", "1", Id, "1"));
        var task = new ManagementSchedulerTask(App, Id, "1", "1", "tag", draft, "active", actor, At);
        Check(state => (trigger with { State = state }).KnownState, "disabled", "enabled", "retired", "pending");
        Check(state => (task with { State = state }).KnownState, "disabled", "pending", "active", "retired");
        Check(state => new ManagementSchedulerEventReceipt(App, Id, Id, state, At).KnownDisposition, "accepted", "replayed");
        foreach (string value in new[] { "fixedDelay", "daily", "weekly" })
        {
            Assert.IsTrue(new ManagementSchedulerCalendar(value, "skip").IsKnownForm);
            Assert.IsFalse(new ManagementSchedulerCalendar(value.ToUpperInvariant(), "skip").IsKnownForm);
        }

        Assert.IsFalse((trigger with
        {
            State = "active"
        }).KnownState.IsKnown);
        Assert.IsFalse((task with
        {
            State = "enabled"
        }).KnownState.IsKnown);
    }

    private const string App = "8f453545-300e-4e29-9dc1-9af7d82c12e1";
    private const string Id = "6361576c-2485-4d60-a478-027274ebbce6";
    private const string At = "2026-12-01T04:05:06.0000000Z";
    private static readonly ManagementCapabilityKey Job = new("owner", "job", "orders", "refresh", "1");

    // A compatible response preserves unfamiliar spellings verbatim. It cannot grant a known interpretation.
    private static void Check(Func<string, ManagementKnownValue> decode, params string[] vocabulary)
    {
        foreach (string value in vocabulary)
        {
            Assert.AreEqual(new ManagementKnownValue(value, true), decode(value));
            foreach (string future in new[] { value.ToUpperInvariant(), value + "V2", value[..^1] + "X", "x" + value[1..] })
            {
                Assert.AreEqual(new ManagementKnownValue(future, false), decode(future));
            }
        }
        Assert.AreEqual(new ManagementKnownValue("future", false), decode("future"));
    }

    [TestMethod]
    public void JobObservationStatesAreOpenOnReadAndClosedOnInventoryUpload()
    {
        string[] states = ["disabled", "standby", "acquiring", "running", "idle", "waiting", "draining", "lost", "released", "faulted"];
        Check(state => new ManagementJobObservation("queue", "scheduled", state).KnownState, states);
        static ManagementInventorySnapshot Snapshot(string mode, string state) =>
            new("1", At, [], [new("orders", "maintenance", "Order maintenance")],
                [new("orders", "refresh", "maintenance", "Refresh", [mode],
                    Observations: [new("queue", mode, state, "ok", LastOccurrenceUtc: At, NextOccurrenceUtc: At)])]);

        foreach (string state in states)
        {
            foreach (string mode in new[] { "continuous", "scheduled" })
            {
                var snapshot = Snapshot(mode, state);
                var decoded = ManagementWire.DecodeRequest<ManagementInventorySnapshot>(ManagementWire.EncodeRequest(snapshot));
                Assert.IsNotNull(decoded);
                Assert.AreEqual(new ManagementKnownValue(state, true), decoded.Jobs.Single().Observations!.Single().KnownState);
                Assert.Throws<ArgumentException>(() => ManagementWire.EncodeRequest(Snapshot(mode, state[..^1] + "X")));
                Assert.Throws<ArgumentException>(() => ManagementWire.EncodeRequest(Snapshot(mode, state.ToUpperInvariant())));
            }
        }
    }

    [TestMethod]
    public void SchedulerSeparatesOutcomeUncertaintyFromLifecycleAndAdministrativeDecisions()
    {
        var run = new ManagementSchedulerRun(App, Id, Id, "1", new(App, Id), Id, Job, "queue", "pending", At, "0");
        Check(state => (run with { State = state }).KnownState, "pending", "admitted", "running", "retryPending",
            "succeeded", "failed", "cancelled", "outcomeUnknown");

        var decision = new ManagementSchedulerDecision(1, "taskUpdated", "applied", "accepted", At, App, Id);
        Check(kind => (decision with { Kind = kind }).KnownKind, "triggerCreated", "triggerUpdated", "triggerStateChanged",
            "taskCreated", "taskUpdated", "taskActivated", "taskStateChanged", "manualRunAdmitted", "cancellationRequested");
        Check(value => (decision with { Decision = value }).KnownDecision, "applied", "rejected");
        Check(value => new ManagementCapabilityParticipation(Job, Id, "1", At, At, value).KnownAvailability,
            "available", "unavailable", "unknown");
    }

    [TestMethod]
    public void AdoptionFreshnessAndConvergenceHaveIndependentVocabularies()
    {
        var observation = new ManagementConfigurationAdoptionEntry(App, "prod", "orders", "1", "unknown", "unknown", "unknown");
        string[] freshness = ["fresh", "stale", "offline", "unknown", "noInstances"];
        Check(value => (observation with { RegistrationFreshness = value }).KnownRegistrationFreshness, freshness);
        Check(value => (observation with { AdoptionFreshness = value }).KnownAdoptionFreshness, freshness);
        Check(value => (observation with { Convergence = value }).KnownConvergence, "pending", "applied", "rejected",
            "pendingRestart", "faulted", "unknown", "noInstances");
    }

    [TestMethod]
    public void ProcessHealthHasNoAuthorityOverIdentityPresenceOrReportAcceptance()
    {
        var observation = new ManagementObservation("1", At, "starting", "healthy");
        var evidence = new ManagementInstanceEvidence("reported", "orders");
        var instance = new ManagementInstance(Id, App, "orders", evidence, At, "1", 1, At, "active", Observation: observation);
        var receipt = new ManagementReportReceipt(Id, "observation", "1", "1", "accepted", At);

        Check(value => (observation with { Lifecycle = value }).KnownLifecycle, "starting", "ready", "stopping", "stopped", "unknown");
        Check(value => (observation with { Health = value }).KnownHealth, "healthy", "degraded", "unhealthy", "unknown");
        Check(value => (instance with { Presence = value }).KnownPresence, "active", "stale", "closed");
        Check(value => (evidence with { Kind = value }).KnownKind, "notProvided", "reported", "verified");
        Check(value => (receipt with { Disposition = value }).KnownDisposition, "accepted", "replayed");
    }

    [TestMethod]
    public void BusinessDecisionsRequireKnownPublicationSemanticsOrAnExplicitRejection()
    {
        var operation = new ManagementOperationReference("publish", App, "operation");
        var decision = new ManagementConfigurationDecision(1, "sourcePublished", "applied", "accepted", At);
        var original = new ManagementConfigurationOperationResult(operation, "replayed", decision, "committed");
        Check(value => (decision with { Intent = value }).KnownIntent, "replace", "promote", "rollback");
        Check(value => (decision with { Kind = value }).KnownKind, "catalogApplied", "sourcePublished",
            "releaseCreated", "assignmentsReplaced", "configurationCreated");
        Check(value => (original with { Result = decision with { Decision = value } }).KnownBusinessDecision, "applied", "rejected");
        Assert.AreEqual(new ManagementKnownValue("unknown", false), decision.KnownIntent);

        var missing = original with
        {
            Result = null
        };
        var future = original with
        {
            Result = decision with
            {
                Kind = "newPublication"
            }
        };
        var rejected = missing with
        {
            Rejection = new("stale", "Publication no longer current")
        };
        Assert.AreEqual(new ManagementKnownValue("unknown", false), missing.KnownBusinessDecision);
        Assert.AreEqual(new ManagementKnownValue("applied", false), future.KnownBusinessDecision);
        Assert.AreEqual(new ManagementKnownValue("rejected", true), rejected.KnownBusinessDecision);
    }

    [TestMethod]
    public void OriginalCompletionNeverBorrowsTheReadAttemptOutcome()
    {
        var operation = new ManagementOperationReference("deploy", App, "operation");
        var attempt = new ManagementTransactionFacts("notCommitted", true);
        var deployment = new ManagementRuleDeploymentOperationResult(App, "prod", "rules", operation, "found", "committed", AttemptCompletion: attempt);
        var save = new ManagementRuleVersionSaveResult(App, "prod", "rules", operation, "found", "committed", AttemptCompletion: attempt);
        var reset = new ManagementRuleCounterResetOperationResult(App, "prod", "rules", operation, "found", "committed", AttemptCompletion: attempt);
        var scheduler = new ManagementSchedulerOperationResult(operation, "found", null, "committed", attempt);
        var publication = new ManagementConfigurationOperationResult(operation, "found", null, "committed", attempt);
        string[] sources = ["prepared", "replayed", "found"];
        string[] outcomes = ["committed", "notCommitted", "unknown"];
        Check(value => (attempt with { Outcome = value }).KnownOutcome, outcomes);
        Check(value => (deployment with { ResultSource = value }).KnownResultSource, sources);
        Check(value => (save with { ResultSource = value }).KnownResultSource, sources);
        Check(value => (reset with { ResultSource = value }).KnownResultSource, sources);
        Check(value => (scheduler with { ResultSource = value }).KnownResultSource, sources);
        Check(value => (publication with { ResultSource = value }).KnownResultSource, sources);
        Check(value => (publication with { OriginalCompletion = value }).KnownOriginalCompletion, outcomes);
        Check(value => (deployment with { OriginalCompletion = value }).KnownOriginalCompletion, outcomes);
        Check(value => (save with { OriginalCompletion = value }).KnownOriginalCompletion, outcomes);
        Check(value => (reset with { OriginalCompletion = value }).KnownOriginalCompletion, outcomes);
        Check(value => (scheduler with { OriginalCompletion = value }).KnownOriginalCompletion, outcomes);
    }
}
