using System.Diagnostics.Metrics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Exporters;
using CIS.Metrics;
using ITimer = CIS.Metrics.ITimer;

namespace CIS.Benchmarks;

[MemoryDiagnoser]
[JsonExporterAttribute.Full]
public class MetricsTimerOptimizationBenchmarks
{
    private const int BatchSize = 16_384;
    private const string TimerName = "app.benchmark.timer.scope.duration";
    private const string ScrapeCountName = "app_benchmark_timer_scope_duration_seconds_count";
    private static readonly TimeProvider Clock = TimeProvider.System;

    private MetricsBenchmarkHost? _host;
    private ITimer _timer = null!;
    private Histogram<double>? _instrument;
    private MetricDimensions _dimensions;
    private bool _ready;

    [Params(MetricsRecordingMode.Disabled, MetricsRecordingMode.OpenTelemetry, MetricsRecordingMode.OpenTelemetryWithScrapes)]
    public MetricsRecordingMode Collection
    {
        get; set;
    }

    [Params(MetricLabelProfile.None, MetricLabelProfile.ThreeReused)]
    public MetricLabelProfile Labels
    {
        get; set;
    }

    [GlobalSetup]
    public async Task Setup()
    {
        string[] allowedKeys = Labels == MetricLabelProfile.None ? [] : ["operation", "outcome", "kind"];
        _dimensions = Labels == MetricLabelProfile.None
            ? default
            : new(("operation", "write"), ("outcome", "success"), ("kind", "synthetic"));

        MetricsBenchmarkHost host = await MetricsBenchmarkHost.CreateAsync(Collection).ConfigureAwait(false);
        _host = host;
        try
        {
            _timer = host.Metrics.CreateTimer(new(TimerName, MetricUnit.Seconds, allowedDimensionKeys: allowedKeys));
            if (Collection != MetricsRecordingMode.Disabled)
            {
                _instrument = host.GetInstrument<Histogram<double>>(TimerName);
                if (!_instrument.Enabled)
                {
                    throw new InvalidOperationException("The timer benchmark requires an active native histogram.");
                }
            }

            VerifyRecording();
            if (_instrument is not null)
            {
                VerifyScrape(await host.ReadScrapeAsync().ConfigureAwait(false));
            }
            if (Collection == MetricsRecordingMode.OpenTelemetryWithScrapes)
            {
                await host.StartScrapingAsync().ConfigureAwait(false);
            }
            _ready = true;
        }
        catch
        {
            await Cleanup().ConfigureAwait(false);
            throw;
        }
    }

    [IterationSetup]
    public void BeforeBatch() => _host!.BeforeBatch();

    [Benchmark(Baseline = true, OperationsPerInvoke = BatchSize)]
    public double CurrentScope()
    {
        double result = 0;
        for (int index = 0; index < BatchSize; index++)
        {
            using ITimingScope timing = _timer.Start(_dimensions);
            result += timing.Stop();
        }
        return result;
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public double ReuseDimensionsScope()
    {
        double result = 0;
        for (int index = 0; index < BatchSize; index++)
        {
            using ReusedDimensionsScope timing = StartReusedDimensionsScope();
            result += timing.Stop();
        }
        return result;
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public double RecordElapsedDirectly()
    {
        // This is the single-completion floor, without a reusable timing scope.
        double result = 0;
        for (int index = 0; index < BatchSize; index++)
        {
            result += RecordOneElapsed();
        }
        return result;
    }

    [IterationCleanup]
    public void AfterBatch() => _host!.AfterBatch();

    [GlobalCleanup]
    public async Task Cleanup()
    {
        if (_host is not { } host)
        {
            return;
        }

        _host = null;
        await host.DisposeAsync().ConfigureAwait(false);
        if (_ready)
        {
            host.VerifyScrapeOverlap();
        }
    }

    private ReusedDimensionsScope StartReusedDimensionsScope()
        => new(_instrument?.Enabled == true ? _timer : null, _dimensions);

    private double RecordOneElapsed()
    {
        long start = Clock.GetTimestamp();
        double elapsed = Clock.GetElapsedTime(start, Clock.GetTimestamp()).TotalSeconds;
        _timer.Record(elapsed, _dimensions);
        return elapsed;
    }

    private void VerifyRecording()
    {
        using MeterListener? listener = _instrument is null ? null : new();
        int observations = 0;
        double observedElapsed = double.NaN;
        bool matchingLabels = true;
        IReadOnlyList<KeyValuePair<string, string>> expected = _dimensions.Values;
        if (listener is not null)
        {
            listener.InstrumentPublished = (instrument, observer) =>
            {
                if (ReferenceEquals(instrument, _instrument))
                {
                    observer.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
            {
                observations++;
                observedElapsed = value;
                matchingLabels &= MatchesLabels(tags, expected);
            });
            listener.Start();
        }

        double elapsed;
        using (ITimingScope timing = _timer.Start(_dimensions))
        {
            elapsed = timing.Stop();
            RequireSameElapsed(elapsed, timing.Stop());
        }
        VerifyOneMoreObservation(1, elapsed);

        using (ReusedDimensionsScope timing = StartReusedDimensionsScope())
        {
            elapsed = timing.Stop();
            RequireSameElapsed(elapsed, timing.Stop());
        }
        VerifyOneMoreObservation(2, elapsed);
        VerifyOneMoreObservation(3, RecordOneElapsed());

        void VerifyOneMoreObservation(int expectedCount, double value)
        {
            if (!double.IsFinite(value) || value < 0 || _instrument is not null &&
                (observations != expectedCount || observedElapsed != value || !matchingLabels))
            {
                throw new InvalidOperationException("Each timer implementation must record exactly one matching monotonic duration.");
            }
        }
    }

    private static void RequireSameElapsed(double first, double repeated)
    {
        if (first != repeated)
        {
            throw new InvalidOperationException("Repeated timer completion changed the first elapsed duration.");
        }
    }

    private static bool MatchesLabels(ReadOnlySpan<KeyValuePair<string, object?>> tags, IReadOnlyList<KeyValuePair<string, string>> expected)
    {
        if (tags.Length != expected.Count)
        {
            return false;
        }
        for (int index = 0; index < tags.Length; index++)
        {
            if (tags[index].Key != expected[index].Key || !Equals(tags[index].Value, expected[index].Value))
            {
                return false;
            }
        }
        return true;
    }

    private void VerifyScrape(string scrape)
    {
        string sample = scrape.Split('\n').Single(line => line.StartsWith(ScrapeCountName + "{", StringComparison.Ordinal));
        if (double.Parse(sample.AsSpan(sample.LastIndexOf(' ') + 1), CultureInfo.InvariantCulture) != 3
            || _dimensions.Values.Any(label => !sample.Contains($"{label.Key}=\"{label.Value}\"", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("The timer benchmark scrape did not contain the three validated recordings.");
        }
    }

    // Benchmark-only fixed valid labels and no completion dimensions. It retains the private lock and snapshots
    // whether recording is enabled, but skips production's arbitrary initial-dimension validation at Start.
    private sealed class ReusedDimensionsScope(ITimer? timer, MetricDimensions dimensions) : IDisposable
    {
        private readonly object _gate = new();
        private readonly long _started = Clock.GetTimestamp();
        private bool _completed;
        private double _elapsed;

        internal double Stop()
        {
            lock (_gate)
            {
                if (!_completed)
                {
                    _completed = true;
                    _elapsed = Clock.GetElapsedTime(_started, Clock.GetTimestamp()).TotalSeconds;
                    timer?.Record(_elapsed, dimensions);
                }
                return _elapsed;
            }
        }

        public void Dispose() => _ = Stop();
    }
}
