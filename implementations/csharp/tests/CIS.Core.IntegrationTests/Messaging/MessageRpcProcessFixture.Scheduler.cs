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
        string project = System.IO.Path.Combine(CandidatePackageFixture.Repository(),
            "implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/CrashHost/CrashHost.csproj");
        string output = Directory.CreateDirectory(System.IO.Path.Combine(Path, "artifact-B")).FullName;
        ProcessResult build = await ProcessRunner.RunAsync("dotnet",
            ["exec", "--fx-version", "10.0.12", "C:/Program Files/dotnet/sdk/10.0.401/dotnet.dll", "build", project,
                "-c", "Release", "--no-restore", "--disable-build-servers", "-m:1", "-nr:false",
                "-p:UseSharedCompilation=false", "-p:SchedulerFixtureArtifact=B",
                "-p:OutputPath=" + output + System.IO.Path.DirectorySeparatorChar, "--nologo"],
            CandidatePackageFixture.Repository(), TimeSpan.FromSeconds(90), maximumCapturedBytesPerStream: 65_536);
        Assert.AreEqual(0, build.ExitCode, build.StandardError + build.StandardOutput);
        Assert.IsTrue(build.OutputDrained && !build.CaptureTruncated);
        string binary = System.IO.Path.Combine(output, "CIS.Messaging.RpcCrashFixture.dll");
        Assert.IsTrue(File.Exists(binary));
        Assert.AreNotEqual(CandidatePackageFixture.Hash(Binary), CandidatePackageFixture.Hash(binary),
            "A/B are genuinely different compiled existing-fixture artifacts, never a relabelled or copied original.");
        return binary;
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
