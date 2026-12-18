using System.Diagnostics;
using System.Runtime.ExceptionServices;
using CIS.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Infrastructure;

// The current test process never loads the old CIS.Core assembly. The bridge compiles and runs against the archived source.
internal sealed class HistoricalMigrationFixture : IDisposable
{
    private const string Revision = "3bf5973e6f42f1aceed37d063149bdbb8b3874bc";
    private readonly TemporaryDirectory directory = new();
    private string? binary;

    internal async Task BuildAsync()
    {
        string root = await RepositoryRootAsync();
        string archive = Path.Combine(directory.Path, "source.tar");
        string source = Path.Combine(directory.Path, "historical");
        Directory.CreateDirectory(source);
        await CheckedAsync("git", ["archive", "--format=tar", "--output=" + archive, Revision, "implementations/csharp"], root);
        await CheckedAsync("tar", ["-xf", archive, "-C", source], directory.Path);

        string csharp = Path.Combine(source, "implementations", "csharp");
        string core = Path.Combine(csharp, "src", "CIS.Core", "CIS.Core.csproj");
        string coreOutput = Path.Combine(directory.Path, "pinned-core");
        // The pinned package closure is already restored by the repository build. Keep this isolated
        // artifact build independent of live advisory-feed availability.
        await CheckedAsync("dotnet", ["restore", core, "--locked-mode", "-p:NuGetAudit=false"], csharp);
        await CheckedAsync("dotnet", ["build", core, "-c", "Release", "--no-restore", "-o", coreOutput], csharp);

        string relative = Path.Combine("tests", "fixtures", "HistoricalMigration");
        string probeDirectory = Path.Combine(csharp, relative);
        Directory.CreateDirectory(probeDirectory);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "implementations", "csharp", relative)))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".template", StringComparison.Ordinal))
            {
                name = Path.GetFileNameWithoutExtension(name);
            }
            File.Copy(file, Path.Combine(probeDirectory, name));
        }
        string probe = Path.Combine(probeDirectory, "CIS.HistoricalMigrationProbe.csproj");
        string output = Path.Combine(directory.Path, "probe");
        await CheckedAsync("dotnet", ["build", probe, "-c", "Release", "-o", output, "-p:NuGetAudit=false",
            "-p:LegacyCoreBinary=" + Path.Combine(coreOutput, "CIS.Core.dll"),
            "-p:LegacyNpgsqlBinary=" + typeof(NpgsqlConnection).Assembly.Location], csharp);
        binary = Path.Combine(output, "CIS.HistoricalMigrationProbe.dll");
        Assert.IsTrue(File.Exists(binary));
        Console.WriteLine("Historical migration consumer built from CISLIB " + Revision);
    }

    internal async Task RunAsync(string connectionString, params string[] arguments)
    {
        Assert.IsNotNull(binary);
        string input = Path.Combine(directory.Path, Guid.NewGuid().ToString("N") + ".connection");
        await File.WriteAllTextAsync(input, connectionString);
        try
        {
            ProcessResult result = await ProcessRunner.RunAsync("dotnet", [binary, .. arguments], directory.Path,
                TimeSpan.FromSeconds(30), new Dictionary<string, string?> { ["CISLIB_HISTORICAL_CONNECTION_FILE"] = input },
                maximumCapturedBytesPerStream: 8192);
            Assert.AreEqual(0, result.ExitCode, $"Historical consumer {arguments[0]} {arguments[1]} exited with {result.ExitCode}.");
            if (arguments[1] == "watch")
            {
                Console.WriteLine(result.StandardOutput.Trim());
            }
        }
        finally
        {
            File.Delete(input);
        }
    }

    internal async Task<T> RunDuringAsync<T>(string connectionString, Func<Task<T>> work, params string[] arguments)
    {
        string ready = Path.Combine(directory.Path, Guid.NewGuid().ToString("N") + ".ready");
        string stop = Path.Combine(directory.Path, Guid.NewGuid().ToString("N") + ".stop");
        Task actor = RunAsync(connectionString, [.. arguments, ready, stop]);
        Exception? workFailure = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(ready))
            {
                if (actor.IsCompleted)
                {
                    await actor;
                    Assert.Fail("The historical worker stopped before publishing its readiness marker.");
                }
                await Task.Delay(20, timeout.Token);
            }
            DateTimeOffset started = DateTimeOffset.UtcNow;
            long beginning = Stopwatch.GetTimestamp();
            try
            {
                return await work();
            }
            finally
            {
                Console.WriteLine(FormattableString.Invariant(
                    $"HistoricalWatch prepStarted={started:O} prepEnded={DateTimeOffset.UtcNow:O} prepMilliseconds={Stopwatch.GetElapsedTime(beginning).TotalMilliseconds:F1}"));
            }
        }
        catch (Exception error)
        {
            workFailure = error;
            throw;
        }
        finally
        {
            Exception? stopFailure = null;
            try
            {
                await File.WriteAllTextAsync(stop, string.Empty);
            }
            catch (Exception error)
            {
                stopFailure = error;
            }

            Exception? actorFailure = null;
            try
            {
                await actor;
            }
            catch (Exception error)
            {
                if (!ReferenceEquals(error, workFailure))
                {
                    actorFailure = error;
                }
            }

            if (stopFailure is not null || actorFailure is not null)
            {
                Exception[] failures = new[] { workFailure, stopFailure, actorFailure }.OfType<Exception>().ToArray();
                if (failures.Length == 1)
                {
                    ExceptionDispatchInfo.Capture(failures[0]).Throw();
                }
                throw new AggregateException("Migration work and historical actor shutdown reported multiple failures.", failures);
            }
        }
    }

    private static async Task<string> RepositoryRootAsync()
    {
        ProcessResult result = await ProcessRunner.RunAsync("git", ["rev-parse", "--show-toplevel"], AppContext.BaseDirectory, TimeSpan.FromSeconds(15));
        Assert.AreEqual(0, result.ExitCode, "The historical compatibility fixture requires a CISLIB Git checkout with the pinned commit.");
        return result.StandardOutput.Trim();
    }

    private static async Task CheckedAsync(string executable, string[] arguments, string workingDirectory)
    {
        ProcessResult result = await ProcessRunner.RunAsync(executable, arguments, workingDirectory, TimeSpan.FromMinutes(3),
            maximumCapturedBytesPerStream: 32_768, allowTruncatedOutput: true);
        Assert.AreEqual(0, result.ExitCode, $"{executable} {arguments[0]} failed for the pinned historical fixture. {result.StandardOutput}{result.StandardError}");
    }

    public void Dispose() => directory.Dispose();
}
