using System.Security.Cryptography;
using System.Text;
using CIS.Management.Service.Http;
using CIS.Management.Wire;
using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Security;

namespace CIS.Management.Service.Scheduler;

internal static class SchedulerAuthority
{
    internal const string TriggerRead = "management.scheduler.triggers.read";
    internal const string TriggerWrite = "management.scheduler.triggers.write";
    internal const string TaskRead = "management.scheduler.tasks.read";
    internal const string TaskWrite = "management.scheduler.tasks.write";
    internal const string EventSubmit = "management.scheduler.events.submit";
    internal const string ReceiptRead = "management.scheduler.receipts.read";
    internal const string ManualRun = "management.scheduler.tasks.run";
    internal const string RunRead = "management.scheduler.runs.read";
    internal const string RunCancel = "management.scheduler.runs.cancel";
    internal const string RunCapturedRead = "management.scheduler.runs.captured.read";
    internal const string EventRead = "management.scheduler.events.read";
    internal const string EventPayloadRead = "management.scheduler.events.payload.read";
    internal const string WorkerRead = "management.scheduler.worker.read";
    internal const string WorkerAdmit = "management.scheduler.worker.admit";
    internal const string WorkerReport = "management.scheduler.worker.report";
    internal const string WorkerLateReport = "management.scheduler.worker.original-report";
    internal const string WorkerReconcile = "management.scheduler.worker.reconcile";
    internal const string Preview = "management.scheduler.tasks.preview";
    internal const string OperationsRead = "management.scheduler.operations.read";
    internal const string DefinitionsRead = "management.capabilities.read";
    internal const string TriggerResource = "management.scheduler.trigger";
    internal const string TaskResource = "management.scheduler.task";
    internal const string RunResource = "management.scheduler.run";
    internal const string JobResource = "management.scheduler.job";
    internal static readonly string[] Capabilities = [TriggerRead, TriggerWrite, TaskRead, TaskWrite, Preview, OperationsRead, DefinitionsRead,
        EventSubmit, ReceiptRead, ManualRun, RunRead, RunCancel, RunCapturedRead, EventRead, EventPayloadRead,
        WorkerRead, WorkerAdmit, WorkerReport, WorkerLateReport, WorkerReconcile];

    internal static string Resource(string applicationId, string objectId) => applicationId + "/" + objectId;
    internal static string JobResourceId(string applicationId, string executionScope, string jobId)
        => System.Text.Json.JsonSerializer.Serialize(new[] { applicationId, executionScope, jobId });
}

internal sealed record ManagementSchedulerOperationInput(string ApplicationId, string ObjectId, string IfMatch, string Kind,
    ManagementSchedulerTriggerCommand? Trigger = null, ManagementSchedulerTaskCommand? Task = null,
    ManagementSchedulerStateCommand? State = null, ManagementSchedulerManualRunCommand? Manual = null);

internal static class ManagementSchedulerOperationDefinitions
{
    internal static readonly OperationContract ResultContract = new("cis.management.scheduler.decision", 1);

    internal static OperationDefinition<ManagementSchedulerOperationInput, ManagementSchedulerDecision> Trigger()
        => Definition(ManagementSchedulerOperations.TriggerWrite, true);

    internal static OperationDefinition<ManagementSchedulerOperationInput, ManagementSchedulerDecision> Task()
        => Definition(ManagementSchedulerOperations.TaskWrite, false);

    internal static OperationDefinition<ManagementSchedulerOperationInput, ManagementSchedulerDecision> Run()
        => Definition(ManagementSchedulerOperations.RunWrite, false, true);

    private static OperationDefinition<ManagementSchedulerOperationInput, ManagementSchedulerDecision> Definition(string family, bool trigger, bool run = false)
        => new(family, "management", new("cis.management.scheduler.input", 1), new Normalizer(trigger, run), new ResultCodec(),
            services => new Resolver(services.GetRequiredService<ManagementSchedulerTarget>(),
                services.GetRequiredService<ICapabilityAuthorizer>(), family), new()
                {
                    ExecuteCapabilities = run ? [SchedulerAuthority.RunCancel, SchedulerAuthority.OperationsRead]
                    : trigger ? [SchedulerAuthority.TriggerWrite, SchedulerAuthority.OperationsRead] : [SchedulerAuthority.OperationsRead],
                    LookupCapabilities = [SchedulerAuthority.OperationsRead],
                    MaximumCanonicalBytes = 16384,
                    MaximumResultBytes = 65536,
                    LogCalls = false
                });

    internal static string Scope(string family, CallerContext caller, string applicationId, string objectId)
        => "management.scheduler.v1/" + family + "/" + applicationId + "/" + objectId + "/"
            + ManagementActorScope.Create(caller, SchedulerAuthority.Resource(applicationId, objectId));

    private sealed class Resolver(ManagementSchedulerTarget target, ICapabilityAuthorizer authorizer, string family) : IOperationScopeResolver
    {
        public async ValueTask<OperationScope> ResolveAsync(string operationName, string requestedScope, CallerContext? caller,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ManagementApplication application = target.Application
                ?? throw new InvalidOperationException("Resolve the actual application before opening its scheduler operation.");
            string objectId = target.ObjectId ?? throw new InvalidOperationException("Resolve one exact scheduler resource.");
            if (caller is null || family != operationName || target.IsTrigger != (family == ManagementSchedulerOperations.TriggerWrite)
                || target.IsRun != (family == ManagementSchedulerOperations.RunWrite)
                || requestedScope != Scope(family, caller, application.ApplicationId, objectId))
            {
                throw new ArgumentException("The scheduler scope must bind the actual resource, family and native actor.", nameof(requestedScope));
            }
            if (!target.IsTrigger && !target.IsRun && !target.IsLookup && !(await authorizer.AuthorizeAsync(
                new[] { target.IsManual ? SchedulerAuthority.ManualRun : SchedulerAuthority.TaskWrite, SchedulerAuthority.OperationsRead },
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, SchedulerAuthority.TaskResource,
                    SchedulerAuthority.Resource(application.ApplicationId, objectId)), cancellationToken)).IsAllowed)
            {
                throw new SchedulerAuthorizationException();
            }
            return new OperationScope(requestedScope,
                target.IsRun ? SchedulerAuthority.RunResource : target.IsTrigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource,
                SchedulerAuthority.Resource(application.ApplicationId, objectId));
        }
    }

    private sealed class Normalizer(bool trigger, bool run) : IOperationRequestNormalizer<ManagementSchedulerOperationInput>
    {
        public NormalizedOperationInput<ManagementSchedulerOperationInput> Normalize(ManagementSchedulerOperationInput input, OperationScope scope)
        {
            ArgumentNullException.ThrowIfNull(input);
            if (!ManagementWire.IsUuid(input.ApplicationId) || !ManagementWire.IsUuid(input.ObjectId)
                || scope.ResourceType != (run ? SchedulerAuthority.RunResource : trigger ? SchedulerAuthority.TriggerResource : SchedulerAuthority.TaskResource)
                || scope.ResourceIdentifier != SchedulerAuthority.Resource(input.ApplicationId, input.ObjectId)
                || (run ? input.Kind != "cancel" || input.IfMatch != ""
                    : input.Kind is not ("create" or "update" or "state" or "manual") || trigger && input.Kind == "manual"
                        || (input.Kind == "create" ? input.IfMatch != "*" : !ManagementWire.IsStrongETag(input.IfMatch))))
            {
                throw new ArgumentException("Retain the exact scheduler resource, intent and original precondition.", nameof(input));
            }
            byte[] command;
            ManagementSchedulerOperationInput captured;
            if (input.Kind == "manual")
            {
                if (input.Manual is null || input.Trigger is not null || input.Task is not null || input.State is not null)
                {
                    throw new ArgumentException("Supply only the exact manual command.", nameof(input));
                }
                command = ManagementSchedulerWire.EncodeRequest(input.Manual);
                captured = input with
                {
                    Manual = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerManualRunCommand>(command)!
                };
            }
            else if (input.Kind is "state" or "cancel")
            {
                if (input.State is null || input.Trigger is not null || input.Task is not null || input.Manual is not null
                    || !ManagementSchedulerWire.IsStateIntent(input.State.Intent,
                        run ? ManagementSchedulerStateTarget.Run : trigger ? ManagementSchedulerStateTarget.Trigger : ManagementSchedulerStateTarget.Task))
                {
                    throw new ArgumentException("Supply the fixed state command for the actual scheduler resource.", nameof(input));
                }
                command = ManagementSchedulerWire.EncodeRequest(input.State);
                captured = input with
                {
                    State = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerStateCommand>(command)!
                };
            }
            else if (trigger)
            {
                if (input.Trigger is null || input.Task is not null || input.State is not null || input.Manual is not null || input.Trigger.TriggerId != input.ObjectId)
                {
                    throw new ArgumentException("Supply the exact configured Trigger command.", nameof(input));
                }
                command = ManagementSchedulerWire.EncodeRequest(input.Trigger);
                captured = input with
                {
                    Trigger = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerTriggerCommand>(command)!
                };
            }
            else
            {
                if (input.Task is null || input.Trigger is not null || input.State is not null || input.Manual is not null || input.Task.TaskId != input.ObjectId)
                {
                    throw new ArgumentException("Supply the exact Scheduled Task command.", nameof(input));
                }
                command = ManagementSchedulerWire.EncodeRequest(input.Task);
                captured = input with
                {
                    Task = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerTaskCommand>(command)!
                };
            }
            OperationCanonicalValue canonical = OperationCanonicalValue.Sequence([
                OperationCanonicalValue.Bytes(Encoding.UTF8.GetBytes(captured.ApplicationId)),
                OperationCanonicalValue.Bytes(Encoding.UTF8.GetBytes(captured.ObjectId)),
                OperationCanonicalValue.Bytes(Encoding.UTF8.GetBytes(captured.IfMatch)),
                OperationCanonicalValue.Bytes(Encoding.UTF8.GetBytes(captured.Kind)),
                OperationCanonicalValue.Bytes(SHA256.HashData(command))
            ]);
            return new(captured, [new(new("cis.management.scheduler.input", 1), canonical)]);
        }
    }

    private sealed class ResultCodec : IOperationResultCodec<ManagementSchedulerDecision>
    {
        public OperationContract CurrentContract => ResultContract;
        public IReadOnlyList<OperationContract> ReadableContracts { get; } = Array.AsReadOnly(new[] { ResultContract });
        public byte[] Encode(ManagementSchedulerDecision? value)
            => ManagementSchedulerWire.EncodeResponse(value ?? throw new ArgumentNullException(nameof(value)));
        public bool TryDecode(OperationContract contract, ReadOnlyMemory<byte> value, out ManagementSchedulerDecision? decoded)
        {
            decoded = contract == ResultContract ? ManagementSchedulerWire.DecodeResponse<ManagementSchedulerDecision>(value) : null;
            return decoded is not null;
        }
    }
}

internal sealed class ManagementSchedulerTarget
{
    internal ManagementApplication? Application
    {
        get; private set;
    }
    internal string? ObjectId
    {
        get; private set;
    }
    internal bool IsTrigger
    {
        get; private set;
    }
    internal bool IsManual
    {
        get; private set;
    }
    internal bool IsLookup
    {
        get; private set;
    }
    internal bool IsRun
    {
        get; private set;
    }

    internal void Bind(ManagementApplication application, string objectId, bool trigger, bool manual = false, bool lookup = false, bool run = false)
    {
        if (Application is not null && (Application.ApplicationId != application.ApplicationId || ObjectId != objectId || IsTrigger != trigger
            || IsManual != manual || IsLookup != lookup || IsRun != run))
        {
            throw new InvalidOperationException("One scheduler operation scope has one exact native target.");
        }
        Application = application;
        ObjectId = objectId;
        IsTrigger = trigger;
        IsManual = manual;
        IsLookup = lookup;
        IsRun = run;
    }
}

internal sealed class SchedulerAuthorizationException : Exception
{
}
