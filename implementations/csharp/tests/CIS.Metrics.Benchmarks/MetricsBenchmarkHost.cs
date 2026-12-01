using System.Diagnostics.Metrics;
using CIS.Metrics;
using CIS.Metrics.OpenTelemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CIS.Benchmarks;

public enum MetricsRecordingMode
{
    Disabled,
    NoListener,
    MeterListener,
    OpenTelemetry,
    OpenTelemetryWithScrapes,
}

internal sealed class MetricsBenchmarkHost : IAsyncDisposable
{
    private const string ScrapePath = "/_metrics";
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(30);

    private readonly MetricsRecordingMode _mode;
    private readonly WebApplication? _application;
    private readonly CancellationTokenSource _scrapeStopping = new();
    private HttpClient? _client;
    private Task? _scrapeLoop;
    private bool _startAttempted;
    private bool _disposed;
    private long _scrapesStarted;
    private long _scrapesCompleted;
    private int _scrapeActive;
    private long _scrapesStartedBeforeBatch;
    private bool _scrapeActiveBeforeBatch;
    private int _batchesWithScrapes;

    private MetricsBenchmarkHost(MetricsRecordingMode mode, WebApplication? application)
    {
        _mode = mode;
        _application = application;
    }

    internal IMetrics Metrics { get; private set; } = DisabledMetrics.Instance;
    internal Meter? Meter
    {
        get; private set;
    }

    internal static async Task<MetricsBenchmarkHost> CreateAsync(MetricsRecordingMode mode)
    {
        if (mode == MetricsRecordingMode.Disabled)
        {
            return new(mode, null);
        }

        bool start = mode switch
        {
            MetricsRecordingMode.NoListener or MetricsRecordingMode.MeterListener => false,
            MetricsRecordingMode.OpenTelemetry or MetricsRecordingMode.OpenTelemetryWithScrapes => true,
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };

        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = Watchdog);
        builder.Services.AddCisMetrics(options =>
        {
            options.CollectCoreModules = false;
            options.CollectIncomingHttp = false;
            options.CollectOutgoingHttp = false;
            options.ScrapeCacheDuration = TimeSpan.Zero;
        });

        WebApplication app = builder.Build();
        var host = new MetricsBenchmarkHost(mode, app);
        try
        {
            if (start)
            {
                app.UseRouting();
                app.UseCisMetrics();

                host._startAttempted = true;
                using var deadline = new CancellationTokenSource(Watchdog);
                await app.StartAsync(deadline.Token).ConfigureAwait(false);
                host._client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                {
                    BaseAddress = new Uri(app.Urls.Single())
                };
            }
            // The optional integration gets the same meter from this host's factory.
            host.Meter = app.Services.GetRequiredService<IMeterFactory>().Create("CIS.Metrics", "1.0.0");
            host.Metrics = app.Services.GetRequiredService<IMetrics>();
            return host;
        }
        catch (Exception startupFailure)
        {
            try
            {
                await host.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Metrics benchmark setup and cleanup both failed.", startupFailure, cleanupFailure);
            }
            throw;
        }
    }

    internal T GetInstrument<T>(string name) where T : Instrument
    {
        Meter meter = Meter ?? throw new InvalidOperationException("Metrics has no native meter in disabled mode.");
        T? found = null;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, _) =>
        {
            if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == name && instrument is T typed)
            {
                found = typed;
            }
        };
        listener.Start();
        return found ?? throw new InvalidOperationException($"The CIS meter did not publish {name} as {typeof(T).Name}.");
    }

    internal async Task<string> ReadScrapeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        HttpClient client = _client ?? throw new InvalidOperationException("The Metrics benchmark web host has not started.");
        using var deadline = new CancellationTokenSource(Watchdog);
        using HttpResponseMessage response = await client.GetAsync(ScrapePath, HttpCompletionOption.ResponseHeadersRead,
            deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
    }

    internal Task StartScrapingAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_mode != MetricsRecordingMode.OpenTelemetryWithScrapes || _client is null || _scrapeLoop is not null)
        {
            throw new InvalidOperationException("Only one scrape loop may run in the OpenTelemetryWithScrapes mode.");
        }

        var firstResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _scrapeLoop = ScrapeLoopAsync(_client, firstResponse, _scrapeStopping.Token);
        return firstResponse.Task;
    }

    internal void BeforeBatch()
    {
        _scrapesStartedBeforeBatch = Interlocked.Read(ref _scrapesStarted);
        _scrapeActiveBeforeBatch = Volatile.Read(ref _scrapeActive) != 0;
    }

    internal void AfterBatch()
    {
        if (_scrapeActiveBeforeBatch || Interlocked.Read(ref _scrapesStarted) > _scrapesStartedBeforeBatch)
        {
            _batchesWithScrapes++;
        }
    }

    internal void VerifyScrapeOverlap()
    {
        if (_mode != MetricsRecordingMode.OpenTelemetryWithScrapes)
        {
            return;
        }

        long completed = Interlocked.Read(ref _scrapesCompleted);
        if (_batchesWithScrapes == 0 || completed == 0)
        {
            throw new InvalidOperationException("The recording benchmark did not overlap an active collector.");
        }

        Console.WriteLine($"Metrics scrape workload completed {completed} requests. {_batchesWithScrapes} batches observed scrape activity.");
    }

    private async Task ScrapeLoopAsync(HttpClient client, TaskCompletionSource? firstResponse, CancellationToken stopping)
    {
        try
        {
            while (true)
            {
                stopping.ThrowIfCancellationRequested();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                deadline.CancelAfter(Watchdog);
                Interlocked.Increment(ref _scrapesStarted);
                Volatile.Write(ref _scrapeActive, 1);
                try
                {
                    using HttpResponseMessage response = await client.GetAsync(ScrapePath, HttpCompletionOption.ResponseHeadersRead,
                        deadline.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    await response.Content.CopyToAsync(Stream.Null, deadline.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref _scrapesCompleted);
                }
                finally
                {
                    Volatile.Write(ref _scrapeActive, 0);
                }

                firstResponse?.TrySetResult();
                firstResponse = null;
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            firstResponse?.TrySetCanceled(stopping);
        }
        catch (Exception error)
        {
            firstResponse?.TrySetException(error);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            if (_scrapeLoop is not null)
            {
                try
                {
                    await _scrapeStopping.CancelAsync().ConfigureAwait(false);
                }
                finally
                {
                    await _scrapeLoop.ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _client?.Dispose();
            _scrapeStopping.Dispose();
            if (_application is not null)
            {
                try
                {
                    if (_startAttempted)
                    {
                        await _application.StopAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    await _application.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }
}
