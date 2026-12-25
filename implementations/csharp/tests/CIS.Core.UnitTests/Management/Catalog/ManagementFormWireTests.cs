using System.Text.Json;
using System.Text.Json.Nodes;
using CIS.Management;
using CIS.Management.Wire;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management.Catalog;

[TestClass]
public sealed class ManagementFormWireTests
{
    private static readonly ManagementCapabilityKey Key = new("store", "job", "orders", "refresh", "1");
    private static readonly ManagementNamedLookupReference Lookup = new("units", "store", "orders", "units", new("units.lookup", 1));
    private static readonly ManagementFormGroup Group = new("settings", "Settings", -10000);

    private static ManagementCapabilityDefinition Define(string kind, string editor, string? unit = null, bool choices = false)
    {
        ManagementConfigurationShape value = kind switch
        {
            "object" => new("object", false, [new("Interval", true, new("integer", false))]),
            "string" when choices => new("string", false, AllowedValues: ["each", "all"]),
            _ => new(kind, false)
        };
        var shape = new ManagementConfigurationShape("object", false, [new("Value", true, value)]);
        var field = new ManagementFormFieldHint("/Value", editor, "Value", "Description", Group.Id, 10000,
            unit, ReadOnly: true, LookupId: Lookup.Id);
        return new(Key, "Refresh", ["inspect", "configure"], configurationContract: new("store.refresh", "1", shape),
            form: new([field], [Group], [Lookup]));
    }

    private static JsonObject Command() => JsonNode.Parse(ManagementSchedulerWire.EncodeRequest(Define("number", "number", "bytes")))!.AsObject();

    private static void Reject(Action<JsonObject> change)
    {
        JsonObject document = Command();
        change(document);
        Assert.IsNull(ManagementSchedulerWire.DecodeRequest<ManagementCapabilityDefinition>(JsonSerializer.SerializeToUtf8Bytes(document)),
            document.ToJsonString());
    }

    [TestMethod]
    [DataRow("string", "text")]
    [DataRow("string", "enum")]
    [DataRow("boolean", "boolean")]
    [DataRow("integer", "number")]
    [DataRow("number", "number")]
    [DataRow("object", "calendar")]
    [DataRow("object", "group")]
    [DataRow("string", "duration")]
    [DataRow("integer", "duration")]
    [DataRow("number", "duration")]
    public void CompatibleEditorsPreserveReferencesOnTheCommandWire(string kind, string editor)
    {
        var definition = Define(kind, editor, editor == "duration" ? "seconds" : null, editor == "enum");
        var command = ManagementSchedulerWire.DecodeRequest<ManagementCapabilityDefinition>(ManagementSchedulerWire.EncodeRequest(definition));
        Assert.IsNotNull(command);
        Assert.IsTrue(command.IsSupported);
        Assert.AreEqual(definition.SemanticDigest, command.SemanticDigest);
        Assert.AreEqual(Group, command.Form!.Groups.Single());
        Assert.AreEqual(Lookup, command.Form.Lookups.Single());
        Assert.AreEqual(editor, command.Form.Fields.Single().Editor);

        foreach (string unknown in new[] { editor.ToUpperInvariant(), editor[..^1] + "X", "x" + editor[1..] })
        {
            var future = Define(kind, unknown, choices: editor == "enum");
            Assert.IsFalse(future.Form!.IsSupported);
            Assert.IsFalse(future.IsSupported);
            Assert.Throws<ArgumentException>(() => ManagementSchedulerWire.EncodeRequest(future));
            Reject(doc => doc["form"]!["fields"]![0]!["editor"] = unknown);
        }
    }

    [TestMethod]
    public void OnlyDurationAndNumericFieldsAcceptTheirDeclaredUnits()
    {
        foreach (string unit in new[] { "milliseconds", "seconds", "minutes", "hours", "days", "bytes", "count", "percent" })
        {
            var field = Define("integer", "number", unit);
            Assert.IsNotNull(ManagementSchedulerWire.DecodeRequest<ManagementCapabilityDefinition>(ManagementSchedulerWire.EncodeRequest(field)));
            if (unit is "bytes" or "count" or "percent")
            {
                Assert.Throws<ArgumentException>(() => Define("integer", "duration", unit));
            }
            else
            {
                Assert.IsTrue(Define("integer", "duration", unit).IsSupported);
            }
            Assert.Throws<ArgumentException>(() => Define("string", "text", unit));
            foreach (string unknown in new[] { unit.ToUpperInvariant(), unit[..^1] + "X", "x" + unit[1..] })
            {
                Assert.Throws<ArgumentException>(() => Define("integer", "number", unknown));
                Reject(doc => doc["form"]!["fields"]![0]!["unit"] = unknown);
            }
        }
        Assert.Throws<ArgumentException>(() => Define("integer", "duration"));
    }

    [TestMethod]
    public void EditorsRejectMismatchedTypesAndNonUniqueReferences()
    {
        Assert.Throws<ArgumentException>(() => Define("string", "text", choices: true));
        Assert.Throws<ArgumentException>(() => Define("string", "enum"));
        Assert.Throws<ArgumentException>(() => Define("boolean", "enum"));
        Assert.Throws<ArgumentException>(() => Define("object", "duration", "days"));
        Assert.Throws<ArgumentException>(() => Define("integer", "calendar"));
        Assert.Throws<ArgumentException>(() => Define("integer", "text"));
        Assert.Throws<ArgumentException>(() => Define("string", "number"));
        Assert.Throws<ArgumentException>(() => Define("string", "boolean"));
        Assert.Throws<ArgumentException>(() => new ManagementFormDescription([], [Group, Group]));
        Assert.Throws<ArgumentException>(() => new ManagementFormDescription([], lookups: [Lookup, Lookup]));
        Assert.Throws<ArgumentException>(() => new ManagementFormDescription([], [Group with { Order = -10001 }]));
        Assert.Throws<ArgumentException>(() => new ManagementFormDescription([new("/A", "text", "A", Order: 10001)]));

        foreach (string collection in new[] { "groups", "fields", "lookups" })
        {
            Reject(doc =>
            {
                var entries = doc["form"]![collection]!.AsArray();
                entries.Add(entries[0]!.DeepClone());
            });
        }
        Reject(doc => doc["form"]!["fields"]![0]!["groupId"] = "missing");
        Reject(doc => doc["form"]!["fields"]![0]!["lookupId"] = "missing");
        Reject(doc => doc["form"]!["fields"]![0]!["order"] = -10001);
        Reject(doc => doc["form"]!["groups"]![0]!["order"] = 10001);
    }

    [TestMethod]
    public void ContractsRejectAmbiguousDeclarationsAndUnpairedMessageShapes()
    {
        static JsonNode Shape(JsonObject doc) => doc["configurationContract"]!["shape"]!;
        static JsonNode Child(JsonObject doc) => Shape(doc)["members"]![0]!["shape"]!;
        Reject(doc => Shape(doc)["kind"] = "unrecognized");
        Reject(doc => Shape(doc)["element"] = Child(doc).DeepClone());
        Reject(doc => Shape(doc)["allowedValues"] = new JsonArray("value"));
        Reject(doc => Shape(doc)["members"]!.AsArray().Add(Shape(doc)["members"]![0]!.DeepClone()));
        Reject(doc => Child(doc)["members"] = new JsonArray());
        Reject(doc => Child(doc)["element"] = Child(doc).DeepClone());
        Reject(doc => Child(doc)["allowedValues"] = new JsonArray("value"));
        Reject(doc =>
        {
            Child(doc)["kind"] = "string";
            Child(doc)["allowedValues"] = new JsonArray("one", "one");
        });

        foreach (string kind in new[] { "array", "dictionary" })
        {
            Reject(doc => Shape(doc)["kind"] = kind);
            Reject(doc =>
            {
                Child(doc)["kind"] = kind;
                Child(doc)["allowedValues"] = new JsonArray("value");
            });
        }
        foreach (string prefix in new[] { "input", "event", "resultSummary" })
        {
            Reject(doc => doc[prefix + "Shape"] = Shape(doc).DeepClone());
            Reject(doc => doc[prefix + "Contract"] = doc["form"]!["lookups"]![0]!["contract"]!.DeepClone());
        }
        foreach (string operation in new[] { "inspect", "", "unsupported", "not/valid", new string('a', 129) })
        {
            Reject(doc => doc["supportedOperations"]!.AsArray().Add(operation));
        }
    }
}
