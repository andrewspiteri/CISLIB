using CIS.Management;
using CIS.Management.Wire;
using CIS.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class SchedulerCommandBoundaryTests
{
    [TestMethod]
    public void HistoryRejectsEvenPartialSelectorsFromADifferentView()
    {
        const string id = "77777777-7777-4777-8777-777777777777";
        const string first = "2026-11-25T01:00:00.0000000Z";
        const string last = "2026-11-25T02:00:00.0000000Z";
        var task = new ManagementSchedulerHistoryQuery(TaskId: id);
        var job = new ManagementSchedulerHistoryQuery(ExecutionScope: "wallet", JobId: "compact");
        var source = new ManagementSchedulerHistoryQuery(EventId: id, TriggerApplicationId: id, TriggerId: id);
        Accept(task with
        {
            FromUtc = first
        });
        Accept(job with
        {
            UntilUtc = last
        });
        Accept(source with
        {
            FromUtc = first,
            UntilUtc = last
        });
        Accept(task with
        {
            FromUtc = last,
            UntilUtc = last
        });
        foreach (var invalid in new[]
        {
            task with { FromUtc = last, UntilUtc = first }, task with { ExecutionScope = "wallet" },
            task with { JobId = "compact" }, task with { EventId = id }, task with { TriggerApplicationId = id },
            task with { TriggerId = id }, job with { EventId = id }, job with { TriggerApplicationId = id },
            job with { TriggerId = id }, source with { ExecutionScope = "wallet" }, source with { JobId = "compact" }
        })
        {
            Reject(invalid);
        }
    }

    [TestMethod]
    public void SchedulerAcceptsOnlyClosedShapeKindsAndCompleteNestedDeclarations()
    {
        var text = new ManagementConfigurationShape("string", true, AllowedValues: ["red", "blue"]);
        var array = new ManagementConfigurationShape("array", false, Element: text);
        var dictionary = new ManagementConfigurationShape("dictionary", false, Element: array);
        var shape = new ManagementConfigurationShape("object", false,
            [new("options", true, dictionary), new("count", true, new("integer", false)),
                new("scale", false, new("number", true)), new("enabled", true, new("boolean", false))]);
        Accept(shape);
        foreach (string kind in new[] { "objectX", "objecT", "arraY", "dictionarY", "strinG", "numbeR", "integeR", "booleaN" })
        {
            Reject(new ManagementConfigurationShape(kind, false));
        }
        Reject(shape with
        {
            Element = text
        });
        Reject(shape with
        {
            AllowedValues = ["red"]
        });
        Reject(shape with
        {
            Members = [new("x", true, text), new("x", false, array)]
        });
        Reject(array with
        {
            Members = []
        });
        Reject(dictionary with
        {
            AllowedValues = ["red"]
        });
        Reject(dictionary with
        {
            Element = null
        });
        Reject(text with
        {
            Element = array
        });
        Reject(text with
        {
            Members = []
        });
        Reject(text with
        {
            AllowedValues = ["red", "red"]
        });
        Reject(text with
        {
            Kind = "boolean"
        });
    }

    [TestMethod]
    public void MappingPathsRequireCompleteJsonPointerEscapesOnBothSides()
    {
        var mapping = new ManagementSchedulerInputMapping("/order~1lines/~0id", "field", SourcePath: "/~1/~0");
        Accept(mapping);
        foreach (string invalid in new[] { "no-root", "/item~", "/item~2", "/item~~0" })
        {
            Reject(mapping with
            {
                TargetPath = invalid
            });
            Reject(mapping with
            {
                SourcePath = invalid
            });
        }
    }

    private static void Accept<T>(T value) where T : class
    {
        byte[] bytes = ManagementSchedulerWire.EncodeRequest(value);
        Assert.IsNotNull(ManagementSchedulerWire.DecodeRequest<T>(bytes));
    }

    private static void Reject<T>(T value) where T : class =>
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(value));

    [TestMethod]
    public void InputMappingSelectsExactlyOneValueAndOnlyATransformCanHaveParameters()
    {
        var contract = new MessageContract("partition.transform", 1);
        var field = new ManagementSchedulerInputMapping("/target", "field", SourcePath: "/source");
        var constant = new ManagementSchedulerInputMapping("/target", "constant", ConstantJson: "42");
        var transform = new ManagementSchedulerInputMapping("/target", "transform", SourcePath: "/source",
            Transformation: contract, ParametersJson: "{}");
        Accept(field);
        Accept(constant);
        Accept(transform);
        Accept(transform with
        {
            ParametersJson = null
        });
        Reject(field with
        {
            SourcePath = null
        });
        Reject(field with
        {
            ConstantJson = "42"
        });
        Reject(field with
        {
            Transformation = contract
        });
        Reject(field with
        {
            ParametersJson = "{}"
        });
        Reject(constant with
        {
            ConstantJson = null
        });
        Reject(constant with
        {
            Transformation = contract
        });
        Reject(constant with
        {
            ParametersJson = "{}"
        });
        Reject(transform with
        {
            SourcePath = null
        });
        Reject(transform with
        {
            Transformation = null
        });
        Reject(transform with
        {
            ConstantJson = "42"
        });
        Reject(transform with
        {
            ParametersJson = "[]"
        });
        Reject(field with
        {
            Kind = "computed"
        });
    }

    [TestMethod]
    public void ResourceFieldAndConstantDoNotSilentlyIgnoreAnotherResolver()
    {
        var contract = new MessageContract("partition.resolver", 1);
        var field = new ManagementSchedulerResourceMapping("field", EventPath: "/resource");
        var constant = new ManagementSchedulerResourceMapping("constant", Constant: "valletta");
        var resolver = new ManagementSchedulerResourceMapping("resolver", Resolver: contract, ParametersJson: "{}");
        Accept(field);
        Accept(constant);
        Accept(resolver);
        Reject(field with
        {
            EventPath = null
        });
        Reject(field with
        {
            Constant = "other"
        });
        Reject(field with
        {
            Resolver = contract
        });
        Reject(field with
        {
            ParametersJson = "{}"
        });
        Reject(constant with
        {
            Constant = null
        });
        Reject(constant with
        {
            EventPath = "/resource"
        });
        Reject(constant with
        {
            Resolver = contract
        });
        Reject(constant with
        {
            ParametersJson = "{}"
        });
        Reject(resolver with
        {
            Resolver = null
        });
        Reject(resolver with
        {
            Constant = "other"
        });
        Reject(resolver with
        {
            Kind = "computed"
        });
    }

    [TestMethod]
    public void WeeklyAndDailySchedulesRequireCanonicalTimeZonesAndCoherentCatchUpBounds()
    {
        const string time = "23:59:59.9999999";
        var daily = new ManagementSchedulerCalendar("daily", "skip", LocalTime: time, TimeZoneId: "UTC");
        var weekly = new ManagementSchedulerCalendar("weekly", "catchUpBounded", LocalTime: time, TimeZoneId: "Etc/GMT+1",
            Weekdays: [0, 6], MaximumCatchUp: 10000, CatchUpWindowMs: "4233600000");
        Accept(daily);
        Accept(weekly);
        Accept(daily with
        {
            TimeZoneId = "America/Port-au-Prince"
        });
        Accept(daily with
        {
            TimeZoneId = "America/New_York"
        });
        foreach (string zone in new[] { "local", "/zone", "Zone/", "Zone/./city", "Zone/../city", "Zone/a b", "Zone/ç" })
        {
            Reject(daily with
            {
                TimeZoneId = zone
            });
        }
        foreach (int day in new[] { -1, 7 })
        {
            Reject(new ManagementSchedulerCalendar("weekly", "skip", LocalTime: time, TimeZoneId: "UTC", Weekdays: [day]));
        }
        Reject(daily with
        {
            LocalTime = null
        });
        Reject(daily with
        {
            TimeZoneId = null
        });
        Reject(daily with
        {
            DelayMs = "1"
        });
        Reject(daily with
        {
            InitialDelayMs = "1"
        });
        Reject(daily with
        {
            FailurePolicy = "continue"
        });
        Reject(daily with
        {
            FailurePolicy = "unknown"
        });
        Reject(daily with
        {
            RunImmediately = true
        });
        Reject(daily with
        {
            Form = "weekly"
        });
        Reject(weekly with
        {
            Form = "daily"
        });
        Reject(weekly with
        {
            MaximumCatchUp = null
        });
        Reject(weekly with
        {
            CatchUpWindowMs = null
        });
        Reject(daily with
        {
            MaximumCatchUp = 1
        });
        Reject(daily with
        {
            CatchUpWindowMs = "1"
        });
        Reject(daily with
        {
            MissedRunPolicy = "nextWeek"
        });
    }

    [TestMethod]
    public void FixedDelaysRetainTickPrecisionAndCannotAlsoDeclareWallClockInputs()
    {
        var delay = new ManagementSchedulerCalendar("fixedDelay", "skip", DelayMs: "0.0001", FailurePolicy: "continue");
        Accept(delay);
        Accept(delay with
        {
            DelayMs = "4233600000"
        });
        foreach (string invalid in new[] { "0", "0.", "1.2.3", "0.00001", "0.10", "0.1a", "4233600000.0001", "999999999999999999999999999999" })
        {
            Reject(delay with
            {
                DelayMs = invalid
            });
        }
        Reject(delay with
        {
            DelayMs = null
        });
        Reject(delay with
        {
            LocalTime = "00:00:00.0000000"
        });
        Reject(delay with
        {
            TimeZoneId = "UTC"
        });
        Reject(delay with
        {
            CatchUpWindowMs = "5"
        });
        Reject(new ManagementSchedulerCalendar("fixedDelay", "skip", DelayMs: "1", Weekdays: [0]));
        Reject(new ManagementSchedulerRetryPolicy(false, 2, "5000", "5000"));
        Reject(new ManagementSchedulerRetryPolicy(true, 2, "6000", "5000"));
    }
}
