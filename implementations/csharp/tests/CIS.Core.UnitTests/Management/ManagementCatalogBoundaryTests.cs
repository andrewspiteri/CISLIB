using CIS.Management;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementCatalogBoundaryTests
{
    [TestMethod]
    public void FrozenDescriptionsPreserveEscapedMemberNamesAndDetachNestedValues()
    {
        string[] names = ["blue", "Blue"];
        var text = new ManagementConfigurationShape("string", false, AllowedValues: names);
        var map = new ManagementConfigurationShape("dictionary", true, Element: new("array", false, Element: text));
        var root = new ManagementConfigurationShape("object", false,
            [new("items/a~b", true, map), new("number", false, new("number", false)),
                new("count", false, new("integer", true)), new("enabled", true, new("boolean", false))]);
        var snapshot = ManagementCatalogValidation.Freeze(root);
        names[0] = "red";
        var selected = ManagementCatalogValidation.Resolve(snapshot, "/items~1a~0b");
        Assert.AreEqual("dictionary", selected.Kind);
        Assert.IsTrue(selected.Nullable);
        Assert.AreEqual("array", selected.Element!.Kind);
        CollectionAssert.AreEqual(new[] { "blue", "Blue" }, selected.Element.Element!.AllowedValues!.ToArray());
        foreach (string path in new[] { "count", "/count/nested", "/bad~", "/bad~2", "/unknown", "/Count" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => ManagementCatalogValidation.Resolve(snapshot, path));
        }
    }

    [TestMethod]
    public void CatalogRejectsConflictingDeclarationsAndOversizedTrees()
    {
        var item = new ManagementConfigurationShape("string", false);
        var member = new ManagementConfigurationMember("field", false, item);
        foreach (var invalid in new ManagementConfigurationShape[]
        {
            new("object", false), new("object", false, [member, member]), new("object", false, [member], item),
            new("object", false, [member], AllowedValues: ["x"]), new("array", false),
            new("array", false, [member], item), new("dictionary", false, Element: item, AllowedValues: ["x"]),
            new("boolean", false, AllowedValues: ["x"]), new("text", false), item with { Members = [member] },
            item with { Element = item }, item with { AllowedValues = [] }, item with { AllowedValues = ["x", "x"] },
            item with { AllowedValues = new string[257] }, item with { AllowedValues = [null!] }
        })
        {
            Assert.ThrowsExactly<ArgumentException>(() => ManagementCatalogValidation.Freeze(invalid));
        }

        var tree = item;
        for (int level = 1; level < ManagementCapabilityLimits.MaximumDepth; level++)
        {
            tree = new("array", false, Element: tree);
        }
        Assert.AreEqual("array", ManagementCatalogValidation.Freeze(tree).Kind);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementCatalogValidation.Freeze(new("array", false, Element: tree)));

        ManagementConfigurationShape Group(int count) => new("object", false,
            Enumerable.Range(1, count).Select(i => new ManagementConfigurationMember($"field{i}", false, item)).ToArray());
        var large = Group(256);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementCatalogValidation.Freeze(
            new("object", false, [new("one", false, large), new("two", false, large), new("three", false, large), new("four", false, large)])));
    }

    [TestMethod]
    public void ParticipationNeedsAnExactRegistrationAndTwoValidInstants()
    {
        var key = new ManagementCapabilityKey("owner", "job", "orders", "refresh", "1");
        const string registration = "6361576c-2485-4d60-a478-027274ebbce6";
        const string at = "2026-12-01T04:05:06.0000000Z";
        foreach (var (id, observed, received) in new[] { ("bad", at, at), (registration, "bad", at), (registration, at, "bad") })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new ManagementCapabilityParticipation(key, id, "1", observed, received, "available"));
        }

        var future = new ManagementCapabilityParticipation(key, registration, "1", at, at, "stand_by-v2.0");
        Assert.AreEqual(new ManagementKnownValue("stand_by-v2.0", false), future.KnownAvailability);
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementCapabilityParticipation(key, registration, "1", at, at, "stand/by"));
    }
}
