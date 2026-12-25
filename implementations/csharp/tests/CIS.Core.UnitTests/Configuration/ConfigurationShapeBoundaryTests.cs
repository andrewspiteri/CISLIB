using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CIS.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static CIS.Tests.UnitTests.Configuration.ConfigurationObjectTestSupport;

namespace CIS.Tests.UnitTests.Configuration;

[TestClass]
public sealed class ConfigurationShapeBoundaryTests
{
    [TestMethod]
    public void SupportedSequenceInterfacesAndOverridesPreserveOneDetachedProperty()
    {
        foreach (Type collection in new[] { typeof(int[]), typeof(List<int>), typeof(IList<int>), typeof(IReadOnlyList<int>),
            typeof(ICollection<int>), typeof(IReadOnlyCollection<int>), typeof(IEnumerable<int>) })
        {
            var shape = Describe(collection);
            Assert.AreEqual(ConfigurationValueKind.Sequence, shape.Kind);
            Assert.IsTrue(shape.AllowsNull);
            Assert.IsFalse(shape.ElementShape!.AllowsNull);
            Assert.AreEqual("[1,2]", ConfigurationDefaults.Capture(shape, new[] { 1, 2 }).GetRawText());
            Assert.AreEqual("[2,3]", ConfigurationDefaults.Capture(shape, new List<int> { 2, 3 }).GetRawText());
            AssertIssue("Configuration.Construction", () => shape.CreateInstance());
        }

        Assert.IsTrue(Describe(typeof(int?)).AllowsNull);
        var child = Describe(typeof(Child));
        Assert.AreEqual("Number", child.Properties.Single().Name);
        Assert.AreEqual(42, child.DeclaredDefaults.GetProperty("Number").GetInt32());
        AssertIssue("Configuration.Shape", () => ConfigurationDefaults.Capture(Describe(typeof(Parent)), new Child()));
        AssertIssue("Configuration.Shape", () => ConfigurationDefaults.Capture(Describe(typeof(IEnumerable<int>)), new HashSet<int>()));
        AssertIssue("Configuration.Shape", () => ConfigurationDefaults.Capture(Describe(typeof(IDictionary<string, int>)), new SortedDictionary<string, int>()));
    }

    [TestMethod]
    public void PassiveDefaultsRefuseRecursionAmbiguousMembersAndUnsupportedCollections()
    {
        foreach (var type in new[] { typeof(Cycle), typeof(int[,]), typeof(Dictionary<int, string>), typeof(object),
            typeof(DateOnly), typeof(IComparable), typeof(AbstractValue), typeof(Action), typeof(HashSet<int>),
            typeof(Extension), typeof(Converted), typeof(WriteOnly), typeof(Indexed) })
        {
            AssertIssue("Configuration.Shape", () => Describe(type));
        }

        AssertIssue("Configuration.Construction", () => Describe(typeof(NeedsArgument)));
    }

    [TestMethod]
    public void ScalarReadersRejectCoercionsAndCanonicalizeValuesWithTypeAndPrecision()
    {
        static void Check(Type type, string json, string tag, string expected)
        {
            using var document = JsonDocument.Parse(json);
            object scalar = ConfigurationScalarValues.Read(type, document.RootElement, typeof(Root<int>));
            byte[] canonical = ConfigurationCanonicalValues.Write(new(Describe(type), scalar));
            Assert.AreEqual(JsonSerializer.Serialize(new[] { tag, expected }), Encoding.UTF8.GetString(canonical));
        }

        Check(typeof(char), "\"Z\"", "char", "Z");
        Check(typeof(Guid), "\"ABCD1234-ABCD-4321-ADBC-123456789012\"", "guid", "abcd1234-abcd-4321-adbc-123456789012");
        Check(typeof(TimeSpan), "\"00:00:00.0000001\"", "timespan", "1");
        Check(typeof(byte), "255", "u8", "255");
        Check(typeof(sbyte), "-128", "i8", "-128");
        Check(typeof(short?), "-2", "i16", "-2");
        Check(typeof(ushort), "65535", "u16", "65535");
        Check(typeof(uint), "4294967295", "u32", "4294967295");
        Check(typeof(ulong), "18446744073709551615", "u64", "18446744073709551615");
        Check(typeof(long), "-1", "i64", "-1");
        Check(typeof(float), "-0", "f32", "0");
        Check(typeof(float), "1.25", "f32", "1.25");
        Check(typeof(double), "-0", "f64", "0");
        Check(typeof(decimal), "0.00", "decimal", "0");

        foreach (var (type, json) in new[] { (typeof(char), "1"), (typeof(char), "\"\""), (typeof(char), "\"ab\""),
            (typeof(Guid), "5"), (typeof(Guid), "\"abcd1234abcd4321adbc123456789012\""),
            (typeof(TimeSpan), "12"), (typeof(TimeSpan), "\"soon\""), (typeof(DayOfWeek), "false"),
            (typeof(bool), "1"), (typeof(DateTime), "true"), (typeof(float), "1e90"),
            (typeof(double), "1e900"), (typeof(string), "2"), (typeof(int), "\"1\"") })
        {
            using var document = JsonDocument.Parse(json);
            AssertIssue("Configuration.Mapping", () => ConfigurationScalarValues.Read(type, document.RootElement, typeof(Root<int>)));
        }
    }

    [TestMethod]
    public void DiagnosticCodesAndResourceSegmentsEnforceTheirDistinctAsciiAlphabets()
    {
        for (int c = 0; c <= 128; c++)
        {
            var character = (char)c;
            string value = "x" + character;
            if (char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')
            {
                ConfigurationSnapshotRules.Code(value, "code");
                ConfigurationSnapshotRules.Identifier(value, "segment");
                continue;
            }

            Assert.AreEqual("code", Assert.ThrowsExactly<ArgumentException>(() => ConfigurationSnapshotRules.Code(value, "code")).ParamName);
            if (character == '~')
            {
                ConfigurationSnapshotRules.Identifier(value, "segment");
            }
            else
            {
                Assert.AreEqual("segment", Assert.ThrowsExactly<ArgumentException>(() => ConfigurationSnapshotRules.Identifier(value, "segment")).ParamName);
            }
        }

        ConfigurationSnapshotRules.Code(new string('a', 128), "code");
        ConfigurationSnapshotRules.Identifier(new string('a', 128), "segment");
        foreach (var value in new[] { "", new string('a', 129), "é" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => ConfigurationSnapshotRules.Code(value, "code"));
            Assert.ThrowsExactly<ArgumentException>(() => ConfigurationSnapshotRules.Identifier(value, "segment"));
        }

        Assert.ThrowsExactly<ArgumentException>(() => ConfigurationSnapshotRules.Identifier(".", "segment"));
        Assert.ThrowsExactly<ArgumentException>(() => ConfigurationSnapshotRules.Identifier("..", "segment"));
    }

    [TestMethod]
    public void NestedArrayIdentityIsStableAndDistinctFromJaggedArrays()
    {
        string matrix = ConfigurationIdentity.Create(typeof(Dictionary<string, int[,]>));
        StringAssert.Contains(matrix, "System.Int32[,]");
        StringAssert.Contains(matrix, "System.String, System.Private.CoreLib");
        Assert.IsFalse(matrix.Contains("Version=", StringComparison.Ordinal));
        Assert.AreNotEqual(matrix, ConfigurationIdentity.Create(typeof(Dictionary<string, int[][]>)));
        AssertIssue("Configuration.Identity", () => ConfigurationIdentity.Create(typeof(Root<>).GetGenericArguments().Single()));
    }

    [TestMethod]
    public void InvalidIntervalsCallbacksAndEnrollmentLimitsFailBeforeOpeningTheStore()
    {
        foreach (var options in new ConfigurationOptions[]
        {
            new("Host") { PollingInterval = TimeSpan.Zero },
            new("Host") { PollingInterval = TimeSpan.MaxValue },
            new("Host") { Enrollments = null! },
            new("Host") { Enrollments = new ConfigurationEnrollment[257] },
            new("Host") { Validators = new Dictionary<Type, Action<IConfigurationObject>> { [typeof(string)] = _ => { } } },
            new("Host") { Factories = new Dictionary<Type, Func<IConfigurationObject>> { [typeof(Root<int>)] = null! } }
        })
        {
            var failure = Assert.ThrowsExactly<CoreConfigurationException>(() => ConfigurationSettings.Capture(options));
            Assert.IsNotEmpty(failure.Issues);
        }
    }

    private static ConfigurationShape Describe(Type type)
    {
        var root = typeof(Root<>).MakeGenericType(type);
        IConfigurationObject Create() => (IConfigurationObject)Activator.CreateInstance(root)!;
        return ConfigurationShape.Create(root, Create, Create()).Properties.Single().Shape;
    }

    private sealed class Root<T> : ConfigurationObject
    {
        public T? Value
        {
            get; set;
        }
    }

    private class Parent
    {
        public virtual int Number
        {
            get; set;
        }
    }

    private sealed class Child : Parent
    {
        public override int Number { get; set; } = 42;
    }

    private sealed class Cycle
    {
        public Cycle? Next
        {
            get; set;
        }
    }

    private sealed class Extension
    {
        [JsonExtensionData]
        public Dictionary<string, object>? Extra
        {
            get; set;
        }
    }

    private sealed class Converted
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public DayOfWeek Day
        {
            get; set;
        }
    }

    private sealed class Indexed
    {
        public int this[int index]
        {
            get => index;
            set => throw new InvalidOperationException();
        }
    }

    private sealed class WriteOnly
    {
        public int Value
        {
            set => throw new InvalidOperationException();
        }
    }

    private sealed class NeedsArgument(int number)
    {
        public int Number { get; set; } = number;
    }

    private abstract class AbstractValue;
}
