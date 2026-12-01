using System.Diagnostics.Metrics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters;
using CIS.Metrics;

namespace CIS.Benchmarks;

[MemoryDiagnoser]
[JsonExporterAttribute.Full]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class MetricsLabelOptimizationBenchmarks
{
    private const int BatchSize = 16_384;
    private const string CounterName = "app.benchmark.events";
    private const string HistogramName = "app.benchmark.size";
    private static readonly string[] BucketBounds = ["1", "4", "16", "64", "+Inf"];

    private MetricsBenchmarkHost? _host;
    private ICounter _counter = null!;
    private IHistogram _histogram = null!;
    private Counter<long> _nativeCounter = null!;
    private Histogram<double> _nativeHistogram = null!;
    private MetricDimensions _dimensions;
    private KeyValuePair<string, object?>[] _validatedTags = [];
    private bool _ready;

    [Params(MetricsRecordingMode.OpenTelemetry, MetricsRecordingMode.OpenTelemetryWithScrapes)]
    public MetricsRecordingMode Collection
    {
        get; set;
    }

    [Params(0, 3)]
    public int Labels
    {
        get; set;
    }

    [GlobalSetup]
    public async Task Setup()
    {
        _dimensions = Labels == 0 ? default : new(("operation", "write"), ("outcome", "success"), ("kind", "synthetic"));
        string[] allowedKeys = _dimensions.Values.Select(pair => pair.Key).ToArray();

        MetricsBenchmarkHost host = await MetricsBenchmarkHost.CreateAsync(Collection).ConfigureAwait(false);
        _host = host;
        try
        {
            _counter = host.Metrics.CreateCounter(new(CounterName, allowedDimensionKeys: allowedKeys));
            _histogram = host.Metrics.CreateHistogram(new(HistogramName, allowedDimensionKeys: allowedKeys, histogramBounds: [1, 4, 16, 64]));
            _nativeCounter = host.GetInstrument<Counter<long>>(CounterName);
            _nativeHistogram = host.GetInstrument<Histogram<double>>(HistogramName);

            _counter.Add(1, _dimensions);
            _histogram.Record(4, _dimensions);
            string publicScrape = await host.ReadScrapeAsync().ConfigureAwait(false);

            // These fixed values already passed CIS validation and reached both instruments.
            _validatedTags = _dimensions.Values.Select(pair => new KeyValuePair<string, object?>(pair.Key, pair.Value)).ToArray();
            AddWithPrevalidatedTags();
            RecordWithPrevalidatedTags();
            string combinedScrape = await host.ReadScrapeAsync().ConfigureAwait(false);
            VerifyScrapes(publicScrape, combinedScrape);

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
    [BenchmarkCategory("Counter")]
    public void CounterCis()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _counter.Add(1, _dimensions);
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    [BenchmarkCategory("Counter")]
    public void CounterPrevalidated()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            AddWithPrevalidatedTags();
        }
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = BatchSize)]
    [BenchmarkCategory("Histogram")]
    public void HistogramCis()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            _histogram.Record(4, _dimensions);
        }
    }

    [Benchmark(OperationsPerInvoke = BatchSize)]
    [BenchmarkCategory("Histogram")]
    public void HistogramPrevalidated()
    {
        for (int index = 0; index < BatchSize; index++)
        {
            RecordWithPrevalidatedTags();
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
        await host.DisposeAsync().ConfigureAwait(false);

        if (_ready)
        {
            host.VerifyScrapeOverlap();
        }
    }

    private void AddWithPrevalidatedTags()
    {
        if (_nativeCounter.Enabled)
        {
            _nativeCounter.Add(1, _validatedTags);
        }
    }

    private void RecordWithPrevalidatedTags()
    {
        if (_nativeHistogram.Enabled)
        {
            _nativeHistogram.Record(4, _validatedTags);
        }
    }

    private void VerifyScrapes(string publicScrape, string combinedScrape)
    {
        string[] first = publicScrape.Split('\n');
        string[] second = combinedScrape.Split('\n');
        VerifySeries(first, second, "app_benchmark_events_total", 1);
        VerifySeries(first, second, "app_benchmark_size_count", 1);
        VerifySeries(first, second, "app_benchmark_size_sum", 4);
        foreach (string bound in BucketBounds)
        {
            VerifySeries(first, second, "app_benchmark_size_bucket", bound == "1" ? 0 : 1, bound);
        }
    }

    private void VerifySeries(string[] first, string[] second, string name, int expected, string? bound = null)
    {
        string prefix = name + "{";
        string? bucketLabel = bound is null ? null : $"le=\"{bound}\"";
        bool IsSample(string line) => line.StartsWith(prefix, StringComparison.Ordinal)
            && (bucketLabel is null || line.Contains(bucketLabel, StringComparison.Ordinal));

        string original = first.Single(IsSample);
        string combined = second.Single(IsSample);
        int originalValue = original.LastIndexOf(' ') + 1;
        int combinedValue = combined.LastIndexOf(' ') + 1;
        if (!original.AsSpan(0, originalValue).SequenceEqual(combined.AsSpan(0, combinedValue))
            || double.Parse(original.AsSpan(originalValue), CultureInfo.InvariantCulture) != expected
            || double.Parse(combined.AsSpan(combinedValue), CultureInfo.InvariantCulture) != 2 * expected
            || _dimensions.Values.Any(label => !original.Contains($"{label.Key}=\"{label.Value}\"", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"The prevalidated path did not update the original {name} series as expected.");
        }
    }
}
