using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Exporters;
using CIS.Logging;
using CIS.Logging.MicrosoftLogger;
using Microsoft.Extensions.Logging;

namespace CIS.Benchmarks;

[MemoryDiagnoser]
[JsonExporterAttribute.Full]
public class LoggingIntakeBenchmarks
{
    private const int BatchSize = 128;
    private const int QueueCapacity = 1024;
    private const string Sentinel = "benchmark.hold_consumer";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);
    private static readonly Action<ILogger, int, Exception?> LogOrder = LoggerMessage.Define<int>(
        LogLevel.Information, new EventId(42, "benchmark.order"), "Order {OrderId} accepted");

    private readonly LogEventData _data = new() { EventName = "benchmark.order", Message = "Order 42 accepted" };
    private readonly LogEventData _longData = new() { EventName = "benchmark.order", Message = new string('é', 32_768) };
    private readonly KeyValuePair<string, object?>[] _scope = [new("tenant", "test")];
    private readonly ManualResetEventSlim _consumerEntered = new(false);
    private readonly ManualResetEventSlim _releaseConsumer = new(false);
    private readonly CountingWriter _writer = new();

    private CoreLogRuntime _runtime = null!;
    private CoreLogger _logger = null!;
    private ILoggerFactory? _microsoftFactory;
    private ILogger _microsoftLogger = null!;
    private Func<LogEventData> _factory = null!;
    private LogIncomingSnapshot _before = null!;
    private long _writtenBefore;

    [Params(false, true)]
    public bool Saturated
    {
        get; set;
    }

    [GlobalSetup]
    public void Setup()
    {
        var options = EnvironmentOptions.Logging;
        options.ConsoleLevel = CoreLogLevel.None;
        options.FileLevel = CoreLogLevel.None;
        options.FilePath = null;
        options.QueueCapacity = QueueCapacity;
        options.MaxEntryBytes = 65_536;
        options.ShutdownTimeoutMilliseconds = 30_000;
        options.IncomingInformationScanPercentage = 40;
        options.IncomingCriticalScanPercentage = 70;
        options.IncomingPollIntervalMilliseconds = 1;

        LogWriterRegistration[] writers = [new("benchmark", _writer, CoreLogLevel.Trace)];
        _runtime = Saturated
            ? CoreLogRuntime.Create(new LogProcessingOptions { Filter = HoldOnSentinel }, writers)
            : CoreLogRuntime.Create(writers);

        try
        {
            _logger = _runtime.CreateLogger("Benchmark");
            _factory = () => _data;
            _microsoftFactory = LoggerFactory.Create(builder => builder.AddProvider(new CoreLoggerProvider(_runtime)));
            _microsoftLogger = _microsoftFactory.CreateLogger("Benchmark");

            if (Saturated)
            {
                _ = _logger.Write(CoreLogLevel.Information, new LogEventData { EventName = Sentinel, Message = "hold" });
                if (!_consumerEntered.Wait(Guard))
                {
                    throw new TimeoutException("The incoming consumer did not enter the benchmark gate.");
                }

                for (int index = 0; index < QueueCapacity; index++)
                {
                    _ = _logger.Write(CoreLogLevel.Information, _data);
                }

                LogIncomingSnapshot filled = Incoming();
                if (filled.Waiting != QueueCapacity || filled.Consumed != 1 || filled.Admitted != QueueCapacity + 1)
                {
                    throw new InvalidOperationException("The benchmark could not fill the incoming ring.");
                }
            }
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    [IterationSetup]
    public void BeforeBatch()
    {
        _before = Incoming();
        _writtenBefore = _writer.Written;
        if (_before.Waiting != (Saturated ? QueueCapacity : 0))
        {
            throw new InvalidOperationException("The incoming ring is in the wrong state before the batch.");
        }
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = BatchSize)]
    public void Write()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _ = _logger.Write(CoreLogLevel.Information, _data);
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void WriteLazy()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _ = _logger.WriteLazy(CoreLogLevel.Information, _factory);
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void WriteInterpolated()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _ = _logger.Write(CoreLogLevel.Information, "benchmark.order", $"Order {42} accepted");
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void WriteCritical()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _ = _logger.Write(CoreLogLevel.Critical, _data);
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void WriteLongUnicode()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _ = _logger.Write(CoreLogLevel.Information, _longData);
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void WriteStructuredILogger()
    {
        using IDisposable? scope = _microsoftLogger.BeginScope(_scope);
        for (int index = 0; index < BatchSize; index++)
        {
            LogOrder(_microsoftLogger, 42, null);
        }
    }

    [IterationCleanup]
    public void AfterBatch()
    {
        if (!Saturated && !_runtime.FlushAsync(Guard, CancellationToken.None).GetAwaiter().GetResult().Succeeded)
        {
            throw new InvalidOperationException("The unsaturated benchmark batch failed to flush.");
        }

        LogIncomingSnapshot after = Incoming();
        if (after.Admitted - _before.Admitted != BatchSize || after.Failed != _before.Failed
            || after.RejectedByWriters != _before.RejectedByWriters
            || after.Evicted - _before.Evicted != (Saturated ? BatchSize : 0)
            || after.Waiting != (Saturated ? QueueCapacity : 0)
            || after.Consumed - _before.Consumed != (Saturated ? 0 : BatchSize)
            || _writer.Written - _writtenBefore != (Saturated ? 0 : BatchSize))
        {
            throw new InvalidOperationException("Benchmark batch accounting does not match the selected queue state.");
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_runtime is not { } runtime)
        {
            return;
        }

        _runtime = null!;
        _releaseConsumer.Set();
        _microsoftFactory?.Dispose();
        using var deadline = new CancellationTokenSource(Guard);
        LogStopResult stopped = runtime.StopAsync(CancellationToken.None).WaitAsync(deadline.Token).GetAwaiter().GetResult();
        runtime.Completion.WaitAsync(deadline.Token).GetAwaiter().GetResult();
        _consumerEntered.Dispose();
        _releaseConsumer.Dispose();
        if (stopped.Completion != LogCompletion.Completed)
        {
            throw new InvalidOperationException("The logging benchmark did not complete shutdown.");
        }
    }

    private LogIncomingSnapshot Incoming() => _runtime.GetDiagnostics().Incoming
        ?? throw new InvalidOperationException("The public logging runtime did not create an incoming ring.");

    private bool HoldOnSentinel(LogProcessingEvent record)
    {
        if (record.EventName == Sentinel)
        {
            _consumerEntered.Set();
            if (!_releaseConsumer.Wait(TimeSpan.FromMinutes(5)))
            {
                throw new TimeoutException("The logging benchmark did not release its consumer.");
            }
        }

        return true;
    }

    private sealed class CountingWriter : ILogWriter
    {
        private long _written;

        internal long Written => Volatile.Read(ref _written);

        public ValueTask WriteAsync(string jsonLine, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _written);
            return ValueTask.CompletedTask;
        }

        public ValueTask FlushAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
