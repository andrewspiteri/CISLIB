using CIS.Heartbeat;
using CIS.Jobs;
using CIS.Management.Wire;
using CIS.Messaging;

namespace CIS.Management;

/// <summary>One bounded authoritative rescan over the existing managed gate, Heartbeat and Jobs owners.</summary>
/// <remarks>No local queue, ownership lease or business retry policy is created. Unknown runs are observed, never automatically replayed.</remarks>
public sealed class ManagementSchedulerWorker : IManagedStateReconciler, IHeartbeatSubscriber, IAsyncDisposable
{
    private const int MaximumRetainedAttempts = 100;

    private readonly object gate = new();
    private readonly SemaphoreSlim scanning = new(1, 1);
    private readonly CancellationTokenSource scanStopping = new();
    private readonly IManagementSchedulerWorkerClient client;
    private readonly IManagementSchedulerWorkerObservationClient observations;
    private readonly JobRuntime jobs;
    private readonly IManagedWorkAdmission admission;
    private readonly IHeartbeatOwnerFactory heartbeat;
    private readonly ManagementSchedulerWorkerOptions options;
    private readonly IReadOnlyDictionary<ManagementCapabilityKey, JobHandlerBinding> installed;
    private readonly List<ManagementSchedulerJobAttemptEntry> retainedAttempts = [];
    private readonly IReadOnlyList<(ManagementCapabilityKey Key, ManagementWorkerBuildReference Build)> installedBuilds;
    private Task stoppingSignal = Task.CompletedTask;
    private IHeartbeatOwner? owner;
    private string? registrationId;
    private string? authorityId;
    private string? cursor;
    private Task? disposal;
    private bool ready;
    private bool closing;
    private int scannedRuns;
    private int incompatibleRuns;
    private int unknownRuns;
    private string? lastFailure;
    private int reportCursor;

    /// <summary>Borrows the actual native clients, gate and already composed Jobs lifetime without performing I/O.</summary>
    public ManagementSchedulerWorker(IManagementSchedulerWorkerClient client,
        IManagementSchedulerWorkerObservationClient observations, IJobCatalog catalog, JobRuntime jobs,
        ManagementSchedulerJobRunSource source, IManagedWorkAdmission admission, IHeartbeatOwnerFactory heartbeat,
        ManagementSchedulerWorkerOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(heartbeat);
        ArgumentNullException.ThrowIfNull(options);
        if (!ReferenceEquals(jobs.Catalog, catalog) || !ReferenceEquals(jobs.RunSource, source)
            || !ReferenceEquals(jobs.ManagedAdmission, admission) || !source.UsesClient(client))
        {
            throw new ArgumentException("Use the actual Jobs catalog, selected source, native client and managed gate at admission.");
        }
        var bindings = new Dictionary<ManagementCapabilityKey, JobHandlerBinding>();
        foreach (ManagementCapabilityKey key in options.InstalledJobs)
        {
            JobHandlerBinding binding = catalog.Find(key.ExecutionScope, key.DefinitionId)
                ?? throw new ArgumentException("Every declared installed key requires its actual local registered binding.", nameof(options));
            if (binding.InputContract is null || binding.ExecutionContract?.OperationName is null
                || binding.CapturedSettingsSchemaVersion is null
                || !binding.Definition.SupportedModes.Contains(JobExecutionMode.Scheduled))
            {
                throw new ArgumentException("Select explicit scheduled input, execution, operation and captured-settings declarations.", nameof(options));
            }
            bindings.Add(key, binding);
        }
        this.client = client;
        this.observations = observations;
        this.jobs = jobs;
        Source = source;
        this.admission = admission;
        this.heartbeat = heartbeat;
        this.options = options;
        installed = bindings;
        installedBuilds = Array.AsReadOnly(bindings.Select(pair =>
        {
            JobWorkerBuildIdentity build = JobWorkerBuildIdentity.Capture(options.ApplicationVersion, pair.Value.HandlerType, options.SourceRevision);
            return (pair.Key, new ManagementWorkerBuildReference(build.ApplicationVersion, build.BuildId, build.HandlerId, build.SourceRevision));
        }).ToArray());
    }

    /// <summary>Gets the one source shared by this worker and the actual Jobs runtime.</summary>
    public ManagementSchedulerJobRunSource Source
    {
        get;
    }

    /// <summary>Returns at most100 original unconfirmed handles for explicit same-key report recovery; no new business start is granted.</summary>
    public IReadOnlyList<ManagementSchedulerJobAttemptEntry> CaptureUnconfirmedAttempts()
    {
        lock (gate)
        {
            return Array.AsReadOnly(retainedAttempts.ToArray());
        }
    }
    /// <inheritdoc />
    public bool IsReady
    {
        get
        {
            lock (gate)
            {
                return ready && !closing;
            }
        }
    }

    /// <summary>Captures cheap bounded local observations; no provider is consulted.</summary>
    public ManagementSchedulerWorkerStatus CaptureStatus()
    {
        lock (gate)
        {
            return new(ready && !closing, closing, registrationId, scannedRuns, incompatibleRuns, unknownRuns, lastFailure);
        }
    }

    /// <summary>Captures complete explicit installed-key/code observations without constructing any handler.</summary>
    public IReadOnlyList<ManagementCapabilityInventory> CaptureCapabilities()
    {
        ManagementSchedulerWorkerStatus status = CaptureStatus();
        JobConfigurationSnapshot configuration = jobs.Configuration;
        JobRuntimeStatus runtime = jobs.CaptureStatus();
        bool draining = status.IsStopping || runtime.Stopping;
        bool managed = status.IsReady && admission.TryAdmit() && runtime.Started && !draining;
        return Array.AsReadOnly(installedBuilds.Select(pair =>
        {
            bool enabled = configuration.Enabled
                && configuration.Jobs.TryGetValue((pair.Key.ExecutionScope, pair.Key.DefinitionId), out JobSettings? settings)
                && settings.Enabled && settings.Execution.Mode == JobExecutionMode.Scheduled
                && (configuration.Categories.GetValueOrDefault((pair.Key.ExecutionScope,
                    settings.CategoryId ?? installed[pair.Key].Definition.CategoryId))?.Enabled ?? true);
            return new ManagementCapabilityInventory(pair.Key, managed && enabled ? "available" : "unavailable", draining, pair.Build);
        }).ToArray());
    }

    /// <inheritdoc />
    public async Task<bool> ReconcileAsync(ManagementControlConfirmation confirmation, CancellationToken cancellationToken = default)
    {
        try
        {
            return await ReconcileCoreAsync(confirmation, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException) when (scanStopping.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<bool> ReconcileCoreAsync(ManagementControlConfirmation confirmation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        if (!ManagementWire.IsUuid(confirmation.RegistrationId) || !ManagementWire.IsUuid(confirmation.AuthorityId))
        {
            throw new ArgumentException("Retain the current native control confirmation.", nameof(confirmation));
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scanStopping.Token);
        await scanning.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            lock (gate)
            {
                if (closing)
                {
                    return false;
                }
                ready = false;
            }
            ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>> result = await observations.GetResponsibilitiesAsync(
                confirmation.RegistrationId, new(1), cancellationToken: linked.Token).ConfigureAwait(false);
            if (!result.Exchange.Success || result.Exchange.Value is null || result.Exchange.Value.Items.Count > 1)
            {
                Fail("management.scheduler.rescan_unavailable");
                return false;
            }
            linked.Token.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (closing)
                {
                    return false;
                }
                if (registrationId != confirmation.RegistrationId || authorityId != confirmation.AuthorityId)
                {
                    cursor = null;
                }
                registrationId = confirmation.RegistrationId;
                authorityId = confirmation.AuthorityId;
                Source.RebindRegistration(confirmation.RegistrationId);
                owner ??= heartbeat.CreateOwner();
                owner.Service.Register(this, new()
                {
                    Name = "Management Scheduler worker",
                    Interval = options.ScanInterval,
                    InitialDelay = options.ScanInterval
                });
                ready = retainedAttempts.Count < MaximumRetainedAttempts;
                lastFailure = null;
            }
            return true;
        }
        finally
        {
            scanning.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> OnElapsedAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await ScanAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (scanStopping.IsCancellationRequested)
        {
            return true;
        }
    }

    private async Task<bool> ScanAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scanStopping.Token);
        lock (gate)
        {
            if (closing)
            {
                return true;
            }
        }
        // Settlement remains possible while new admission is closed, including retention backpressure.
        await FlushRetainedReports(linked.Token).ConfigureAwait(false);
        if (!admission.TryAdmit())
        {
            return true;
        }
        string registration;
        string? position;
        lock (gate)
        {
            if (closing || !ready || registrationId is null)
            {
                return true;
            }
            registration = registrationId;
            position = cursor;
        }
        ManagementPage<ManagementSchedulerRun>? page;
        await scanning.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var result = await observations.GetResponsibilitiesAsync(registration, new(options.PageSize, position), cancellationToken: linked.Token).ConfigureAwait(false);
            page = result.Exchange.Success ? result.Exchange.Value : null;
            if (page is null || page.Items.Count > options.PageSize)
            {
                Fail("management.scheduler.rescan_unavailable");
                return false;
            }
            lock (gate)
            {
                if (registrationId != registration || closing)
                {
                    return true;
                }
                cursor = page.NextCursor;
                scannedRuns = page.Items.Count;
                incompatibleRuns = 0;
                unknownRuns = page.Items.Count(run => run.State is "outcomeUnknown" or "admitted" or "running");
            }
        }
        finally
        {
            scanning.Release();
        }
        int dispatched = 0;
        foreach (ManagementSchedulerRun run in page.Items)
        {
            if (!Current(registration) || !admission.TryAdmit())
            {
                break;
            }
            var response = await client.GetRunCapsuleAsync(registration, run.RunId, cancellationToken: linked.Token).ConfigureAwait(false);
            ManagementSchedulerRunCapsule? capsule = response.Exchange.Success ? response.Exchange.Value : null;
            if (capsule is null || capsule.RunId != run.RunId || capsule.ApplicationId != run.ApplicationId)
            {
                Fail("management.scheduler.capsule_unavailable");
                return false;
            }
            bool compatible = installed.TryGetValue(capsule.Job, out JobHandlerBinding? binding)
                && binding.ExecutionContract!.OperationName == capsule.OriginalOperation.OperationName
                && MessageWire.TryDecode(System.Text.Encoding.UTF8.GetBytes(capsule.InputEnvelopeJson), out EncodedMessage? input, out _)
                && input is not null && binding.SupportsCapturedExecution(input.Envelope.Contract, capsule.ExecutionContract,
                    capsule.JobSettings.Selection.SchemaVersion, capsule.OriginalResultContract, checkpointContract: capsule.CheckpointContract);
            var observation = await observations.ReportWaitingAsync(registration, run.RunId,
                new(1, compatible ? "compatible" : "noCompatibleWorkerVersion"), cancellationToken: linked.Token).ConfigureAwait(false);
            ManagementSchedulerRun currentRun = run;
            if (observation.Exchange.Success && observation.Exchange.Value is { } observed
                && observed.RunId == run.RunId && observed.ApplicationId == run.ApplicationId)
            {
                currentRun = observed;
            }
            else
            {
                // The optional diagnostic cannot consume an attempt or become admission authority.
                lock (gate)
                {
                    lastFailure = "management.scheduler.worker_observation_unavailable";
                }
            }
            if (!compatible)
            {
                lock (gate)
                {
                    incompatibleRuns++;
                }
                continue;
            }
            if (currentRun.State is "outcomeUnknown" or "admitted" or "running")
            {
                continue;
            }
            if (currentRun.State is not ("pending" or "retryPending") || dispatched >= options.MaximumDispatchesPerWake
                || !Current(registration) || !admission.TryAdmit())
            {
                continue;
            }
            AdmittedJobRun admitted = Source.CreateRun(capsule, capsule.Job);
            dispatched++;
            _ = await new ScheduledJobDispatcher(jobs).DispatchAsync(admitted, CancellationToken.None).ConfigureAwait(false);
            ManagementSchedulerJobAttemptEntry attempt = Source.GetAttempt(admitted);
            if (attempt.HasUnconfirmedReports || attempt.HasUnconfirmedAdmission)
            {
                lock (gate)
                {
                    retainedAttempts.Add(attempt);
                    if (retainedAttempts.Count >= MaximumRetainedAttempts)
                    {
                        ready = false;
                    }
                }
            }
        }
        return true;
    }

    /// <inheritdoc />
    public Task OnErrorAsync(Exception exception)
    {
        Fail("management.scheduler.worker_failed");
        return Task.CompletedTask;
    }

    private bool Current(string registration)
    {
        lock (gate)
        {
            return !closing && ready && registrationId == registration;
        }
    }

    private void Fail(string reason)
    {
        lock (gate)
        {
            ready = false;
            lastFailure = reason;
            cursor = null;
        }
    }

    private async Task FlushRetainedReports(CancellationToken token)
    {
        ManagementSchedulerJobAttemptEntry[] pending;
        lock (gate)
        {
            if (retainedAttempts.Count == 0)
            {
                return;
            }
            reportCursor %= retainedAttempts.Count;
            pending = [retainedAttempts[reportCursor]];
            reportCursor = (reportCursor + 1) % retainedAttempts.Count;
        }
        foreach (ManagementSchedulerJobAttemptEntry entry in pending)
        {
            if (entry.HasUnconfirmedReports)
            {
                try
                {
                    await entry.FlushReportsAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
                {
                    continue;
                }
            }
            if (!entry.HasUnconfirmedAdmission && !entry.HasUnconfirmedReports)
            {
                lock (gate)
                {
                    retainedAttempts.Remove(entry);
                }
            }
        }
    }

    /// <summary>Closes only future scans/dispatch; it does not cancel already entered finite Jobs work.</summary>
    public void BeginStopping()
    {
        lock (gate)
        {
            closing = true;
            ready = false;
        }
        lock (gate)
        {
            if (!scanStopping.IsCancellationRequested)
            {
                stoppingSignal = scanStopping.CancelAsync();
            }
        }
    }

    /// <summary>Joins the actual Heartbeat callback, Jobs dispatch and report/scope cleanup before releasing borrowed dependencies.</summary>
    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            disposal ??= StopAsync();
            return new(disposal);
        }
    }

    private async Task StopAsync()
    {
        BeginStopping();
        IHeartbeatOwner? selected;
        lock (gate)
        {
            selected = owner;
        }
        Exception? failure = null;
        if (selected is not null)
        {
            try
            {
                await selected.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = error;
            }
        }
        await scanning.WaitAsync().ConfigureAwait(false);
        scanning.Release();
        try
        {
            await stoppingSignal.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = failure is null ? error : new AggregateException(failure, error);
        }
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
