using System.Text.Json;
using CIS.RuleEngine;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.RuleEngine;

[TestClass]
public sealed class RuleDefinitionBoundaryTests
{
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
