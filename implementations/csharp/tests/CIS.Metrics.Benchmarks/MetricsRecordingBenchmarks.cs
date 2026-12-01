using System.Diagnostics.Metrics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Exporters;
using CIS.Metrics;
using ITimer = CIS.Metrics.ITimer;

namespace CIS.Benchmarks;

public enum MetricLabelProfile
{
    None,
    OneReused,
    ThreeReused,
    ThreeConstructed
}

[MemoryDiagnoser]
[JsonExporterAttribute.Full]
public class MetricsRecordingBenchmarks
{
    private const int BatchSize = 16_384;
    private const string CounterName = "app.benchmark.events";
    private const string HistogramName = "app.benchmark.size";
    private const string TimerName = "app.benchmark.duration";

    private MetricsBenchmarkHost? _host;
    private MeterListener? _listener;
    private ICounter _counter = null!;
    private IHistogram _histogram = null!;
    private ITimer _timer = null!;
    private MetricDimensions _reusedDimensions;
    private bool _ready;

    [ParamsAllValues]
    public MetricsRecordingMode Collection
    {
        get; set;
    }

    [ParamsAllValues]
    public MetricLabelProfile Labels
    {
        get; set;
    }

    [GlobalSetup]
    public async Task Setup()
    {
        string[] allowedKeys = Labels switch
        {
            MetricLabelProfile.None => [],
            MetricLabelProfile.OneReused => ["operation"],
            _ => ["operation", "outcome", "kind"]
        };
        _reusedDimensions = Labels switch
        {
            MetricLabelProfile.None => default,
            MetricLabelProfile.OneReused => new(("operation", "write")),
            _ => ThreeDimensions()
        };

        MetricsBenchmarkHost host = await MetricsBenchmarkHost.CreateAsync(Collection).ConfigureAwait(false);
        _host = host;
        try
        {
            if (Collection is MetricsRecordingMode.NoListener or MetricsRecordingMode.MeterListener)
            {
                CreateAndVerifyMeterInstruments(host.Metrics, host.Meter!, allowedKeys);
            }
            else
            {
                CreateInstruments(host.Metrics, allowedKeys);
                if (Collection is MetricsRecordingMode.OpenTelemetry or MetricsRecordingMode.OpenTelemetryWithScrapes)
                {
                    RecordValidationSamples();
                    string scrape = await host.ReadScrapeAsync().ConfigureAwait(false);
                    VerifyScrape(scrape);
                }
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

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void CounterAdd()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _counter.Add(1, Dimensions());
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void HistogramRecord()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _histogram.Record(4, Dimensions());
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void TimerStartDispose()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            using ITimingScope timing = _timer.Start(Dimensions());
        }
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
        _listener?.Dispose();
        await host.DisposeAsync().ConfigureAwait(false);

        if (_ready)
        {
            host.VerifyScrapeOverlap();
        }
    }

    private MetricDimensions Dimensions() => Labels == MetricLabelProfile.ThreeConstructed ? ThreeDimensions() : _reusedDimensions;

    private static MetricDimensions ThreeDimensions() => new(("operation", "write"), ("outcome", "success"), ("kind", "synthetic"));

    private void CreateInstruments(IMetrics metrics, string[] allowedKeys)
    {
        _counter = metrics.CreateCounter(new(CounterName, allowedDimensionKeys: allowedKeys));
        _histogram = metrics.CreateHistogram(new(HistogramName, allowedDimensionKeys: allowedKeys, histogramBounds: [1, 4, 16, 64]));
        _timer = metrics.CreateTimer(new(TimerName, MetricUnit.Seconds, allowedDimensionKeys: allowedKeys));
    }

    private void CreateAndVerifyMeterInstruments(IMetrics metrics, Meter meter, string[] allowedKeys)
    {
        bool enable = Collection == MetricsRecordingMode.MeterListener;
        var published = new List<Instrument>();
        IReadOnlyList<KeyValuePair<string, string>> expected = _reusedDimensions.Values;
        int counters = 0;
        int histograms = 0;
        int timers = 0;
        var listener = new MeterListener();
        _listener = listener;
        listener.InstrumentPublished = (instrument, observer) =>
        {
            if (ReferenceEquals(instrument.Meter, meter) && instrument.Name is CounterName or HistogramName or TimerName)
            {
                published.Add(instrument);
                if (enable)
                {
                    observer.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (instrument.Name == CounterName && value == 1 && MatchesLabels(tags, expected))
            {
                counters++;
            }
        });
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (!MatchesLabels(tags, expected))
            {
                return;
            }
            if (instrument.Name == HistogramName && value == 4)
            {
                histograms++;
            }
            if (instrument.Name == TimerName && double.IsFinite(value) && value >= 0)
            {
                timers++;
            }
        });
        listener.Start();
        CreateInstruments(metrics, allowedKeys);
        RecordValidationSamples();

        int expectedCount = enable ? 1 : 0;
        if (published.Count != 3 || published.Any(instrument => instrument.Enabled != enable)
            || counters != expectedCount || histograms != expectedCount || timers != expectedCount)
        {
            throw new InvalidOperationException("The benchmark instruments do not match the selected listener mode.");
        }

        if (enable)
        {
            listener.SetMeasurementEventCallback<long>(static (_, _, _, _) => { });
            listener.SetMeasurementEventCallback<double>(static (_, _, _, _) => { });
        }
        else
        {
            listener.Dispose();
            _listener = null;
        }
    }

    private void RecordValidationSamples()
    {
        _counter.Add(1, Dimensions());
        _histogram.Record(4, Dimensions());
        using ITimingScope timing = _timer.Start(Dimensions());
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
        string[] samples = scrape.Split('\n');
        foreach (string name in new[] { "app_benchmark_events_total", "app_benchmark_size_count", "app_benchmark_duration_seconds_count" })
        {
            string prefix = name + "{";
            string sample = samples.Single(line => line.StartsWith(prefix, StringComparison.Ordinal));
            if (double.Parse(sample.AsSpan(sample.LastIndexOf(' ') + 1), CultureInfo.InvariantCulture) != 1
                || _reusedDimensions.Values.Any(label => !sample.Contains($"{label.Key}=\"{label.Value}\"", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"Unexpected benchmark sample for {name}.");
            }
        }
    }
}
