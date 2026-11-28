using CIS.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Jobs;

/// <summary>The C# binding for one exact portable job definition, independent of discovery and category labels.</summary>
public sealed class JobHandlerBinding
{
    private readonly Func<JobExecutionContext, CancellationToken, Task<ContinuousIterationResult>>? continuous;
    private readonly Func<JobExecutionContext, CancellationToken, JobPreparedScheduledInvocation?>? scheduled;
    private readonly string? settingsSchemaVersion;
    private readonly Func<JobCapturedBusinessSettings, object>? captureSettings;

    private JobHandlerBinding(JobDefinition definition, Type handlerType,
        Func<JobExecutionContext, CancellationToken, Task<ContinuousIterationResult>>? continuous,
        Func<JobExecutionContext, CancellationToken, JobPreparedScheduledInvocation?>? scheduled, MessageContract? inputContract,
        JobExecutionContract? executionContract = null, string? settingsSchemaVersion = null,
        Func<JobCapturedBusinessSettings, object>? captureSettings = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (handlerType.IsAbstract || handlerType.ContainsGenericParameters)
        {
            throw new ArgumentException("Bind a concrete closed handler class.", nameof(handlerType));
        }

        if (definition.SupportedModes.Contains(JobExecutionMode.Continuous) != (continuous is not null)
            || definition.SupportedModes.Contains(JobExecutionMode.Scheduled) != (scheduled is not null))
        {
            throw new ArgumentException("Every advertised mode requires an invokable binding; use an explicit combined binding for both modes.", nameof(definition));
        }

        Definition = definition;
        HandlerType = handlerType;
        InputContract = inputContract;
        ExecutionContract = executionContract;
        this.continuous = continuous;
        this.scheduled = scheduled;
        this.settingsSchemaVersion = settingsSchemaVersion;
        this.captureSettings = captureSettings;
    }

    /// <summary>Creates metadata for one finite-iteration handler, without constructing it.</summary>
    public static JobHandlerBinding Continuous<THandler>(JobDefinition definition)
        where THandler : class, IContinuousJobHandler
        => new(definition, typeof(THandler), (context, token) =>
            context.Services.GetRequiredService<THandler>().ExecuteAsync(context, token), null, null);

    /// <summary>Captures the existing typed payload codec and exact scheduled handler without resolving either from DI.</summary>
    public static JobHandlerBinding Scheduled<T, THandler>(JobDefinition definition, IMessageCodec<T> codec)
        where THandler : class, IScheduledJobHandler<T>
    {
        ArgumentNullException.ThrowIfNull(codec);
        MessageContract contract = codec.Contract ?? throw new ArgumentException("The codec requires a portable contract.", nameof(codec));
        return new(definition, typeof(THandler), null,
            (context, token) => PrepareScheduled<T, THandler>(context, codec, contract, token), contract);
    }

    /// <summary>Binds both implemented ports explicitly; duplicate registrations are never silently merged.</summary>
    public static JobHandlerBinding Combined<T, THandler>(JobDefinition definition, IMessageCodec<T> codec)
        where THandler : class, IContinuousJobHandler, IScheduledJobHandler<T>
    {
        ArgumentNullException.ThrowIfNull(codec);
        MessageContract contract = codec.Contract ?? throw new ArgumentException("The codec requires a portable contract.", nameof(codec));
        return new(definition, typeof(THandler), (context, token) =>
            context.Services.GetRequiredService<THandler>().ExecuteAsync(context, token),
            (context, token) => PrepareScheduled<T, THandler>(context, codec, contract, token), contract);
    }

    /// <summary>Gets the exact immutable scope/job definition.</summary>
    public JobDefinition Definition
    {
        get;
    }
    /// <summary>Gets the explicit CLR handler type, kept outside the portable definition.</summary>
    public Type HandlerType
    {
        get;
    }
    /// <summary>Gets captured scheduled DTO contract metadata, or null for a continuous-only job.</summary>
    public MessageContract? InputContract
    {
        get;
    }

    /// <summary>Gets optional exact execution/recovery metadata; null preserves the unselected existing Jobs behavior.</summary>
    public JobExecutionContract? ExecutionContract
    {
        get;
    }

    /// <summary>Gets the explicitly bound captured business schema, without constructing settings or a handler.</summary>
    public string? CapturedSettingsSchemaVersion => settingsSchemaVersion;

    /// <summary>Checks exact installed declarations passively; this grants neither native authority nor callback admission.</summary>
    public bool SupportsCapturedExecution(MessageContract inputContract, MessageContract executionContract,
        string? schemaVersion, MessageContract? originalResultContract = null,
        JobAttemptRole role = JobAttemptRole.Execution, MessageContract? checkpointContract = null)
    {
        JobExecutionContract? contract = ExecutionContract;
        return contract is not null && Enum.IsDefined(role) && InputContract == inputContract
            && (role == JobAttemptRole.Recovery ? contract.SupportsRecovery(executionContract) : contract.SupportsStart(executionContract))
            && originalResultContract == contract.OriginalResultContract
            && (checkpointContract is null || checkpointContract == contract.CheckpointContract)
            && (role != JobAttemptRole.Continuation || checkpointContract is not null && contract.CheckpointContract is not null)
            && schemaVersion == settingsSchemaVersion;
    }

    /// <summary>Returns a new passive binding with exact compatibility declarations, preserving its handler, codec and invokers.</summary>
    public JobHandlerBinding WithExecutionContract(JobExecutionContract executionContract)
    {
        ArgumentNullException.ThrowIfNull(executionContract);
        return new(Definition, HandlerType, continuous, scheduled, InputContract, executionContract,
            settingsSchemaVersion, captureSettings);
    }

    /// <summary>Selects an exact captured schema and the existing Configuration mapper for detached per-run business values.</summary>
    /// <remarks>Factories are trusted application code and must return fresh passive objects, never a retained live root.</remarks>
    public JobHandlerBinding WithCapturedSettings<T>(string schemaVersion, Func<T>? factory = null, Action<T>? validator = null)
        where T : class, CIS.Configuration.IConfigurationObject
    {
        string version = JobText.Text(schemaVersion, 64, nameof(schemaVersion));
        return new(Definition, HandlerType, continuous, scheduled, InputContract, ExecutionContract,
            version, captured => captured.Map(factory, validator));
    }

    internal bool BindCapturedSettings(JobExecutionContext context, IJobAttemptEntry entry)
    {
        JobExecutionContract? contract = ExecutionContract;
        if (contract is null || !Enum.IsDefined(entry.Role)
            || contract.OperationName != context.AdmittedRun!.Operation.OperationName
            || (entry.Role == JobAttemptRole.Recovery ? !contract.SupportsRecovery(entry.ExecutionContract)
                : !contract.SupportsStart(entry.ExecutionContract))
            || entry.CheckpointContract is not null && entry.CheckpointContract != contract.CheckpointContract
            || entry.Role == JobAttemptRole.Continuation && (entry.CheckpointContract is null || contract.CheckpointContract is null)
            || entry.OriginalResultContract != contract.OriginalResultContract)
        {
            return false;
        }

        if (entry.BusinessSettings is not { } settings)
        {
            return captureSettings is null;
        }

        if (captureSettings is null || settings.SchemaVersion != settingsSchemaVersion)
        {
            return false;
        }

        context.SetCapturedSettings(captureSettings(settings));
        return true;
    }

    internal Task<ContinuousIterationResult> InvokeContinuousAsync(JobExecutionContext context, CancellationToken token)
    {
        ValidateContext(context, JobExecutionMode.Continuous);
        return continuous is null ? throw new InvalidOperationException("This definition does not support continuous execution.") : continuous(context, token);
    }

    internal Task<ScheduledJobResult> InvokeScheduledAsync(JobExecutionContext context, CancellationToken token)
    {
        JobPreparedScheduledInvocation? invocation = PrepareScheduled(context, token);
        return invocation is null ? Task.FromResult(new ScheduledJobResult(ScheduledJobOutcome.Unsupported, "jobs.payload_unsupported"))
            : invocation.InvokeAsync(token);
    }

    internal JobPreparedScheduledInvocation? PrepareScheduled(JobExecutionContext context, CancellationToken token)
    {
        ValidateContext(context, JobExecutionMode.Scheduled);
        return scheduled is null ? throw new InvalidOperationException("This definition does not support scheduled execution.")
            : scheduled(context, token);
    }

    private void ValidateContext(JobExecutionContext context, JobExecutionMode mode)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(context.Definition, Definition) || context.Settings.Mode != mode)
        {
            throw new ArgumentException("Invoke only the exact binding for this registered definition and mode.", nameof(context));
        }
    }

    private static JobPreparedScheduledInvocation? PrepareScheduled<T, THandler>(JobExecutionContext context,
        IMessageCodec<T> codec, MessageContract contract, CancellationToken token)
        where THandler : class, IScheduledJobHandler<T>
    {
        AdmittedJobRun run = context.AdmittedRun ?? throw new ArgumentException("Scheduled execution requires its admitted occurrence.", nameof(context));
        token.ThrowIfCancellationRequested();
        if (run.Input.Envelope.Contract != contract || !codec.TryDecode(contract, run.Input.Envelope.PayloadMemory, out T? input) || input is null)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        THandler handler = context.Services.GetRequiredService<THandler>();
        if (!typeof(THandler).IsAssignableFrom(handler.GetType()))
        {
            throw new InvalidOperationException("The actual scoped handler does not match its registered binding.");
        }

        return new(handler.GetType(), callbackToken => handler.ExecuteAsync(context, input, callbackToken));
    }
}

internal sealed class JobPreparedScheduledInvocation(Type handlerType, Func<CancellationToken, Task<ScheduledJobResult>> invoke)
{
    private int invoked;
    internal Type HandlerType => handlerType;

    internal Task<ScheduledJobResult> InvokeAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref invoked, 1) != 0)
        {
            throw new InvalidOperationException("Invoke the one resolved callback instance at most once.");
        }

        return invoke(token);
    }
}
