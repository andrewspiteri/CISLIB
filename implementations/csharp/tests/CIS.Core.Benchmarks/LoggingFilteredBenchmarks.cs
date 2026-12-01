using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Exporters;
using CIS.Logging;

namespace CIS.Benchmarks;

[MemoryDiagnoser]
[JsonExporterAttribute.Full]
public class LoggingFilteredBenchmarks
{
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(30);

    private readonly LogEventData data = new()
    {
        EventName = "benchmark.item.received",
        Message = "Item 42 received."
    };

    private readonly int itemId = 42;

    private CoreLogRuntime? runtime;
    private CoreLogger logger = null!;
    private Func<LogEventData> factory = null!;
    private bool factoryInvoked;

    [GlobalSetup]
    public void Setup()
    {
        LoggingOptions options = EnvironmentOptions.Logging;
        CoreLogLevel? previousConsoleLevel = options.ConsoleLevel;
        CoreLogLevel? previousFileLevel = options.FileLevel;
        string? previousFilePath = options.FilePath;
        CoreLogRuntime created;
        try
        {
            options.ConsoleLevel = CoreLogLevel.None;
            options.FileLevel = CoreLogLevel.None;
            options.FilePath = null;
            created = CoreLogRuntime.Create();
        }
        finally
        {
            options.ConsoleLevel = previousConsoleLevel;
            options.FileLevel = previousFileLevel;
            options.FilePath = previousFilePath;
        }

        runtime = created;
        try
        {
            logger = created.CreateLogger("Benchmark.Logging.Filtered");
            factoryInvoked = false;
            factory = UnexpectedFactory;

            if (IsEnabled())
            {
                throw new InvalidOperationException("The filtered benchmark runtime has enabled logging.");
            }

            RequireFiltered(Write(), nameof(Write));
            RequireFiltered(WriteLazy(), nameof(WriteLazy));
            RequireFiltered(WriteInterpolated(), nameof(WriteInterpolated));
        }
        catch
        {
            StopRuntime();
            throw;
        }
    }

    [Benchmark]
    public bool IsEnabled() => logger.IsEnabled(CoreLogLevel.Information);

    [Benchmark]
    public LogWriteResult Write() => logger.Write(CoreLogLevel.Information, data);

    [Benchmark]
    public LogWriteResult WriteLazy() => logger.WriteLazy(CoreLogLevel.Information, factory);

    [Benchmark]
    public LogWriteResult WriteInterpolated() => logger.Write(CoreLogLevel.Information, $"Item {itemId} received.");

    [GlobalCleanup]
    public void Cleanup()
    {
        StopRuntime();

        if (factoryInvoked)
        {
            throw new InvalidOperationException("The filtered runtime invoked the lazy benchmark factory.");
        }
    }

    private void StopRuntime()
    {
        if (runtime is not { } current)
        {
            return;
        }

        runtime = null;
        using var deadline = new CancellationTokenSource(CleanupTimeout);
        LogStopResult stopped = current.StopAsync(CancellationToken.None).WaitAsync(deadline.Token).GetAwaiter().GetResult();
        current.Completion.WaitAsync(deadline.Token).GetAwaiter().GetResult();
        if (!stopped.Succeeded)
        {
            throw new InvalidOperationException("The filtered benchmark runtime did not shut down successfully.");
        }
    }

    private LogEventData UnexpectedFactory()
    {
        factoryInvoked = true;
        throw new InvalidOperationException("The filtered runtime must not build a lazy event.");
    }

    private static void RequireFiltered(LogWriteResult result, string method)
    {
        if (result.Outcome != LogWriteOutcome.Filtered || result.IncomingSequence is not null)
        {
            throw new InvalidOperationException($"{method} must filter the event before incoming admission.");
        }
    }
}
