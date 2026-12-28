using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CIS.Management;
using CIS.Management.Wire;
using CIS.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementSchedulerWireTests
{
    public static IEnumerable<object[]> IndependentCases()
    {
        using JsonDocument catalog = JsonDocument.Parse(File.ReadAllBytes(CatalogPath()));
        foreach (JsonElement row in catalog.RootElement.GetProperty("cases").EnumerateArray())
        {
            yield return [row.GetProperty("id").GetString()!, row.GetProperty("schema").GetString()!,
                row.GetProperty("direction").GetString()!, row.GetProperty("json").GetString()!, row.GetProperty("valid").GetBoolean()];
        }
    }

    [TestMethod]
    [DynamicData(nameof(IndependentCases))]
    public void IndependentlyAuthoredPortableCasesExerciseTheActualCodec(string id, string schema,
        string direction, string json, bool valid)
    {
        byte[] bytes = Bytes(json);
        object? value = (schema, direction) switch
        {
            ("CapabilityDefinition", "response") => Response<ManagementCapabilityDefinition>(bytes),
            ("CapabilityParticipation", "response") => Response<ManagementCapabilityParticipation>(bytes),
            ("CommandCapabilityDefinition", "request") => Request<ManagementCapabilityDefinition>(bytes),
            ("CommandJobExecutionSupport", "request") => Request<ManagementJobExecutionSupport>(bytes),
            ("CommandMessageContract", "request") => Request<MessageContract>(bytes),
            ("CommandMessageOperationReference", "request") => Request<MessageOperationReference>(bytes),
            ("CommandSchedulerCalendar", "request") => Request<ManagementSchedulerCalendar>(bytes),
            ("CommandSchedulerExecutionSettings", "request") => Request<ManagementSchedulerExecutionSettings>(bytes),
            ("CommandSchedulerInputMapping", "request") => Request<ManagementSchedulerInputMapping>(bytes),
            ("CommandSchedulerResourceMapping", "request") => Request<ManagementSchedulerResourceMapping>(bytes),
            ("CommandSchedulerTaskDraft", "request") => Request<ManagementSchedulerTaskDraft>(bytes),
            ("CommandWorkerBuildReference", "request") => Request<ManagementWorkerBuildReference>(bytes),
            ("JobExecutionSupport", "response") => Response<ManagementJobExecutionSupport>(bytes),
            ("MessageContract", "response") => Response<MessageContract>(bytes),
            ("MessageOperationReference", "response") => Response<MessageOperationReference>(bytes),
            ("OperationReference", "response") => Response<ManagementOperationReference>(bytes),
            ("OperationRejection", "response") => Response<ManagementOperationRejection>(bytes),
            ("SchedulerAttempt", "response") => Response<ManagementSchedulerAttempt>(bytes),
            ("SchedulerAttemptCommand", "request") => Request<ManagementSchedulerAttemptCommand>(bytes),
            ("CommandSchedulerCheckpointReference", "request") => Request<ManagementSchedulerCheckpointReference>(bytes),
            ("SchedulerEventSubmission", "request") => Request<ManagementSchedulerEventSubmission>(bytes),
            ("SchedulerOutcomeIntent", "request") => Request<ManagementSchedulerOutcomeIntent>(bytes),
            ("SchedulerAttemptAdmission", "response") => Response<ManagementSchedulerAttemptAdmission>(bytes),
            ("SchedulerAttemptReport", "request") => Request<ManagementSchedulerAttemptReport>(bytes),
            ("SchedulerCalendar", "response") => Response<ManagementSchedulerCalendar>(bytes),
            ("SchedulerCapturedSettings", "response") => Response<ManagementSchedulerCapturedSettings>(bytes),
            ("SchedulerEventCommand", "request") => Request<ManagementSchedulerEventCommand>(bytes),
            ("SchedulerEventReceipt", "response") => Response<ManagementSchedulerEventReceipt>(bytes),
            ("SchedulerHistoryQuery", "request") => Request<ManagementSchedulerHistoryQuery>(bytes),
            ("SchedulerOperationResult", "response") => Response<ManagementSchedulerOperationResult>(bytes),
            ("SchedulerRun", "response") => Response<ManagementSchedulerRun>(bytes),
            ("SchedulerRunCancellationCommand", "request") => ManagementSchedulerWire.DecodeStateCommand(bytes, ManagementSchedulerStateTarget.Run),
            ("SchedulerRunCapsule", "response") => Response<ManagementSchedulerRunCapsule>(bytes),
            ("SchedulerRunDetail", "response") => Response<ManagementSchedulerRunDetail>(bytes),
            ("SchedulerTaskCommand", "request") => Request<ManagementSchedulerTaskCommand>(bytes),
            ("SchedulerTaskPreview", "response") => Response<ManagementSchedulerTaskPreview>(bytes),
            ("SchedulerTask", "response") => Response<ManagementSchedulerTask>(bytes),
            ("SchedulerTaskSnapshot", "response") => Response<ManagementSchedulerTaskSnapshot>(bytes),
            ("SchedulerEffectProvenance", "response") => Response<ManagementSchedulerEffectProvenance>(bytes),
            ("SchedulerReconciliationCommand", "request") => Request<ManagementSchedulerReconciliationCommand>(bytes),
            ("SchedulerWaitingObservation", "request") => Request<ManagementSchedulerWaitingObservation>(bytes),
            ("SchedulerReconciliationResult", "response") => Response<ManagementSchedulerReconciliationResult>(bytes),
            ("SchedulerTaskPreviewCommand", "request") => Request<ManagementSchedulerTaskPreviewCommand>(bytes),
            ("SchedulerTaskStateCommand", "request") => ManagementSchedulerWire.DecodeStateCommand(bytes, ManagementSchedulerStateTarget.Task),
            ("SchedulerTriggerStateCommand", "request") => ManagementSchedulerWire.DecodeStateCommand(bytes, ManagementSchedulerStateTarget.Trigger),
            ("SchedulerTrigger", "response") => Response<ManagementSchedulerTrigger>(bytes),
            ("SchedulerTriggerPage", "response") => Response<ManagementPage<ManagementSchedulerTrigger>>(bytes),
            ("SchedulerTriggerProviderChoice", "response") => Response<ManagementSchedulerTriggerProviderChoice>(bytes),
            ("SchedulerTriggerProviderChoicePage", "response") => Response<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(bytes),
            ("TransactionFacts", "response") => Response<ManagementTransactionFacts>(bytes),
            ("WorkerBuildReference", "response") => Response<ManagementWorkerBuildReference>(bytes),
            _ => throw new AssertFailedException("Select an explicit declared codec branch for " + schema)
        };

        Assert.AreEqual(valid, value is not null, id);
    }

    [TestMethod]
    public void AvailableProviderPagesUseTheSameFiniteNestedDefinitionAndDetachedPageLimits()
    {
        byte[] bytes = Bytes(Case("scheduler-provider-choice-page-retains-cross-application-identity"));
        ManagementPage<ManagementSchedulerTriggerProviderChoice>? page = Response<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(bytes);
        Assert.IsNotNull(page);
        Assert.AreEqual("99999999-9999-9999-9999-999999999999", page.Items.Single().ApplicationId);
        Assert.AreEqual("triggerProvider", page.Items.Single().Definition.Key.Kind);
        Assert.Throws<NotSupportedException>(() => ((IList<ManagementSchedulerTriggerProviderChoice>)page.Items).Clear());

        Assert.IsNull(ManagementSchedulerWire.DecodeResponse<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(bytes,
            new(maximumBodyBytes: 100)));
        JsonObject oversized = Node("scheduler-provider-choice-page-retains-cross-application-identity");
        oversized["items"]!.AsArray().Add(oversized["items"]![0]!.DeepClone());
        Assert.IsNull(ManagementSchedulerWire.DecodeResponse<ManagementPage<ManagementSchedulerTriggerProviderChoice>>(
            Bytes(oversized.ToJsonString()), new(maximumPageSize: 1)));
    }

    [TestMethod]
    public void FramingRejectsDuplicateDecodedNamesMalformedUtf8TrailingTokensAndDepth()
    {
        foreach (byte[] bytes in new[]
        {
            Bytes("{\"name\":\"demo.input\",\"version\":1,\"vers\\u0069on\":2}"),
            Bytes("{\"name\":\"demo.input\",\"version\":1} {}"),
            Bytes("{\"name\":\"\\uD800\",\"version\":1}"),
            new byte[] { 0xef, 0xbb, 0xbf, (byte)'{', (byte)'}' },
            new byte[] { (byte)'{', (byte)'"', 0xff, (byte)'"', (byte)':', (byte)'1', (byte)'}' }
        })
        {
            Assert.IsNull(Request<MessageContract>(bytes));
        }
        string nested = new string('[', 17) + "0" + new string(']', 17);
        JsonObject command = Node("scheduler-event-command-retains-correlation-scalars");
        command["payloadJson"] = nested;
        Assert.IsNull(Request<ManagementSchedulerEventCommand>(Bytes(command.ToJsonString())));
    }

    [TestMethod]
    public void NestedCommandsAreClosedButFutureResponseValuesRemainExplicit()
    {
        JsonObject command = Node("scheduler-task-command-passive-exact-settings");
        command["definition"]!["job"]!["futureAuthority"] = true;
        Assert.IsNull(Request<ManagementSchedulerTaskCommand>(Bytes(command.ToJsonString())));

        ManagementCapabilityDefinition? definition = Response<ManagementCapabilityDefinition>(
            Bytes(Case("scheduler-capability-future-kind-is-inert-response-data")));
        Assert.IsNotNull(definition);
        Assert.IsFalse(definition.IsSupported);
        ManagementSchedulerRun? run = Response<ManagementSchedulerRun>(
            Bytes(Case("scheduler-unknown-response-state-never-defaults-success")));
        Assert.IsNotNull(run);
        Assert.IsFalse(run.KnownState.IsKnown);
        Assert.AreEqual("9007199254740993", Response<ManagementSchedulerRun>(
            Bytes(Case("scheduler-run-attempt-counter-is-lossless")))!.AttemptCount);

        JsonObject build = Node("scheduler-worker-build-actual-registration-fields");
        build["futureObservation"] = new JsonObject { ["supported"] = false };
        Assert.IsNotNull(Response<ManagementWorkerBuildReference>(Bytes(build.ToJsonString())));
        Assert.IsNull(Request<ManagementWorkerBuildReference>(Bytes(build.ToJsonString())));
    }

    [TestMethod]
    public void PayloadAndCompleteNestedCapsuleLimitsApplyToUtf8BytesIndependently()
    {
        JsonObject command = Node("scheduler-event-command-retains-correlation-scalars");
        command["payloadJson"] = "{\"value\":\"" + new string('é', 30) + "\"}";
        Assert.IsNull(ManagementSchedulerWire.DecodeRequest<ManagementSchedulerEventCommand>(Bytes(command.ToJsonString()),
            out ManagementWireFailure payloadFailure, new ManagementSchedulerWireLimits(maximumPayloadBytes: 64)));
        Assert.AreEqual(ManagementWireFailure.TooLarge, payloadFailure);

        JsonObject capsule = Node("scheduler-capsule-existing-command-and-original-business-key");
        Assert.IsNotNull(Response<ManagementSchedulerRunCapsule>(Bytes(capsule.ToJsonString())));
        Assert.IsNull(ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>(Bytes(capsule.ToJsonString()),
            out ManagementWireFailure capsuleFailure, new ManagementSchedulerWireLimits(maximumCapsuleBytes: 64)));
        Assert.AreEqual(ManagementWireFailure.TooLarge, capsuleFailure);

        JsonObject detail = Node("scheduler-run-detail-attempt-page-has-continuation");
        detail["capturedContentAccess"] = "allowed";
        detail["capsule"] = capsule;
        Assert.IsNull(ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString()),
            out ManagementWireFailure nestedFailure, new ManagementSchedulerWireLimits(maximumCapsuleBytes: 64)));
        Assert.AreEqual(ManagementWireFailure.TooLarge, nestedFailure);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ManagementSchedulerWireLimits(maximumBodyBytes: 1048577));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ManagementSchedulerWireLimits(maximumPayloadBytes: 65537));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ManagementSchedulerWireLimits(maximumJsonDepth: 17));
    }

    [TestMethod]
    public void CapsuleRetainsNativeCommandFramingAndExactOriginalBusinessOperation()
    {
        JsonObject capsule = Node("scheduler-capsule-existing-command-and-original-business-key");
        ManagementSchedulerRunCapsule? decoded = Response<ManagementSchedulerRunCapsule>(Bytes(capsule.ToJsonString()));
        Assert.IsNotNull(decoded);
        Assert.AreEqual(decoded.InputEnvelopeJson, Response<ManagementSchedulerRunCapsule>(
            ManagementSchedulerWire.EncodeResponse(decoded))!.InputEnvelopeJson);

        capsule["originalOperation"]!["key"] = "another-original-key";
        Assert.IsNull(Response<ManagementSchedulerRunCapsule>(Bytes(capsule.ToJsonString())));
        capsule = Node("scheduler-capsule-existing-command-and-original-business-key");
        capsule["inputEnvelopeJson"] = "{}";
        Assert.IsNull(Response<ManagementSchedulerRunCapsule>(Bytes(capsule.ToJsonString())));

        capsule = Node("scheduler-capsule-existing-command-and-original-business-key");
        capsule["jobSettings"]!["payloadJson"] = "{\"changed\":true}";
        Assert.IsNull(Response<ManagementSchedulerRunCapsule>(Bytes(capsule.ToJsonString())));

        JsonObject detail = Node("scheduler-run-detail-attempt-page-has-continuation");
        detail["capturedContentAccess"] = "allowed";
        detail["capsule"] = Node("scheduler-capsule-existing-command-and-original-business-key");
        Assert.IsNotNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
        detail["capsule"]!["resourceId"] = "another-resource";
        Assert.IsNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
    }

    [TestMethod]
    public void ProtectedContentCannotTravelUnderUnknownOrRedactedAccess()
    {
        JsonObject detail = Node("scheduler-run-detail-attempt-page-has-continuation");
        detail["capturedContentAccess"] = "futureAccess";
        Assert.IsNotNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
        detail["capsule"] = Node("scheduler-capsule-existing-command-and-original-business-key");
        Assert.IsNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));

        detail.Remove("capsule");
        detail["capturedContentAccess"] = "allowed";
        Assert.IsNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
    }

    [TestMethod]
    public void RoutePreviewAndStateChecksDoNotTurnCalendarDataIntoTaskAuthority()
    {
        var calendar = new ManagementSchedulerTaskPreview(true, [], [], true,
            ["2026-11-25T01:00:00.0000000Z"], "previewOnly");
        Assert.IsTrue(ManagementSchedulerWire.IsCalendarPreview(calendar, 1));
        Assert.IsFalse(ManagementSchedulerWire.IsTaskPreview(calendar));
        Assert.IsFalse(ManagementSchedulerWire.IsCalendarPreview(calendar, 0));
        ManagementSchedulerTaskDraft definition = Request<ManagementSchedulerTaskCommand>(
            Bytes(Case("scheduler-task-command-passive-exact-settings")))!.Definition;
        var task = new ManagementSchedulerTaskPreview(true, [], [], true, calendar.NextOccurrencesUtc, "previewOnly",
            new string('a', 64), TriggerETag: "\"trigger-v1\"", Preconditions: [definition.JobConfiguration], Definition: definition);
        Assert.IsTrue(ManagementSchedulerWire.IsTaskPreview(task));
        Assert.IsFalse(ManagementSchedulerWire.IsTaskPreview(task, existingTask: true));
        Assert.IsTrue(ManagementSchedulerWire.IsTaskPreview(task with
        {
            TaskETag = "\"task-v1\""
        }, existingTask: true));
        Assert.IsFalse(ManagementSchedulerWire.IsCalendarPreview(task));
        var missingSelection = new ManagementSchedulerTaskPreview(true, [], [], true, [], "previewOnly",
            new string('a', 64), TriggerETag: "\"trigger-v1\"", Preconditions: [], Definition: definition);
        Assert.IsFalse(ManagementSchedulerWire.IsTaskPreview(missingSelection));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(missingSelection));
        Assert.IsNotNull(Response<ManagementSchedulerTaskPreview>(ManagementSchedulerWire.EncodeResponse(calendar)));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(calendar with { DraftDigest = new string('a', 64) }));

        byte[] activate = ManagementSchedulerWire.EncodeRequest(new ManagementSchedulerStateCommand(1, "activate", "Activate the task."));
        Assert.IsNotNull(ManagementSchedulerWire.DecodeStateCommand(activate, ManagementSchedulerStateTarget.Task));
        Assert.IsNull(ManagementSchedulerWire.DecodeStateCommand(activate, ManagementSchedulerStateTarget.Trigger));
        Assert.IsNull(ManagementSchedulerWire.DecodeStateCommand(activate, ManagementSchedulerStateTarget.Run));
    }

    [TestMethod]
    public void DecodedPagesAreReadOnlyAndUnrelatedTypesAreProgrammingErrors()
    {
        var page = new JsonObject { ["items"] = new JsonArray(Node("scheduler-capability-logical-job-definition")) };
        ManagementPage<ManagementCapabilityDefinition>? decoded = Response<ManagementPage<ManagementCapabilityDefinition>>(Bytes(page.ToJsonString()));
        Assert.IsNotNull(decoded);
        Assert.IsTrue(((ICollection<ManagementCapabilityDefinition>)decoded.Items).IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => ManagementSchedulerWire.DecodeResponse<Uri>(Bytes("{}")));
        Assert.ThrowsExactly<NotSupportedException>(() => ManagementSchedulerWire.EncodeResponse(new Uri("https://example.test")));
        Assert.ThrowsExactly<NotSupportedException>(() => ManagementSchedulerWire.DecodeResponse<ManagementSchedulerStateCommand>(Bytes("{}")));
    }

    [TestMethod]
    public void FixedDelayUsesOnlyItsFiniteImmediateBoundaryAndRetryCannotBecomeATightLoop()
    {
        foreach (string ignoredPolicy in new[] { "skip", "runLatestOnce", "catchUpBounded" })
        {
            var calendar = new ManagementSchedulerCalendar("fixedDelay", ignoredPolicy, DelayMs: "5");
            Assert.IsNotNull(Request<ManagementSchedulerCalendar>(ManagementSchedulerWire.EncodeRequest(calendar)));
        }
        var immediate = new ManagementSchedulerCalendar("fixedDelay", "skip", DelayMs: "5", InitialDelayMs: "0", RunImmediately: true);
        Assert.IsNotNull(Request<ManagementSchedulerCalendar>(ManagementSchedulerWire.EncodeRequest(immediate)));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(immediate with { RunImmediately = false }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(immediate with { InitialDelayMs = "1" }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(immediate with { MaximumCatchUp = 1, CatchUpWindowMs = "5" }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(new ManagementSchedulerRetryPolicy(true, 3, "4999", "60000")));
        Assert.IsNotNull(Request<ManagementSchedulerRetryPolicy>(ManagementSchedulerWire.EncodeRequest(ManagementSchedulerRetryPolicy.Automatic())));
    }

    [TestMethod]
    public void DesiredTaskAttributionAndActiveSnapshotRemainIndependentAndLegacyAbsenceIsUnknown()
    {
        ManagementSchedulerTaskDraft desired = Request<ManagementSchedulerTaskCommand>(
            Bytes(Case("scheduler-task-command-passive-exact-settings")))!.Definition;
        var current = new ManagementSchedulerTask("11111111-1111-1111-1111-111111111111",
            "33333333-3333-3333-3333-333333333333", "9007199254740993", "2", "\"task-current\"", desired,
            "pending", new("human", "issuer", "new-editor"), "2026-11-26T01:00:00.0000000Z");
        Assert.IsNull(Response<ManagementSchedulerTask>(ManagementSchedulerWire.EncodeResponse(current))!.ActiveSnapshot);

        current = current with
        {
            ActiveSnapshot = new("2", desired with
            {
                Name = "Earlier active definition"
            },
                new("human", "issuer", "original-editor"), "2026-11-25T01:00:00.0000000Z")
        };
        ManagementSchedulerTask decoded = Response<ManagementSchedulerTask>(ManagementSchedulerWire.EncodeResponse(current))!;
        Assert.AreEqual("9007199254740993", decoded.DesiredRevision);
        Assert.AreEqual(desired.Name, decoded.Definition.Name);
        Assert.AreEqual("Earlier active definition", decoded.ActiveSnapshot!.Definition.Name);
        Assert.AreEqual("original-editor", decoded.ActiveSnapshot.ConfiguredBy.Subject);
        Assert.AreEqual("new-editor", decoded.ConfiguredBy.Subject);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(current with { ActiveRevision = "3" }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(current with { ActiveRevision = null }));
    }

    [TestMethod]
    public void InheritedPreviewBindingBelongsToItsSelectedJobAndCannotBecomeCalendarOrCatalogAuthority()
    {
        ManagementSchedulerTaskDraft definition = Request<ManagementSchedulerTaskCommand>(
            Bytes(Case("scheduler-task-command-passive-exact-settings")))!.Definition;
        var identity = new ManagementSchedulerExecutionIdentity(definition.Job.OwnerApplication, "Development", "issuer",
            "native-workload", "binding-v1", definition.ExecutionProfileId);
        var preview = new ManagementSchedulerTaskPreview(true, [], [], true, [], "pending", new string('a', 64),
            TriggerETag: "\"trigger-v1\"", Preconditions: [definition.JobConfiguration], Definition: definition)
        {
            InheritedExecutionIdentity = identity
        };
        Assert.AreEqual(identity, Response<ManagementSchedulerTaskPreview>(ManagementSchedulerWire.EncodeResponse(preview))!.InheritedExecutionIdentity);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(preview with
        {
            InheritedExecutionIdentity = identity with
            {
                Application = "AnotherApplication"
            }
        }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(preview with
        {
            InheritedExecutionIdentity = identity with
            {
                ProfileId = "another-profile"
            }
        }));
        var calendar = new ManagementSchedulerTaskPreview(true, [], [], true, [], "previewOnly")
        {
            InheritedExecutionIdentity = identity
        };
        Assert.IsFalse(ManagementSchedulerWire.IsCalendarPreview(calendar));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(calendar));
    }

    [TestMethod]
    public void AttemptReportsKeepBusinessOutcomeClockSkewAndCapturedInstanceSeparate()
    {
        JsonObject attempt = Node("scheduler-recovery-number-is-not-business-retry-ceiling");
        attempt["businessOutcome"] = "failed";
        attempt["observedAtUtc"] = "2026-11-26T01:00:00.0000000Z";
        attempt["receivedAtUtc"] = "2026-11-25T01:00:00.0000000Z";
        attempt["reportedInstanceId"] = new string('é', 1024);
        attempt["admissionKind"] = "execution";
        ManagementSchedulerAttempt decoded = Response<ManagementSchedulerAttempt>(Bytes(attempt.ToJsonString()))!;
        Assert.IsNotNull(decoded);
        Assert.AreEqual("failed", decoded.BusinessOutcome);
        Assert.AreEqual("committed", decoded.BusinessCompletion);
        Assert.IsFalse(decoded.CleanupSucceeded);
        Assert.IsNull(decoded.DurationMs, "Independent UTC observations do not manufacture a monotonic duration.");
        Assert.AreEqual("9007199254740993", decoded.Number, "Legacy response counters are not narrowed to the new admission profile.");
        attempt["reportedInstanceId"] = new string('é', 1025);
        Assert.IsNull(Response<ManagementSchedulerAttempt>(Bytes(attempt.ToJsonString())));
        attempt["reportedInstanceId"] = "instance";
        attempt["receivedAtUtc"] = "2026-11-25T01:00:00Z";
        Assert.IsNull(Response<ManagementSchedulerAttempt>(Bytes(attempt.ToJsonString())));
    }

    [TestMethod]
    public void OriginalEffectProvenanceNeverSubstitutesTheLatestRecoveryOrDisclosesRedactedDetails()
    {
        JsonObject detail = Node("scheduler-run-detail-attempt-page-has-continuation");
        JsonNode attempt = detail["attempts"]![0]!;
        var provenance = new JsonObject
        {
            ["state"] = "established",
            ["attemptId"] = attempt["attemptId"]!.DeepClone(),
            ["build"] = attempt["build"]!.DeepClone(),
            ["executor"] = attempt["executor"]!.DeepClone()
        };
        detail["originalEffectProvenance"] = provenance;
        Assert.IsNotNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
        attempt["admissionKind"] = "terminalReconciliation";
        Assert.IsNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
        attempt.AsObject().Remove("admissionKind");
        provenance["build"]!["buildId"] = "another-build";
        Assert.IsNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
        provenance["attemptId"] = "99999999-9999-9999-9999-999999999999";
        Assert.IsNotNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())), "The original may be on another attempt page.");
        foreach (string state in new[] { "unknown", "redacted", "unavailable", "futureState" })
        {
            provenance["state"] = state;
            detail["originalEffectProvenance"] = provenance.DeepClone();
            Assert.IsNull(Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString())));
            detail["originalEffectProvenance"] = new JsonObject { ["state"] = state };
            Assert.AreEqual(state, Response<ManagementSchedulerRunDetail>(Bytes(detail.ToJsonString()))!.OriginalEffectProvenance!.State);
        }
    }

    [TestMethod]
    public void TerminalReconciliationHasASeparateClosedCommittedEvidenceShapeAndNoCallbackAdmission()
    {
        ManagementSchedulerRunCapsule capsule = Response<ManagementSchedulerRunCapsule>(
            Bytes(Case("scheduler-capsule-existing-command-and-original-business-key")))!;
        var command = new ManagementSchedulerReconciliationCommand(1, "99999999-9999-9999-9999-999999999999",
            "77777777-7777-7777-7777-777777777777", capsule.ExecutionContract, new("3.0", "resolver-build", "resolver"),
            capsule.OriginalOperation, "66666666-6666-6666-6666-666666666666", new("customer.original-result", 1),
            "2026-11-26T01:00:00.0000000Z", "failed", "{\"reason\":\"business rejection\"}");
        Assert.IsNull(capsule.OriginalResultContract, "Legacy capsules do not invent result recovery compatibility.");
        capsule = capsule with
        {
            OriginalResultContract = command.ResultContract
        };
        Assert.AreEqual(command.ResultContract, Response<ManagementSchedulerRunCapsule>(
            ManagementSchedulerWire.EncodeResponse(capsule))!.OriginalResultContract);
        Assert.IsNotNull(Request<ManagementSchedulerReconciliationCommand>(ManagementSchedulerWire.EncodeRequest(command)));
        JsonObject request = JsonNode.Parse(ManagementSchedulerWire.EncodeRequest(command))!.AsObject();
        request["ownershipGeneration"] = "1";
        Assert.IsNull(Request<ManagementSchedulerReconciliationCommand>(Bytes(request.ToJsonString())));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(command with { AttemptId = command.OriginalAttemptId }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(command with { BusinessOutcome = "unknown" }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(command with { SummaryJson = "[]" }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(command with { SummaryJson = "{\"value\":\"" + new string('é', 8192) + "\"}" }));

        ManagementSchedulerAttempt attempt = Response<ManagementSchedulerAttempt>(Bytes(Case("scheduler-recovery-number-is-not-business-retry-ceiling")))!;
        attempt = attempt with
        {
            AttemptId = command.AttemptId,
            Number = "65",
            Build = command.Build,
            BusinessOutcome = "failed",
            AdmissionKind = "terminalReconciliation"
        };
        var result = new ManagementSchedulerReconciliationResult(capsule.RunId, "settled", attempt);
        Assert.IsNotNull(Response<ManagementSchedulerReconciliationResult>(ManagementSchedulerWire.EncodeResponse(result)));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(result with { Disposition = "unchanged" }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(result with { Attempt = attempt with { State = "running" } }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(result with { Attempt = attempt with { BusinessCompletion = "unknown" } }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(result with { Attempt = attempt with { BusinessOutcome = "unknown" } }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(result with { Attempt = attempt with { SettledAtUtc = null } }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(result with { Attempt = attempt with { EnteredAtUtc = command.ObservedAtUtc } }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(result with { Attempt = attempt with { AcquisitionId = command.AttemptId } }));
        Assert.IsNotNull(Response<ManagementSchedulerReconciliationResult>(ManagementSchedulerWire.EncodeResponse(new ManagementSchedulerReconciliationResult(capsule.RunId, "unchanged"))));
        foreach (string disposition in new[] { "admitted", "replayed" })
        {
            foreach (string unsupportedKind in new[] { "terminalReconciliation", "futureAdmission" })
            {
                var admission = new ManagementSchedulerAttemptAdmission(disposition, Attempt: attempt with
                {
                    AdmissionKind = unsupportedKind
                });
                Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(admission));
            }
            Assert.IsNotNull(Response<ManagementSchedulerAttemptAdmission>(ManagementSchedulerWire.EncodeResponse(
                new ManagementSchedulerAttemptAdmission(disposition, Attempt: attempt with
                {
                    AdmissionKind = null
                }))));
        }
    }

    [TestMethod]
    public void SchedulerActionsAreDetachedAdvisoryDataAndLegacyOmissionPreservesTheContract()
    {
        ManagementSchedulerTrigger trigger = Response<ManagementSchedulerTrigger>(Bytes(Case("scheduler-trigger-legacy-actions-omitted")))!;
        ManagementSchedulerTask task = Response<ManagementSchedulerTask>(Bytes(Case("scheduler-task-distinguishes-desired-and-active")))!;
        ManagementSchedulerRun run = Response<ManagementSchedulerRun>(Bytes(Case("scheduler-run-attempt-counter-is-lossless")))!;
        var source = new List<ManagementAdministrativeAction>
        {
            new("updateSchedulerTrigger", true, false, "management.scheduler.authorization_denied")
        };
        ManagementSchedulerTrigger withTriggerActions = trigger with
        {
            Actions = source
        };
        ManagementSchedulerTask withTaskActions = task with
        {
            Actions = source
        };
        ManagementSchedulerRun withRunActions = run with
        {
            Actions = source
        };
        source.Clear();

        Assert.HasCount(1, withTriggerActions.Actions!);
        Assert.HasCount(1, withTaskActions.Actions!);
        Assert.HasCount(1, withRunActions.Actions!);
        Assert.IsTrue(((ICollection<ManagementAdministrativeAction>)withTriggerActions.Actions!).IsReadOnly);
        Assert.IsTrue(((ICollection<ManagementAdministrativeAction>)withTaskActions.Actions!).IsReadOnly);
        Assert.IsTrue(((ICollection<ManagementAdministrativeAction>)withRunActions.Actions!).IsReadOnly);
        Assert.IsFalse(Response<ManagementSchedulerTrigger>(ManagementSchedulerWire.EncodeResponse(withTriggerActions))!.Actions![0].Allowed);
        Assert.IsFalse(Response<ManagementSchedulerTask>(ManagementSchedulerWire.EncodeResponse(withTaskActions))!.Actions![0].Allowed);
        Assert.IsFalse(Response<ManagementSchedulerRun>(ManagementSchedulerWire.EncodeResponse(withRunActions))!.Actions![0].Allowed);
        Assert.IsFalse(JsonNode.Parse(ManagementSchedulerWire.EncodeResponse(trigger))!.AsObject().ContainsKey("actions"));
        Assert.IsFalse(JsonNode.Parse(ManagementSchedulerWire.EncodeResponse(task))!.AsObject().ContainsKey("actions"));
        Assert.IsFalse(JsonNode.Parse(ManagementSchedulerWire.EncodeResponse(run))!.AsObject().ContainsKey("actions"));
        Assert.ThrowsExactly<ArgumentException>(() =>
        {
            _ = trigger with
            {
                Actions = Enumerable.Range(0, 33).Select(index => new ManagementAdministrativeAction("operation" + index, false, false)).ToArray()
            };
        });
    }

    [TestMethod]
    public void AttemptProgressRetainsLosslessCompletedAndAnHonestlyUnknownTotalWithoutChangingLegacyOmission()
    {
        ManagementSchedulerAttempt legacy = Response<ManagementSchedulerAttempt>(Bytes(Case("scheduler-recovery-number-is-not-business-retry-ceiling")))!;
        Assert.IsFalse(JsonNode.Parse(ManagementSchedulerWire.EncodeResponse(legacy))!.AsObject().ContainsKey("progress"));
        var progress = new ManagementSchedulerProgress("9007199254740993", null, "Committed batch");
        ManagementSchedulerAttempt observed = legacy with
        {
            Progress = progress
        };
        ManagementSchedulerAttempt decoded = Response<ManagementSchedulerAttempt>(ManagementSchedulerWire.EncodeResponse(observed))!;
        Assert.AreEqual(progress, decoded.Progress);
        Assert.IsNull(decoded.Progress!.Total);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(observed with
        {
            Progress = new("2", "1")
        }));
    }

    [TestMethod]
    public void CallbackEntryFactPreservesLegacyOmissionAndNeverInventsAnEntryTimestamp()
    {
        ManagementSchedulerAttempt legacy = Response<ManagementSchedulerAttempt>(Bytes(Case("scheduler-recovery-number-is-not-business-retry-ceiling")))!;
        Assert.IsFalse(JsonNode.Parse(ManagementSchedulerWire.EncodeResponse(legacy))!.AsObject().ContainsKey("callbackEntered"));
        var settlement = new ManagementSchedulerAttemptReport(1, "4", "2026-11-28T12:00:00.0000000Z", "settled",
            "failed", "unknown", true, true);
        Assert.IsFalse(JsonNode.Parse(ManagementSchedulerWire.EncodeRequest(settlement))!.AsObject().ContainsKey("callbackEntered"));
        ManagementSchedulerAttemptReport actual = Request<ManagementSchedulerAttemptReport>(ManagementSchedulerWire.EncodeRequest(settlement with
        {
            CallbackEntered = true
        }))!;
        Assert.IsTrue(actual.CallbackEntered);
        ManagementSchedulerAttempt observed = Response<ManagementSchedulerAttempt>(ManagementSchedulerWire.EncodeResponse(legacy with
        {
            State = "settled",
            EnteredAtUtc = null,
            CallbackEntered = true
        }))!;
        Assert.IsTrue(observed.CallbackEntered);
        Assert.IsNull(observed.EnteredAtUtc, "A true settled observation supplies no invented invocation timestamp.");
        ManagementSchedulerAttemptReport noEntry = settlement with
        {
            BusinessCompletion = "notCommitted",
            CallbackEntered = false
        };
        Assert.IsFalse(Request<ManagementSchedulerAttemptReport>(ManagementSchedulerWire.EncodeRequest(noEntry))!.CallbackEntered);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(noEntry with
        {
            BusinessCompletion = "committed"
        }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(noEntry with
        {
            Phase = "entered"
        }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeResponse(observed with
        {
            CallbackEntered = false
        }));
    }

    private static T? Request<T>(byte[] bytes) where T : class => ManagementSchedulerWire.DecodeRequest<T>(bytes);
    private static T? Response<T>(byte[] bytes) where T : class => ManagementSchedulerWire.DecodeResponse<T>(bytes);
    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    private static JsonObject Node(string id) => JsonNode.Parse(Case(id))!.AsObject();

    private static string Case(string id)
    {
        using JsonDocument catalog = JsonDocument.Parse(File.ReadAllBytes(CatalogPath()));
        return catalog.RootElement.GetProperty("cases").EnumerateArray().Single(row => row.GetProperty("id").GetString() == id)
            .GetProperty("json").GetString()!;
    }

    private static string CatalogPath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "conformance", "management", "v1", "scheduler-cases.json");
            if (File.Exists(path))
            {
                return path;
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException("The independently authored scheduler wire cases are required.");
    }
}
