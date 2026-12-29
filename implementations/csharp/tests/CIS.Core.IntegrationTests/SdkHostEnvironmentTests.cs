using System.Text.RegularExpressions;
using CIS.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests;

[TestClass]
[DoNotParallelize]
public sealed class SdkHostEnvironmentTests
{
    private const string Flag = "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH";

    [TestMethod]
    [TestCategory("RequiresHostedRunner")]
    public async Task ThreeFreshSdkHomesUseProtectedFirstRunWithoutCallerOptOut()
    {
        if (Environment.GetEnvironmentVariable("CIS_TEST_RUNNER_ENVIRONMENT") != "github-hosted"
            || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("Exercise unseeded SDK first use only on a disposable hosted runner.");
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        string? previous = Environment.GetEnvironmentVariable(Flag);
        using var root = new TemporaryDirectory();
        File.Copy(Path.Combine(CandidatePackageFixture.Repository(), "implementations/csharp/global.json"),
            Path.Combine(root.Path, "global.json"));
        File.WriteAllText(Path.Combine(root.Path, "Probe.proj"), """
            <Project>
              <Target Name="Check">
                <PropertyGroup>
                  <ChildPolicy>$([System.Environment]::GetEnvironmentVariable('DOTNET_ADD_GLOBAL_TOOLS_TO_PATH'))</ChildPolicy>
                </PropertyGroup>
                <Error Condition="'$(ChildPolicy)' != '0'" Text="SDK PATH registration must be disabled." />
                <Error Condition="'$(DOTNET_CLI_HOME)' != '$(ExpectedHome)'" Text="Unexpected SDK home." />
                <WriteLinesToFile File="$(ExpectedHome)/policy-ok" Lines="protected" Overwrite="true" />
              </Target>
            </Project>
            """);

        try
        {
            // Only this non-parallel test host loses the caller's opt-out. The SDK
            // must receive its own value from ProcessRunner after all overrides.
            Environment.SetEnvironmentVariable(Flag, null, EnvironmentVariableTarget.Process);
            Assert.IsNull(Environment.GetEnvironmentVariable(Flag));
            for (int i = 0; i < 3; i++)
            {
                string home = Path.Combine(root.Path, $"cli-{i}");
                Assert.IsFalse(Directory.Exists(home));
                var environment = new Dictionary<string, string?> { ["DOTNET_CLI_HOME"] = home };
                ProcessResult create = await ProcessRunner.RunAsync("dotnet",
                    ["new", "console", "--no-restore", "-o", $"sample{i}"],
                    root.Path, TimeSpan.FromMinutes(1), environment);
                Assert.AreEqual(0, create.ExitCode, "The SDK template operation failed.");
                Assert.IsTrue(File.Exists(Path.Combine(root.Path, $"sample{i}", "Program.cs")));
                Assert.IsTrue(Directory.Exists(Path.Combine(home, ".dotnet")), "SDK did not initialize the new home.");

                ProcessResult check = await ProcessRunner.RunAsync("dotnet",
                    ["msbuild", "Probe.proj", "-t:Check", $"-p:ExpectedHome={home}", "-nr:false"],
                    root.Path, TimeSpan.FromMinutes(1), environment);
                Assert.AreEqual(0, check.ExitCode, "The SDK did not confirm the requested home and policy.");
                Assert.IsTrue(File.Exists(Path.Combine(home, "policy-ok")));
                Assert.IsNull(Environment.GetEnvironmentVariable(Flag));
                Assert.IsFalse(environment.ContainsKey(Flag));
                Assert.IsTrue(string.Equals(path, Environment.GetEnvironmentVariable("PATH"), StringComparison.Ordinal),
                    "The parent process PATH changed.");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(Flag, previous, EnvironmentVariableTarget.Process);
        }
    }

    [TestMethod]
    public void DirectFixtureLaunchesRequireTheSharedGuard()
    {
        // Source tripwire for the native tests, including inline and instance launches.
        Assert.IsFalse(HasProtectedLaunches("Process.Start(\"dotnet\");"));
        Assert.IsFalse(HasProtectedLaunches("var child = new Process { StartInfo = start };"));
        Assert.IsFalse(HasProtectedLaunches("ProcessStartInfo info = new(\"dotnet\");"));
        Assert.IsFalse(HasProtectedLaunches("ProcessRunner.ProtectToolPath(start); Process.Start(start); Process.Start(other);"));

        string tests = Path.Combine(CandidatePackageFixture.Repository(), "implementations/csharp/tests");
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string file in Directory.EnumerateFiles(tests, "*.cs", options))
        {
            string relative = Path.GetRelativePath(tests, file).Replace('\\', '/');
            if (relative.Split('/').Any(part => part is "bin" or "obj")
                || relative == "CIS.Core.IntegrationTests/SdkHostEnvironmentTests.cs")
            {
                continue;
            }

            Assert.IsTrue(HasProtectedLaunches(File.ReadAllText(file)),
                $"Use ProcessRunner.RunAsync or protect every direct launch in {relative}.");
        }
    }

    private static bool HasProtectedLaunches(string source)
    {
        int guards = Regex.Count(source, @"\bProtectToolPath\s*\(\s*(?!ProcessStartInfo\b)\w+\s*[,)]");
        int launches = Regex.Count(source, @"\bProcess\s*\.\s*Start\s*\(|\bnew\s+(?:System\.Diagnostics\.)?Process\b|\bProcess\s+\w+\s*=\s*new\b");
        int starts = Regex.Count(source, @"\bnew\s+(?:System\.Diagnostics\.)?ProcessStartInfo\b|\bProcessStartInfo\s+\w+\s*=\s*new\b");
        return guards >= launches && guards >= starts;
    }
}
