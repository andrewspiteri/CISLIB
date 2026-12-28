using System.Text;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Messaging;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("ManagementService")]
public sealed class ManagementSchedulerAdmissionMappingTests
{
    private const string SourceApplication = "10000000-0000-4000-8000-000000000001";
    private const string TargetApplication = "10000000-0000-4000-8000-000000000002";
    private const string Trigger = "10000000-0000-4000-8000-000000000003";
    private const string Event = "10000000-0000-4000-8000-000000000004";
    private const string Release = "10000000-0000-4000-8000-000000000005";
    private static readonly MessageContract EventContract = new("mapping.event", 1);
    private static readonly ManagementCapabilityKey JobKey = new("target-app", "job", "maintenance", "mapping-job", "1");

    [TestMethod]
    public void CompleteRuntimeInputHonors64KiBBoundaryAndCountsDuplicatedFieldValues()
    {
        ManagementCapabilityDefinition provider = Provider(new("object", false, [new("X", true, new("string", false))]));
        ManagementCapabilityDefinition job = Job(new("object", false, [new("LongName", true, new("string", false))]));
        ManagementSchedulerTaskDraft draft = Draft([new("/LongName", "field", SourcePath: "/X")]);
        int length = ManagementSchedulerLimits.MaximumPayloadBytes - Encoding.UTF8.GetByteCount("{\"LongName\":\"\"}");
        ManagementSchedulerEventCommand exact = Source(JsonSerializer.Serialize(new
        {
            X = new string('a', length)
        }));
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.TryMap(draft, job, provider, exact, out SchedulerMappedInvocation? mapped, out string? code), code);
        Assert.IsNotNull(mapped);
        Assert.AreEqual(ManagementSchedulerLimits.MaximumPayloadBytes, Encoding.UTF8.GetByteCount(mapped.InputJson));
        Refused(draft, job, provider, Source(JsonSerializer.Serialize(new
        {
            X = new string('a', length + 1)
        })),
            "management.scheduler.input_too_large");

        ManagementCapabilityDefinition duplicated = Job(new("object", false,
            [new("A", true, new("string", false)), new("B", true, new("string", false))]));
        Refused(Draft([new("/A", "field", SourcePath: "/X"), new("/B", "field", SourcePath: "/X")]), duplicated, provider,
            Source(JsonSerializer.Serialize(new
            {
                X = new string('b', 40 * 1024)
            })), "management.scheduler.input_too_large");
    }

    [TestMethod]
    public void WholeNestedMappingPreservesExactResourceJsonPointersAndLosslessNumbers()
    {
        var customer = new ManagementConfigurationShape("object", false,
            [new("Id", true, new("string", false)), new("Count", true, new("number", false)),
                new("Ratio", true, new("number", false)), new("Flags", true, new("array", false, Element: new("boolean", false)))]);
        ManagementCapabilityDefinition provider = Provider(new("object", false, [new("Customer", true, customer)]));
        ManagementCapabilityDefinition job = Job(new("object", false, [new("Payload/With~Name", true, customer)]));
        ManagementSchedulerTaskDraft draft = Draft([new("/Payload~1With~0Name", "field", SourcePath: "/Customer")],
            new("field", EventPath: "/Customer/Id"));
        ManagementSchedulerEventCommand source = Source("{\"Customer\":{\"Id\":\"customer/alpha\",\"Count\":9007199254740993,\"Ratio\":1.2300,\"Flags\":[true,false]}}");
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.TryMap(draft, job, provider, source, out SchedulerMappedInvocation? mapped, out string? code), code);
        Assert.IsNotNull(mapped);
        Assert.AreEqual("customer/alpha", mapped.ResourceId);
        using JsonDocument input = JsonDocument.Parse(mapped.InputJson);
        JsonElement value = input.RootElement.GetProperty("Payload/With~Name");
        Assert.AreEqual("9007199254740993", value.GetProperty("Count").GetRawText());
        Assert.AreEqual("1.2300", value.GetProperty("Ratio").GetRawText());
        Assert.AreEqual("[true,false]", value.GetProperty("Flags").GetRawText());
    }

    [TestMethod]
    public void RequiredNestedSiblingsNeedCompleteValuesAndOverlappingTargetsRefuse()
    {
        var person = new ManagementConfigurationShape("object", false,
            [new("Name", true, new("string", false)), new("Age", true, new("number", false))]);
        ManagementCapabilityDefinition job = Job(new("object", false, [new("Person", true, person)]));
        ManagementCapabilityDefinition provider = Provider(new("object", false, []));
        Refused(Draft([new("/Person/Name", "constant", ConstantJson: "\"Ada\"")]), job, provider, Source("{}"),
            "management.scheduler.input_invalid");
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.TryMap(Draft(
            [new("/Person/Name", "constant", ConstantJson: "\"Ada\""), new("/Person/Age", "constant", ConstantJson: "42")]),
            job, provider, Source("{}"), out _, out string? code), code);
        Refused(Draft([new("/Person", "constant", ConstantJson: "{\"Name\":\"Ada\",\"Age\":42}"),
            new("/Person/Name", "constant", ConstantJson: "\"Grace\"")]), job, provider, Source("{}"),
            "management.scheduler.mapper_unsupported");
    }

    [TestMethod]
    public void WrongInputMembersAndNonStringOrEmptyResourcesProduceNoInvocation()
    {
        ManagementCapabilityDefinition job = Job(new("object", false, [new("Count", true, new("number", false))]));
        ManagementCapabilityDefinition empty = Provider(new("object", false, []));
        Refused(Draft([new("/Count", "constant", ConstantJson: "\"wrong\"")]), job, empty, Source("{}"),
            "management.scheduler.input_invalid");
        Refused(Draft([new("/Missing", "constant", ConstantJson: "42")]), job, empty, Source("{}"),
            "management.scheduler.mapper_unsupported");

        ManagementCapabilityDefinition objects = Provider(new("object", false,
            [new("Resource", true, new("object", false, [new("Id", true, new("string", false))]))]));
        ManagementSchedulerTaskDraft field = Draft([new("/Count", "constant", ConstantJson: "42")], new("field", EventPath: "/Resource"));
        Refused(field, job, objects, Source("{\"Resource\":{\"Id\":\"customer\"}}"), "management.scheduler.resource_invalid");
        ManagementCapabilityDefinition strings = Provider(new("object", false, [new("Resource", true, new("string", false))]));
        Refused(field, job, strings, Source("{\"Resource\":\" \"}"), "management.scheduler.resource_invalid");
    }

    [TestMethod]
    public void CalendarLocalDateUsesItsDeclaredIanaZoneAcrossTheUtcDateBoundary()
    {
        ManagementCapabilityDefinition provider = Provider(new("object", false, [new("Instant", true, new("string", false))]));
        ManagementCapabilityDefinition job = Job(new("object", false, [new("Date", true, new("string", false))]));
        ManagementSchedulerEventCommand source = Source("{\"Instant\":\"2026-01-31T23:30:00.0000000Z\"}");
        ManagementSchedulerInputMapping malta = DateMapping("{\"timeZoneId\":\"Europe/Malta\"}");
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.IsCalendarLocalDateMapping(malta, new("string", false), new("string", false)));
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.TryMap(Draft([malta]), job, provider, source,
            out SchedulerMappedInvocation? mapped, out string? code), code);
        Assert.IsNotNull(mapped);
        using JsonDocument local = JsonDocument.Parse(mapped.InputJson);
        Assert.AreEqual("2026-02-01", local.RootElement.GetProperty("Date").GetString());
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.TryMap(Draft([DateMapping("{\"timeZoneId\":\"Etc/UTC\"}")]),
            job, provider, source, out SchedulerMappedInvocation? utc, out code), code);
        Assert.IsNotNull(utc);
        using JsonDocument original = JsonDocument.Parse(utc.InputJson);
        Assert.AreEqual("2026-01-31", original.RootElement.GetProperty("Date").GetString());
        Refused(Draft([malta]), job, provider, Source("{\"Instant\":\"not-an-instant\"}"), "management.scheduler.input_invalid");
    }

    [TestMethod]
    public void UnknownTransformationVersionsAndNonClosedTimezoneParametersRefuse()
    {
        ManagementCapabilityDefinition provider = Provider(new("object", false, [new("Instant", true, new("string", false))]));
        ManagementCapabilityDefinition job = Job(new("object", false, [new("Date", true, new("string", false))]));
        ManagementSchedulerEventCommand source = Source("{\"Instant\":\"2026-01-31T23:30:00.0000000Z\"}");
        Refused(Draft([DateMapping("{\"timeZoneId\":\"Europe/Malta\"}") with { Transformation = new("cis.scheduler.calendar-local-date", 2) }]),
            job, provider, source, "management.scheduler.mapper_unsupported");
        Refused(Draft([DateMapping("{\"timeZoneId\":\"Europe/Malta\",\"ignored\":true}")]), job, provider, source,
            "management.scheduler.mapper_unsupported");
        Refused(Draft([DateMapping("{\"timeZoneId\":\"Missing/Zone\"}")]), job, provider, source,
            "management.scheduler.mapper_unsupported");
        Refused(Draft([DateMapping("{\"timeZoneId\":\"Europe/Malta\",\"timeZoneId\":\"Etc/UTC\"}")]), job, provider, source,
            "management.scheduler.input_invalid");
    }

    [TestMethod]
    public void ManualConstantsDoNotInventProviderPayloadAndAbsentFieldMappingsRefuse()
    {
        ManagementCapabilityDefinition provider = Provider(new("object", false,
            [new("RequiredFromProvider", true, new("string", false))]));
        ManagementCapabilityDefinition job = Job(new("object", false,
            [new("Value", true, new("string", false)), new("Optional", true, new("string", true)),
                new("Tags", true, new("array", false, Element: new("boolean", false)))]));
        ManagementSchedulerTaskDraft constant = Draft(
            [new("/Value", "constant", ConstantJson: "\"manual\""), new("/Optional", "constant", ConstantJson: "null"),
                new("/Tags", "constant", ConstantJson: "[true,false]")]);
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.TryMapManual(constant, job, provider,
            out SchedulerMappedInvocation? manual, out string? code), code);
        Assert.IsNotNull(manual);
        using JsonDocument input = JsonDocument.Parse(manual.InputJson);
        Assert.AreEqual("manual", input.RootElement.GetProperty("Value").GetString());
        Assert.AreEqual(JsonValueKind.Null, input.RootElement.GetProperty("Optional").ValueKind);
        Assert.AreEqual("[true,false]", input.RootElement.GetProperty("Tags").GetRawText());
        Refused(constant, job, provider, Source("{}"), "management.scheduler.event_invalid");
        Assert.IsTrue(ManagementSchedulerAdmissionMapper.TryMap(constant, job, provider,
            Source("{\"RequiredFromProvider\":\"actual\"}"), out _, out code), code);

        ManagementSchedulerTaskDraft field = Draft(
            [new("/Value", "field", SourcePath: "/RequiredFromProvider"), new("/Optional", "constant", ConstantJson: "null"),
                new("/Tags", "constant", ConstantJson: "[true,false]")]);
        Assert.IsFalse(ManagementSchedulerAdmissionMapper.TryMapManual(field, job, provider, out manual, out code));
        Assert.IsNull(manual);
        Assert.AreEqual("management.scheduler.input_invalid", code);
    }

    [TestMethod]
    public void StrictSourceAndConstantFramingRejectsMalformedDuplicateAndOversizedRawJson()
    {
        ManagementCapabilityDefinition provider = Provider(new("object", false, [new("Value", true, new("string", false))]));
        ManagementCapabilityDefinition job = Job(new("object", false, [new("Value", true, new("string", false))]));
        ManagementSchedulerTaskDraft field = Draft([new("/Value", "field", SourcePath: "/Value")]);
        Refused(field, job, provider, Source("{\"Value\":"), "management.scheduler.event_invalid");
        Refused(field, job, provider, Source("{\"Value\":\"a\",\"\\u0056alue\":\"b\"}"), "management.scheduler.event_invalid");
        Refused(field, job, provider, Source(JsonSerializer.Serialize(new
        {
            Value = new string('x', ManagementSchedulerLimits.MaximumPayloadBytes)
        })),
            "management.scheduler.event_invalid");
        Refused(Draft([new("/Value", "constant", ConstantJson: "{")]), job, provider, Source("{\"Value\":\"a\"}"),
            "management.scheduler.input_invalid");
        Refused(Draft([new("/Value", "constant", ConstantJson: "{\"A\":1,\"\\u0041\":2}")]), job, provider, Source("{\"Value\":\"a\"}"),
            "management.scheduler.input_invalid");
    }

    private static ManagementSchedulerInputMapping DateMapping(string parameters)
        => new("/Date", "transform", SourcePath: "/Instant", Transformation: ManagementSchedulerAdmissionMapper.CalendarLocalDateContract,
            ParametersJson: parameters);

    private static ManagementCapabilityDefinition Provider(ManagementConfigurationShape shape)
        => new(new("source-app", "triggerProvider", "maintenance", "mapping-source", "1"), "Mapping source", ["inspect"],
            eventContract: EventContract, eventShape: shape);

    private static ManagementCapabilityDefinition Job(ManagementConfigurationShape shape)
        => new(JobKey, "Mapping job", ["inspect"], inputContract: new("mapping.input", 1), inputShape: shape);

    private static ManagementSchedulerTaskDraft Draft(IReadOnlyList<ManagementSchedulerInputMapping> mappings,
        ManagementSchedulerResourceMapping? resource = null)
        => new("Map admitted source", new(SourceApplication, Trigger), JobKey, resource ?? new("constant", "customer-set"), mappings,
            new(TargetApplication, "settings", "1", Release, "1"), Enabled: true);

    private static ManagementSchedulerEventCommand Source(string payload)
        => new(1, Event, "2026-01-31T23:30:00.0000000Z", EventContract, payload);

    private static void Refused(ManagementSchedulerTaskDraft draft, ManagementCapabilityDefinition job,
        ManagementCapabilityDefinition provider, ManagementSchedulerEventCommand source, string expectedCode)
    {
        Assert.IsFalse(ManagementSchedulerAdmissionMapper.TryMap(draft, job, provider, source,
            out SchedulerMappedInvocation? mapped, out string? code));
        Assert.IsNull(mapped);
        Assert.AreEqual(expectedCode, code);
    }
}
