using Microsoft.VisualStudio.TestTools.UnitTesting;

#if CIS_MUTATION_TESTS
[assembly: DoNotParallelize]
#else
[assembly: Parallelize(Workers = 4, Scope = ExecutionScope.MethodLevel)]
#endif

namespace CIS.Tests;

[TestClass]
public sealed class TestAssemblySetup
{
    [AssemblyInitialize]
    public static void Initialize(TestContext context)
    {
        // Fixture builds must not retain compiler servers or reusable MSBuild nodes.
        Environment.SetEnvironmentVariable("UseSharedCompilation", "false");
        Environment.SetEnvironmentVariable("MSBUILDDISABLENODEREUSE", "1");
#if CIS_MUTATION_TESTS
        // Stryker launches VSTest directly. Only the integration project embeds its service identity.
        using var settings = typeof(TestAssemblySetup).Assembly.GetManifestResourceStream("CIS.Tests.Integration.runsettings");
        if (settings is not null)
        {
            var environment = System.Xml.Linq.XElement.Load(settings)
                .Element("RunConfiguration")?.Element("EnvironmentVariables");
            foreach (string name in new[] { "CORE_SERVICE_NAME", "CORE_ENVIRONMENT" })
            {
                string? value = environment?.Element(name)?.Value;
                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new InvalidOperationException($"Missing integration test setting '{name}'.");
                }

                Environment.SetEnvironmentVariable(name, value);
            }
        }
#endif
    }
}
