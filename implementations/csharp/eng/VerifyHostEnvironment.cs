#:property PublishAot=false
#:property SelfContained=false
#:property UseAppHost=false
#:property RuntimeFrameworkVersion=10.0.12
#:property RollForward=Disable
#:property NuGetAudit=false
#:property RestorePackagesWithLockFile=false

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

string[] cases =
[
    "ProcessStreamCaptureTests.DirectSdkLaunchesProtectEmptyAndInheritedEnvironments",
    "ProcessStreamCaptureTests.IsolatedCliHomesKeepSdkPathRegistrationOffAndLeaveParentUnchanged",
    "ProcessStreamCaptureTests.SdkRegistrationCannotBeEnabledByTestOverrides",
    "SdkHostEnvironmentTests.DirectFixtureLaunchesRequireTheSharedGuard",
    "SdkHostEnvironmentTests.ThreeFreshSdkHomesUseProtectedFirstRunWithoutCallerOptOut",
    "RestClient.RestClientPackageConsumerTests.ActualCoreOnlyPackageBuildsPublishesAndExecutesItsPublicRestWorkflow"
];
const string suite = "CIS.Tests.IntegrationTests.";
string filter = string.Join('|', cases.Select(test => "FullyQualifiedName=" + suite + test));
string revision = Environment.GetEnvironmentVariable("GITHUB_SHA") ?? "";
if (revision.Length != 40 || !revision.All(char.IsAsciiHexDigit) || args.Length != 1)
{
    throw new InvalidOperationException("The workflow must supply the checked-out revision and evidence directory.");
}

string evidence = Directory.CreateDirectory(args[0]).FullName;
string results = Directory.CreateTempSubdirectory("cislib-host-results-").FullName;
var start = new ProcessStartInfo("dotnet")
{
    UseShellExecute = false,
    ArgumentList =
    {
        "test", "tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj", "-c", "Release",
        "--no-build", "--no-restore", "--filter", filter, "--logger", "trx;LogFileName=host.trx",
        "--results-directory", results
    }
};
start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "0";

var before = Snapshot();
int exitCode;
try
{
    using Process process = Process.Start(start) ?? throw new InvalidOperationException("Cannot launch the host tests.");
    await process.WaitForExitAsync();
    exitCode = process.ExitCode;
}
finally
{
    var after = Snapshot();
    var report = new
    {
        revision,
        os = Environment.OSVersion.VersionString,
        processPathUnchanged = before.Process == after.Process,
        user = Compare(before.User, after.User),
        machine = Compare(before.Machine, after.Machine)
    };
    string json = JsonSerializer.Serialize(report);
    File.WriteAllText(Path.Combine(evidence, "paths.json"), json);
    Console.WriteLine(json);
    if (before != after)
    {
        throw new InvalidOperationException("Process or persistent PATH changed during the selected tests.");
    }
}

using XmlReader reader = XmlReader.Create(Path.Combine(results, "host.trx"),
    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_194_304 });
XElement run = XElement.Load(reader);
XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
XElement[] rows = run.Element(ns + "Results")!.Elements(ns + "UnitTestResult").ToArray();
XElement summary = run.Element(ns + "ResultSummary")!;
XElement counters = summary.Element(ns + "Counters")!;
string[] expected = cases.Select(test => test.Split('.').Last()).ToArray();
if (exitCode != 0 || run.Name != ns + "TestRun" || (string?)summary.Attribute("outcome") is not ("Completed" or "Passed")
    || new[] { "total", "executed", "passed" }.Any(name => (int?)counters.Attribute(name) != cases.Length)
    || rows.Any(row => (string?)row.Attribute("outcome") != "Passed")
    || !rows.Select(row => (string?)row.Attribute("testName")).Order().SequenceEqual(expected.Order()))
{
    throw new InvalidDataException("Every selected host and RestClient test must run exactly once and pass.");
}

// Keep the native result identifiers and timings. Omit test output, machine names,
// deployment paths, attachments and run configuration from the uploaded TRX.
run.SetAttributeValue("name", revision);
run.Attribute("runUser")?.Remove();
run.Elements().Where(e => e.Name.LocalName is not ("Times" or "Results" or "TestDefinitions" or "TestEntries" or "TestLists" or "ResultSummary")).Remove();
summary.Elements().Where(e => e != counters).Remove();
foreach (XElement row in rows)
{
    row.RemoveNodes();
    row.SetAttributeValue("computerName", "hosted");
    row.Attribute("relativeResultsDirectory")?.Remove();
}

foreach (XElement definition in run.Element(ns + "TestDefinitions")!.Elements(ns + "UnitTest"))
{
    definition.SetAttributeValue("storage", "CIS.Core.IntegrationTests.dll");
    definition.Element(ns + "TestMethod")!.SetAttributeValue("codeBase", "CIS.Core.IntegrationTests.dll");
}

run.Save(Path.Combine(evidence, "host.trx"));
Console.WriteLine($"Passed all {cases.Length} cases including three fresh SDK homes with child policy 0.");

static (string? Process, StoredPath? User, StoredPath? Machine) Snapshot()
{
    string? path = Environment.GetEnvironmentVariable("PATH");
    if (!OperatingSystem.IsWindows())
    {
        return (path, null, null);
    }

    return (path, Read(Registry.CurrentUser, "Environment"),
        Read(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"));
}

[SupportedOSPlatform("windows")]
static StoredPath Read(RegistryKey hive, string subkey)
{
    using RegistryKey key = hive.OpenSubKey(subkey, writable: false)
        ?? throw new InvalidOperationException("Cannot read the required environment key.");
    if (!key.GetValueNames().Contains("Path", StringComparer.OrdinalIgnoreCase))
    {
        return new StoredPath(false, null, null);
    }

    string raw = key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string
        ?? throw new InvalidDataException("The PATH registry value could not be read as a string.");
    return new StoredPath(true, key.GetValueKind("Path").ToString(), raw);
}

static object? Compare(StoredPath? before, StoredPath? after) => before is null ? null : new
{
    before.Present,
    before.Kind,
    unchanged = before == after
};

sealed record StoredPath(bool Present, string? Kind, string? Raw);
