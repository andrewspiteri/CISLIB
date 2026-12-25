using System.Text.Json;
using CIS.RuleEngine;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.RuleEngine;

[TestClass]
public sealed class RuleDefinitionBoundaryTests
{
    [TestMethod]
    public void SchemaRegistrationRequiresOneRulesetAndDistinctRowlessRevisions()
    {
        static RuleDefinition Definition(string id, string revision, RuleRow[]? rows = null) =>
            new(id, revision, "v1", RuleExecutionMode.FirstMatch,
                [new("count", "Count", RuleValueKind.Decimal, [RulePresetKind.Decimal], minimumDecimal: 1, maximumDecimal: 10)], rows ?? []);
        var first = Definition("checks", "r1");
        var deployed = Definition("checks", "r1", [new("row", 0, RuleState.Enabled, [new("count", RulePresetKind.Any)])]);
        foreach (var schemas in new RuleDefinition[][]
        {
            [], [null!], [first, null!], [first, first], [first, Definition("other", "r2")], [deployed],
            Enumerable.Repeat(first, 17).ToArray()
        })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new Rules(schemas));
        }

        var rules = new Rules([first, Definition("checks", "r2")]);
        Assert.AreEqual("checks", rules.RulesetId);
        Assert.AreEqual("v1", rules.Prepare(deployed).Definition.Version);
        Assert.ThrowsExactly<ArgumentException>(() => rules.Prepare(Definition("other", "r1")));
        Assert.ThrowsExactly<ArgumentException>(() => rules.Prepare(Definition("checks", "r3")));
        Assert.ThrowsExactly<ArgumentException>(() => rules.Prepare(new("checks", "r1", "v2", RuleExecutionMode.FirstMatch, [], [])));
        Assert.ThrowsExactly<ArgumentException>(() => rules.PrepareSnapshot(null, null));
        Assert.ThrowsExactly<ArgumentException>(() => rules.PrepareSnapshot(JsonSerializer.SerializeToElement(1), null));

        var decoded = RuleDefinitionCodec.Decode(RuleDefinitionCodec.Encode(deployed));
        Assert.AreEqual(10m, decoded.Columns.Single().MaximumDecimal);
        Assert.AreEqual(1m, decoded.Columns.Single().MinimumDecimal);
    }

    private sealed class Rules(RuleDefinition[] schemas) : RuleEngineConfiguration(schemas);

    [TestMethod]
    public void CapturedValuesCannotChangeKindOrLoseInvalidInputs()
    {
        Assert.AreSame(RuleValue.Null, RuleValue.FromJson(JsonSerializer.SerializeToElement<object?>(null)));
        Assert.ThrowsExactly<ArgumentException>(() => RuleValue.FromJson(default));
        Assert.ThrowsExactly<ArgumentException>(() => RuleValue.FromDecimal(""));
        Assert.ThrowsExactly<ArgumentException>(() => RuleValue.FromDecimal(new string('1', RuleBounds.MaximumDefinitionBytes + 1)));
        foreach (var read in new Func<object>[]
        {
            () => RuleValue.Null.StringValue, () => RuleValue.Null.StringListValue, () => RuleValue.Null.JsonValue,
            () => RuleValue.Null.DecimalValue, () => RuleValue.Null.DecimalText, () => RuleValue.Null.BooleanValue
        })
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
            {
                _ = read();
            });
        }

        var entry = KeyValuePair.Create("key", RuleValue.Null);
        Assert.ThrowsExactly<ArgumentException>(() => new RuleInputSnapshot([entry, entry]));
        Assert.ThrowsExactly<ArgumentException>(() => new RuleInputSnapshot([new("key", null!)]));
        Assert.ThrowsExactly<ArgumentException>(() => new RuleInputSnapshot([new("", RuleValue.Null)]));
        using var deepest = JsonDocument.Parse(new string('[', RuleBounds.MaximumJsonDepth) + "0" + new string(']', RuleBounds.MaximumJsonDepth));
        var json = RuleValue.FromJson(deepest.RootElement);
        Assert.ThrowsExactly<ArgumentException>(() => new RuleInputSnapshot([new("nested", json)]));
    }

    [TestMethod]
    public void WildcardsEnforceScalarAndEncodedByteLimitsIndependently()
    {
        string maximum = new('é', RuleBounds.MaximumStringBytes / 2);
        Assert.IsTrue(RuleWildcard.Compile(maximum).IsMatch(maximum));
        var all = RuleWildcard.Compile("*");
        foreach (string invalid in new[] { maximum + "x", "\ud800", new string('a', RuleBounds.MaximumStringBytes + 1) })
        {
            Assert.ThrowsExactly<FormatException>(() => RuleWildcard.Compile(invalid));
            Assert.ThrowsExactly<ArgumentException>(() => all.IsMatch(invalid));
        }
    }

    [TestMethod]
    public void UnsettledOrInvalidExecutionsCannotExposeMatches()
    {
        var row = new RuleRow("one", 0, RuleState.Enabled, [new("field", RulePresetKind.Any)]);
        Assert.ThrowsExactly<ArgumentException>(() => new RuleEvaluationResult(Guid.Empty, "test", null, RuleExecutionStatus.Completed));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RuleEvaluationResult(Guid.NewGuid(), "test", null, (RuleExecutionStatus)100));
        Assert.ThrowsExactly<ArgumentException>(() => new RuleEvaluationResult(Guid.NewGuid(), "test", "v1", RuleExecutionStatus.Cancelled, [row]));
        Assert.Throws<ArgumentException>(() => RuleDefinitionValidator.Validate(new("checks", "v1", "version", RuleExecutionMode.FirstMatch, [], [row])));
    }

    [TestMethod]
    public void RuleWireRejectsInvalidContainersAndNonIntegerColumnBounds()
    {
        var column = new RuleColumn("field", "Field", RuleValueKind.String, [RulePresetKind.String], 1, 8, 2);
        var definition = Check(column);
        var bytes = RuleDefinitionCodec.Encode(definition);
        var roundTrip = RuleDefinitionCodec.Decode(bytes);
        Assert.AreEqual(2, roundTrip.Columns.Single().ExactScalarCount);
        Assert.AreEqual(1, roundTrip.Columns.Single().MinimumUtf8Bytes);
        Assert.AreEqual(8, roundTrip.Columns.Single().MaximumUtf8Bytes);
        foreach (string replacement in new[] { "false", "1.5", "2147483648" })
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
            root["columns"]![0]!["minimumUtf8Bytes"] = System.Text.Json.Nodes.JsonNode.Parse(replacement);
            Assert.Throws<ArgumentException>(() => RuleDefinitionCodec.Decode(JsonSerializer.SerializeToUtf8Bytes(root)));
        }
        foreach (var field in new[] { "rows", "columns" })
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
            root[field] = new System.Text.Json.Nodes.JsonObject();
            Assert.Throws<ArgumentException>(() => RuleDefinitionCodec.Decode(JsonSerializer.SerializeToUtf8Bytes(root)));
        }
        Assert.Throws<ArgumentException>(() => RuleDefinitionCodec.Decode("[]"u8));
    }

    private static RuleDefinition Check(RuleColumn column, RuleMetadataShape? shape = null, JsonElement? metadata = null) =>
        RuleDefinitionValidator.Validate(new("checks", "schema", "v1", RuleExecutionMode.FirstMatch, [column],
            [new("one", 0, RuleState.Enabled, [new(column.Id, RulePresetKind.Any)], metadata: metadata)], metadataShape: shape));

    [TestMethod]
    public void TextBoundsMustAdmitTheDeclaredNumberOfUnicodeScalars()
    {
        const int maximum = RuleBounds.MaximumStringBytes;
        static RuleColumn Text(int? low = null, int? high = null, int? length = null) =>
            new("name", "Name", RuleValueKind.String, [RulePresetKind.String], low, high, length);

        foreach (var column in new[] { Text(0, 0, 0), Text(1, 4, 1), Text(4, 4, 1), Text(maximum, maximum, maximum) })
        {
            Assert.IsNotNull(Check(column));
        }
        foreach (var invalid in new[]
        {
            Text(-1), Text(maximum + 1), Text(high: -1), Text(high: maximum + 1), Text(length: -1), Text(length: maximum + 1),
            Text(2, 1), Text(0, 1, 2), Text(5, 6, 1),
            new RuleColumn("input", "Input", RuleValueKind.Boolean, [RulePresetKind.Boolean], minimumUtf8Bytes: 0),
            new RuleColumn("input", "Input", RuleValueKind.String, [RulePresetKind.String], maximumDecimal: 1),
            new RuleColumn("input", "Input", RuleValueKind.Decimal, [RulePresetKind.Decimal], minimumDecimal: 2, maximumDecimal: 1)
        })
        {
            Assert.Throws<ArgumentException>(() => Check(invalid));
        }
    }

    [TestMethod]
    public void MetadataDistinguishesMissingNullWrongKindAndNestedRequiredElements()
    {
        var column = new RuleColumn("name", "Name", RuleValueKind.String, [RulePresetKind.String]);
        var text = new RuleMetadataShape(RuleMetadataKind.String);
        var shape = new RuleMetadataShape(RuleMetadataKind.Object, properties:
        [
            new("name", true, text),
            new("alias", false, text),
            new("rate", true, new(RuleMetadataKind.Number, nullable: true)),
            new("flags", true, new(RuleMetadataKind.Array, element: new(RuleMetadataKind.Boolean))),
            new("comments", false, new(RuleMetadataKind.Array, element: text))
        ]);
        foreach (string valid in new[]
        {
            """{"name":"basic","rate":null,"flags":[]}""",
            """{"name":"other","alias":"a","rate":1.20,"flags":[true,false],"comments":["a","b"]}"""
        })
        {
            using var document = JsonDocument.Parse(valid);
            Assert.IsNotNull(Check(column, shape, document.RootElement));
        }
        foreach (string invalid in new[]
        {
            "null", "[]", "true", "{}",
            """{"name":"a","flags":[]}""",
            """{"name":0,"rate":null,"flags":[]}""",
            """{"name":"a","alias":null,"rate":1,"flags":[]}""",
            """{"name":"a","rate":"1","flags":[]}""",
            """{"name":"a","rate":1,"flags":{}}""",
            """{"name":"a","rate":1,"flags":[false,0]}""",
            """{"name":"a","rate":1,"flags":[true,null]}""",
            """{"name":"a","rate":1,"flags":[],"comments":["a",true]}"""
        })
        {
            using var document = JsonDocument.Parse(invalid);
            Assert.Throws<ArgumentException>(() => Check(column, shape, document.RootElement), invalid);
        }
    }

    [TestMethod]
    public void AmbiguousMetadataAndPresetDeclarationsFailBeforeEvaluation()
    {
        var column = new RuleColumn("name", "Name", RuleValueKind.String, [RulePresetKind.String]);
        var text = new RuleMetadataShape(RuleMetadataKind.String);
        foreach (var invalid in new[]
        {
            new RuleMetadataShape(RuleMetadataKind.Array, nullable: true),
            new RuleMetadataShape(RuleMetadataKind.Number, nullable: true, element: text),
            new RuleMetadataShape(RuleMetadataKind.Object, nullable: true, element: text),
            new RuleMetadataShape(RuleMetadataKind.Object, nullable: true, properties: [new("same", true, text), new("same", false, text)]),
            new RuleMetadataShape(RuleMetadataKind.String, nullable: true, properties: [new("alias", false, text)])
        })
        {
            Assert.Throws<ArgumentException>(() => Check(column, invalid));
        }
        foreach (var invalid in new[]
        {
            new RuleColumn("input", "Input", RuleValueKind.Decimal, [RulePresetKind.Boolean]),
            new RuleColumn("input", "Input", RuleValueKind.Boolean, [RulePresetKind.StringList]),
            new RuleColumn("input", "Input", RuleValueKind.String, [RulePresetKind.String, RulePresetKind.String]),
            new RuleColumn("input", "Input", RuleValueKind.String, [RulePresetKind.Decimal])
        })
        {
            Assert.Throws<ArgumentException>(() => Check(invalid));
        }
    }
}
