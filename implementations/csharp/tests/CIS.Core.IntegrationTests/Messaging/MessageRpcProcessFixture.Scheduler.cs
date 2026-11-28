using System.Text.Json;
using CIS.TestSupport;
using CIS.Tests.IntegrationTests.RestClient;
using CIS.Tests.MessagingCrashFixture;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

internal sealed partial class MessageRpcProcessFixture
{
    // Reuse the existing exact process custodian; the Management fixture owns its
    // real schemas/provider credentials, so this mode acquires no second service.
    internal static MessageRpcProcessFixture SchedulerProcessOwner() => new();

    internal async Task<string> BuildSchedulerArtifactBAsync()
    {
        string language = System.IO.Path.Combine(CandidatePackageFixture.Repository(), "implementations", "csharp");
        string project = System.IO.Path.Combine(language, "tests", "CIS.Core.IntegrationTests", "Messaging", "CrashHost", "CrashHost.csproj");
        (string host, string sdk, string runtime) = SchedulerBuildToolchain(language);
        string output = Directory.CreateDirectory(System.IO.Path.Combine(Path, "artifact-B")).FullName;
        ProcessResult build = await ProcessRunner.RunAsync(host,
            ["exec", "--fx-version", runtime, "--roll-forward", "Disable", sdk, "build", project,
                "-c", "Release", "--no-restore", "--disable-build-servers", "-m:1", "-nr:false",
                "-p:UseSharedCompilation=false", "-p:SchedulerFixtureArtifact=B",
                "-p:OutputPath=" + output + System.IO.Path.DirectorySeparatorChar, "--nologo"],
            language, TimeSpan.FromSeconds(90), maximumCapturedBytesPerStream: 65_536);
        Assert.AreEqual(0, build.ExitCode, build.StandardError + build.StandardOutput);
        Assert.IsTrue(build.OutputDrained && !build.CaptureTruncated);
        string binary = System.IO.Path.Combine(output, "CIS.Messaging.RpcCrashFixture.dll");
        Assert.IsTrue(File.Exists(binary));
        Assert.AreNotEqual(CandidatePackageFixture.Hash(Binary), CandidatePackageFixture.Hash(binary),
            "A/B are genuinely different compiled existing-fixture artifacts, never a relabelled or copied original.");
        return binary;
    }

    private static (string Host, string Sdk, string Runtime) SchedulerBuildToolchain(string language)
    {
        using JsonDocument global = JsonDocument.Parse(File.ReadAllBytes(System.IO.Path.Combine(language, "global.json")));
        JsonElement sdkPolicy = global.RootElement.GetProperty("sdk");
        string sdkVersion = sdkPolicy.GetProperty("version").GetString()!;
        Assert.AreEqual("disable", sdkPolicy.GetProperty("rollForward").GetString(), "The fixture requires the repository's exact SDK selection.");
        Assert.IsFalse(sdkPolicy.GetProperty("allowPrerelease").GetBoolean());

        using JsonDocument policy = JsonDocument.Parse(File.ReadAllBytes(System.IO.Path.Combine(language, "eng", "toolchain.json")));
        string runtimeVersion = policy.RootElement.GetProperty("targetRuntime").GetString()!;
        Assert.AreEqual(sdkVersion, policy.RootElement.GetProperty("sdk").GetString());
        var selectedRuntime = new DirectoryInfo(System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!);
        Assert.AreEqual(runtimeVersion, selectedRuntime.Name, "Build B through the actual pinned test-host runtime installation.");
        Assert.AreEqual("Microsoft.NETCore.App", selectedRuntime.Parent?.Name);
        DirectoryInfo? selectedRoot = selectedRuntime.Parent?.Parent?.Parent;
        Assert.IsNotNull(selectedRoot);

        string host = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
            ?? System.IO.Path.Combine(selectedRoot.FullName, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        Assert.IsTrue(System.IO.Path.IsPathFullyQualified(host) && File.Exists(host), "The selected .NET host must be an existing absolute executable.");
        // The executing shared framework identifies the actual installation even
        // when the selected native host is reached through a platform symlink.
        string sdk = System.IO.Path.Combine(selectedRoot.FullName, "sdk", sdkVersion, "dotnet.dll");
        Assert.IsTrue(File.Exists(sdk), "The selected .NET installation must contain the repository's pinned SDK.");
        return (host, sdk, runtimeVersion);
    }

    internal async Task<RpcChild> StartSchedulerAsync(SchedulerProcessInput input, string binary,
        IReadOnlyDictionary<string, string?> environment)
    {
        if (children.Count >= 8)
        {
            throw new InvalidOperationException("This case permits at most eight owned child entries.");
        }
        string descriptor = System.IO.Path.Combine(Path, "scheduler-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllBytesAsync(descriptor, JsonSerializer.SerializeToUtf8Bytes(input));
        var child = new RpcChild(new CrashDescriptor
        {
            Mode = "coord-scheduler",
            MarkerPath = input.MarkerPath,
            ResultPath = input.ResultPath,
            CancelPath = input.StopPath
        });
        child.Execution = ProcessRunner.RunAsync("dotnet", ["exec", "--fx-version", "10.0.12", "--roll-forward", "Disable",
            binary, "scheduler-native", descriptor], Path, TimeSpan.FromSeconds(110), environment,
            maximumCapturedBytesPerStream: 65_536, cancellationToken: child.Cancellation.Token);
        children.Add(child);
        return child;
    }

    internal static async Task<SchedulerProcessResult> SchedulerReportAsync(RpcChild child)
    {
        ProcessResult result = await child.Execution;
        Assert.AreEqual(0, result.ExitCode, result.StandardError + result.StandardOutput);
        Assert.IsTrue(result.OutputDrained && !result.CaptureTruncated);
        return JsonSerializer.Deserialize<SchedulerProcessResult>(await File.ReadAllBytesAsync(child.Descriptor.ResultPath))!;
    }
}
