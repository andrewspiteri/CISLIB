using System.Text.Json;
using System.Text;
using CIS.Management;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Jobs;
using CIS.Tests.UnitTests.Operations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementSchedulerContractTests
{
    [TestMethod]
    public void FrameworkSnapshotPreservesSubMillisecondValuesWithoutConsultingLaterDefaults()
    {
        var original = new JobExecutionSettings(JobExecutionMode.Scheduled, TimeSpan.FromTicks(7),
            TimeSpan.FromTicks(19), TimeSpan.FromTicks(29), TimeSpan.FromTicks(31));
        ManagementSchedulerExecutionSettings captured = ManagementSchedulerExecutionSettings.FromRuntime(original);
        JobExecutionSettings detached = captured.ToRuntime();
        Assert.AreEqual(original.IdleDelay, detached.IdleDelay);
        Assert.AreEqual(original.Timeout, detached.Timeout);
        Assert.AreEqual(original.MaximumDrain, detached.MaximumDrain);
        Assert.AreEqual(original.AcquisitionRetryDelay, detached.AcquisitionRetryDelay);
        Assert.AreEqual(JobScheduledActivation.ExternalOccurrences, detached.ScheduledActivation);
        Assert.IsNull(detached.Schedule, "The trigger owns recurrence; a source capsule cannot invent another evaluator.");
        Assert.Throws<ArgumentException>(() => (captured with { IdleDelayTicks = "07" }).ToRuntime());
    }

    [TestMethod]
    public void RetainedTaskAndWholePreviewDoNotFollowLaterCallerCollectionEdits()
    {
        var mappings = new List<ManagementSchedulerInputMapping>
        {
            new("/partition", "constant", ConstantJson: "\"Europe\"")
        };
        var settings = Selection();
        var draft = new ManagementSchedulerTaskDraft("Daily check", new(App, Trigger),
            new("Demo.CountryData", "job", "countries", "customer.dormancy", "1"),
            new("constant", "Europe"), mappings, settings);
        var issues = new List<ManagementSchedulerValidationIssue> { new("/input", "unsupported", "Unsupported input") };
        var affected = new List<ManagementSchedulerAffectedTask> { new(App, TaskId, "Daily check", "1") };
        var preconditions = new List<ManagementSchedulerSettingsSelection> { settings };
        var preview = new ManagementSchedulerTaskPreview(false, issues, affected, true, [], "pending",
            Preconditions: preconditions, Definition: draft);

        mappings.Clear();
        issues.Clear();
        affected.Clear();
        preconditions.Clear();

        Assert.HasCount(1, draft.InputMappings);
        Assert.HasCount(1, preview.Issues);
        Assert.HasCount(1, preview.AffectedTasks);
        Assert.HasCount(1, preview.Preconditions!);
        Assert.Throws<NotSupportedException>(() => ((IList<ManagementSchedulerInputMapping>)draft.InputMappings).Clear());
    }

    [TestMethod]
    public void TaskCannotRetainAnOversizedMappingAndPreviewCannotRetainAnOversizedImpact()
    {
        var mapping = new ManagementSchedulerInputMapping("/partition", "constant", ConstantJson: "null");
        Assert.Throws<ArgumentException>(() => new ManagementSchedulerTaskDraft("Daily check", new(App, Trigger),
            new("Demo.CountryData", "job", "countries", "customer.dormancy", "1"),
            new("constant", "Europe"), Enumerable.Repeat(mapping, 65).ToArray(), Selection()));
        Assert.Throws<ArgumentException>(() => new ManagementSchedulerTaskPreview(true, [],
            Enumerable.Repeat(new ManagementSchedulerAffectedTask(App, TaskId, "Daily check", "1"), 4097).ToArray(),
            true, [], "pending"));
    }

    [TestMethod]
    public void RuntimeCompatibilityCopiesExactContractsAndDoesNotInferNewerVersions()
    {
        var old = new MessageContract("customer.execution", 2);
        var current = new MessageContract("customer.execution", 3);
        var starts = new List<MessageContract> { current };
        var recoveries = new List<MessageContract> { old };
        var support = new ManagementJobExecutionSupport(current, starts, recoveries, operationName: "customer.dormancy");
        starts.Add(old);
        recoveries.Clear();

        Assert.IsFalse(support.SupportedStarts.Contains(old));
        Assert.IsTrue(support.SupportedRecoveries.Contains(old));
        Assert.IsFalse(support.SupportedRecoveries.Contains(current));
        Assert.Throws<ArgumentException>(() => new ManagementJobExecutionSupport(current, [old], []));
        Assert.Throws<ArgumentException>(() => new ManagementWorkerBuildReference("1.0", "build\nforged", "handler"));
    }

    [TestMethod]
    public void OriginalResultMetadataComesFromTheRegisteredOperationWithoutExecutingItsParticipants()
    {
        using var operation = new OperationRuntimeFixture();
        var contract = new MessageContract("scheduler.execution", 1);
        var execution = new JobExecutionContract(contract, [contract], [contract], operationName: "Debit");
        operation.Codec.CurrentContract = new("later-result", 2);
        operation.Codec.ReadableContracts = [operation.Codec.CurrentContract];

        ManagementJobExecutionSupport support = ManagementJobExecutionSupport.FromJobExecutionContract(execution, operation.Definition);
        Assert.AreEqual(new MessageContract("debit-result", 1), support.OriginalResultContract);
        Assert.AreEqual("Debit", support.OperationName);
        var definition = new ManagementCapabilityDefinition(new("Owner", "job", "scope", "job", "1"),
            "Job", ["inspect"], executionSupport: support);
        Assert.AreEqual(support.OriginalResultContract, definition.ExecutionSupport!.OriginalResultContract);
        Assert.AreEqual(support.OriginalResultContract, ManagementSchedulerWire.DecodeResponse<ManagementJobExecutionSupport>(
            ManagementSchedulerWire.EncodeResponse(definition.ExecutionSupport))!.OriginalResultContract);
        Assert.AreEqual(0, operation.Normalizer.Calls);
        Assert.AreEqual(0, operation.Codec.Encodes);
        Assert.AreEqual(0, operation.Resolver.Calls);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementJobExecutionSupport.FromJobExecutionContract(
            new(contract, [contract], [], operationName: "Other"), operation.Definition));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementJobExecutionSupport.FromJobExecutionContract(
            new(contract, [contract], []), operation.Definition));
    }

    [TestMethod]
    public void LegacyExecutionSupportRetainsItsBinaryConstructorAndExactWireBytes()
    {
        Assert.IsNotNull(typeof(ManagementJobExecutionSupport).GetConstructor(
        [
            typeof(MessageContract), typeof(IReadOnlyList<MessageContract>), typeof(IReadOnlyList<MessageContract>),
            typeof(MessageContract), typeof(string)
        ]));
        var contract = new MessageContract("scheduler.execution", 1);
        var legacy = new ManagementJobExecutionSupport(contract, [contract], [], operationName: "Debit");
        byte[] expected = Encoding.UTF8.GetBytes("""{"currentContract":{"name":"scheduler.execution","version":1},"supportedStarts":[{"name":"scheduler.execution","version":1}],"supportedRecoveries":[],"operationName":"Debit"}""");
        CollectionAssert.AreEqual(expected, ManagementSchedulerWire.EncodeRequest(legacy));
        CollectionAssert.AreEqual(expected, ManagementSchedulerWire.EncodeRequest(legacy with
        {
            OriginalResultContract = null
        }));
        Assert.IsNull(ManagementSchedulerWire.DecodeRequest<ManagementJobExecutionSupport>(expected)!.OriginalResultContract);
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementCapabilityDefinition(
            new("Owner", "job", "scope", "job", "1"), "Job", ["inspect"],
            executionSupport: new(contract, [contract], [])
            {
                OriginalResultContract = new("business-result", 1)
            }));
    }

    [TestMethod]
    public void JsonConstructionRetainsFrozenMappingsAndFutureStatesAreNotKnownSuccess()
    {
        var original = new ManagementSchedulerTaskDraft("Daily check", new(App, Trigger),
            new("Demo.CountryData", "job", "countries", "customer.dormancy", "1"),
            new("constant", "Europe"), [new("/partition", "constant", ConstantJson: "false")], Selection());
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ManagementSchedulerTaskDraft? roundTrip = JsonSerializer.Deserialize<ManagementSchedulerTaskDraft>(
            JsonSerializer.Serialize(original, options), options);
        Assert.IsNotNull(roundTrip);
        Assert.AreEqual("false", roundTrip.InputMappings[0].ConstantJson);
        var task = new ManagementSchedulerTask(App, TaskId, "1", null, "\"one\"", roundTrip,
            "future-success", new("human", "issuer", "operator"), "2026-11-26T00:00:00.0000000Z");
        Assert.IsFalse(task.KnownState.IsKnown);
    }

    private const string App = "11111111-1111-1111-1111-111111111111";
    private const string Trigger = "22222222-2222-2222-2222-222222222222";
    private const string TaskId = "33333333-3333-3333-3333-333333333333";

    private static ManagementSchedulerSettingsSelection Selection()
        => new(App, "customer.settings", "1", "44444444-4444-4444-4444-444444444444", "1");
}

