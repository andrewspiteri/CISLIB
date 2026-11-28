namespace CIS.Management.Hosting;

// Passive metadata for this one known owner, including factory construction during failed Build cleanup.
internal sealed class ManagementRegistrationLifetime
{
    private readonly object gate = new();
    private TaskCompletionSource construction = Completed();
    private ManagementRegistration? runtime;
    private ManagedWorkAdmission? admission;
    private ManagementSchedulerWorker? schedulerWorker;
    private Task? stop;
    private int constructors;
    private bool closing;
    internal ManagementBootstrapSession? Bootstrap
    {
        get; private set;
    }

    internal void BindBootstrap(ManagementBootstrapSession session)
    {
        lock (gate)
        {
            if (Bootstrap is not null || runtime is not null || closing)
            {
                throw new InvalidOperationException("Bind one live bootstrap session before final provider construction.");
            }
            Bootstrap = session;
        }
        BindAdmission(session.Admission);
    }

    internal ManagedWorkAdmission? PreparedAdmission
    {
        get
        {
            lock (gate)
            {
                return admission;
            }
        }
    }

    internal IDisposable EnterConstruction()
    {
        lock (gate)
        {
            if (closing)
            {
                throw new InvalidOperationException("Management registration admission is closed before construction.");
            }
            if (constructors++ == 0)
            {
                construction = Completion();
            }
        }
        return new Construction(this);
    }

    internal void Bind(ManagementRegistration value)
    {
        bool close;
        lock (gate)
        {
            if (runtime is not null && !ReferenceEquals(runtime, value))
            {
                throw new InvalidOperationException("Select one complete management registration owner.");
            }
            runtime = value;
            close = closing;
        }
        if (close)
        {
            value.BeginStopping();
        }
    }

    internal void BindAdmission(ManagedWorkAdmission value)
    {
        bool close;
        lock (gate)
        {
            if (admission is not null && !ReferenceEquals(admission, value))
            {
                throw new InvalidOperationException("Select one complete managed admission owner.");
            }
            admission = value;
            close = closing;
        }
        if (close)
        {
            value.BeginStopping();
        }
    }

    internal void BeginStopping()
    {
        ManagementRegistration? current;
        ManagedWorkAdmission? selected;
        ManagementSchedulerWorker? worker;
        lock (gate)
        {
            closing = true;
            current = runtime;
            selected = admission;
            worker = schedulerWorker;
        }
        try
        {
            selected?.BeginStopping();
        }
        finally
        {
            try
            {
                worker?.BeginStopping();
            }
            finally
            {
                current?.BeginStopping();
            }
        }
    }

    internal void BindSchedulerWorker(ManagementSchedulerWorker worker)
    {
        bool close;
        lock (gate)
        {
            if (schedulerWorker is not null && !ReferenceEquals(schedulerWorker, worker))
            {
                throw new InvalidOperationException("Select one actual optional Scheduler worker owner.");
            }
            schedulerWorker = worker;
            close = closing;
        }
        if (close)
        {
            worker.BeginStopping();
        }
    }

    // Call only after native REST cutoff; cancellation is a signal, never a settlement certificate.
    internal Task StopAsync()
    {
        BeginStopping();
        TaskCompletionSource? completion = null;
        Task operation;
        lock (gate)
        {
            if (stop is null)
            {
                completion = Completion();
                stop = completion.Task;
            }
            operation = stop;
        }
        if (completion is not null)
        {
            _ = StopCoreAsync(completion);
        }
        return operation;
    }

    private async Task StopCoreAsync(TaskCompletionSource completion)
    {
        try
        {
            Task pending;
            lock (gate)
            {
                pending = construction.Task;
            }
            await pending.ConfigureAwait(false);
            ManagementRegistration? current;
            lock (gate)
            {
                current = runtime;
            }
            if (current is not null)
            {
                ManagementSchedulerWorker? worker;
                lock (gate) { worker = schedulerWorker; }
                Task reporting;
                try { reporting = current.StopAsync(); }
                catch (Exception error) { reporting = Task.FromException(error); }
                Task work;
                try { work = worker?.DisposeAsync().AsTask() ?? Task.CompletedTask; }
                catch (Exception error) { work = Task.FromException(error); }
                Task joined = Task.WhenAll(reporting, work);
                try
                {
                    await joined.ConfigureAwait(false);
                }
                catch
                {
                    if (joined.Exception is { InnerExceptions.Count: > 1 } failures)
                    {
                        throw failures;
                    }
                    throw;
                }
            }
            else
            {
                ManagementSchedulerWorker? worker;
                lock (gate) { worker = schedulerWorker; }
                if (worker is not null)
                {
                    await worker.DisposeAsync().ConfigureAwait(false);
                }
            }
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }

    private void ExitConstruction()
    {
        lock (gate)
        {
            if (--constructors == 0)
            {
                construction.TrySetResult();
            }
        }
    }

    private static TaskCompletionSource Completion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource Completed()
    {
        TaskCompletionSource result = Completion();
        result.SetResult();
        return result;
    }

    private sealed class Construction(ManagementRegistrationLifetime owner) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.ExitConstruction();
            }
        }
    }
}
