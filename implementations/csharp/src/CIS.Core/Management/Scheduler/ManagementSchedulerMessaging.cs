using System.Globalization;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Security;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Management;

/// <summary>Strict bounded RM04 framing for one source event; no credentials or fan-out capsules are transported.</summary>
public sealed class ManagementSchedulerEventSubmissionCodec : IMessageCodec<ManagementSchedulerEventSubmission>
{
    /// <inheritdoc />
    public MessageContract Contract => new("cis.management.scheduler.event-submission", 1);
    /// <inheritdoc />
    public byte[] Encode(ManagementSchedulerEventSubmission value) => ManagementSchedulerWire.EncodeRequest(value);
    /// <inheritdoc />
    public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out ManagementSchedulerEventSubmission? value)
    {
        value = contract == Contract ? ManagementSchedulerWire.DecodeRequest<ManagementSchedulerEventSubmission>(json) : null;
        return value is not null;
    }
}

/// <summary>Strict small original-outcome notification; neither captured input nor business settings are included.</summary>
public sealed class ManagementSchedulerOutcomeIntentCodec : IMessageCodec<ManagementSchedulerOutcomeIntent>
{
    private static readonly ManagementSchedulerWireLimits Limits = new(maximumBodyBytes: 16 * 1024);
    /// <inheritdoc />
    public MessageContract Contract => new("cis.management.scheduler.original-outcome", 1);
    /// <inheritdoc />
    public byte[] Encode(ManagementSchedulerOutcomeIntent value) => ManagementSchedulerWire.EncodeRequest(value, Limits);
    /// <inheritdoc />
    public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out ManagementSchedulerOutcomeIntent? value)
    {
        value = contract == Contract ? ManagementSchedulerWire.DecodeRequest<ManagementSchedulerOutcomeIntent>(json, Limits) : null;
        return value is not null;
    }
}

/// <summary>Existing native capability names and exact resources used by the selected RM04 bridges.</summary>
public static class ManagementSchedulerDeliveryAuthority
{
    /// <summary>Actual source event admission capability; a body or retained producer never supplies it.</summary>
    public const string EventSubmit = "management.scheduler.events.submit";
    /// <summary>Actual original-outcome forwarding capability, also checked independently by native Management reporting.</summary>
    public const string OriginalReport = "management.scheduler.worker.original-report";

    /// <summary>Builds the existing exact source resource for native subscription policy.</summary>
    public static CapabilityTarget EventTarget(string managementApplication, string managementEnvironment, string applicationId, string triggerId)
        => Target(managementApplication, managementEnvironment, "management.scheduler.trigger", applicationId, triggerId);
    /// <summary>Builds the existing exact run resource for native subscription policy.</summary>
    public static CapabilityTarget OutcomeTarget(string managementApplication, string managementEnvironment, string applicationId, string runId)
        => Target(managementApplication, managementEnvironment, "management.scheduler.run", applicationId, runId);

    private static CapabilityTarget Target(string application, string environment, string resource, string applicationId, string id)
        => ManagementWire.IsUuid(applicationId) && ManagementWire.IsUuid(id)
            ? new(application, environment, resource, applicationId + "/" + id)
            : throw new ArgumentException("Use exact canonical Scheduler resource identities.");

    internal static async Task RequireAsync(MessageHandlerContext context, string application, string environment,
        string capability, CapabilityTarget target, CancellationToken token)
    {
        CallerContext? caller = context.Services.GetRequiredService<ICallerContextAccessor>().Current;
        if (caller?.ActorKind != SecurityActorKind.Application || caller.Application != application || caller.Environment != environment
            || !(await context.Services.GetRequiredService<ICapabilityAuthorizer>().AuthorizeAsync(capability, target, token).ConfigureAwait(false)).IsAllowed)
        {
            context.Transaction.MarkRollbackOnly("management.scheduler.delivery_denied");
            throw new UnauthorizedAccessException("The current native delivery owner is not authorized for this exact Scheduler resource.");
        }
    }
}

/// <summary>Secures a short RM04 ingress by the common native event port; original EventId bridges independent database completions.</summary>
/// <remarks>The subscription retains its existing inbox/retry ownership. No job callback is awaited and this handler never commits its borrowed transaction.</remarks>
public sealed class ManagementSchedulerEventMessageHandler : IMessageHandler<ManagementSchedulerEventSubmission>
{
    private readonly IManagementTriggerEventPort events;
    private readonly string sourceApplication;
    private readonly string sourceEnvironment;
    private readonly string managementApplication;
    private readonly string managementEnvironment;

    /// <summary>Captures actual locally trusted source/target selection and a borrowed genuinely authenticated native client.</summary>
    public ManagementSchedulerEventMessageHandler(IManagementTriggerEventPort events, string sourceApplication, string sourceEnvironment,
        string managementApplication, string managementEnvironment)
    {
        ArgumentNullException.ThrowIfNull(events);
        _ = new CapabilityTarget(sourceApplication, sourceEnvironment);
        _ = new CapabilityTarget(managementApplication, managementEnvironment);
        this.events = events;
        this.sourceApplication = sourceApplication;
        this.sourceEnvironment = sourceEnvironment;
        this.managementApplication = managementApplication;
        this.managementEnvironment = managementEnvironment;
    }

    /// <inheritdoc />
    public async Task HandleAsync(MessageHandlerContext context, ManagementSchedulerEventSubmission value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        _ = ManagementSchedulerWire.EncodeRequest(value);
        CapabilityTarget target = ManagementSchedulerDeliveryAuthority.EventTarget(managementApplication, managementEnvironment, value.ApplicationId, value.TriggerId);
        await ManagementSchedulerDeliveryAuthority.RequireAsync(context, sourceApplication, sourceEnvironment,
            ManagementSchedulerDeliveryAuthority.EventSubmit, target, cancellationToken).ConfigureAwait(false);
        ManagementSchedulerCallResult<ManagementSchedulerEventReceipt> result;
        try
        {
            result = await events.SubmitEventAsync(value.ApplicationId, value.TriggerId, value.Command, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            context.Transaction.MarkRollbackOnly("management.scheduler.event_handoff_unknown");
            throw;
        }
        await ManagementSchedulerDeliveryAuthority.RequireAsync(context, sourceApplication, sourceEnvironment,
            ManagementSchedulerDeliveryAuthority.EventSubmit, target, cancellationToken).ConfigureAwait(false);
        if (!result.Exchange.Success || result.Exchange.Value is not { } receipt || receipt.ApplicationId != value.ApplicationId
            || receipt.TriggerId != value.TriggerId || receipt.EventId != value.Command.EventId || receipt.Disposition is not ("accepted" or "replayed"))
        {
            context.Transaction.MarkRollbackOnly("management.scheduler.event_handoff_unconfirmed");
            throw new InvalidOperationException("Retain the original event until its native durable receipt is confirmed.");
        }
    }
}

/// <summary>Forwards already committed outcome intent through actual native reporting, independently of new Jobs admission.</summary>
/// <remarks>Broker mapping and the forwarding client's real credential need their own current grants. Stored executor metadata cannot impersonate either identity.</remarks>
public sealed class ManagementSchedulerOutcomeMessageHandler : IMessageHandler<ManagementSchedulerOutcomeIntent>
{
    private readonly IManagementSchedulerWorkerClient client;
    private readonly string managementApplication;
    private readonly string managementEnvironment;

    /// <summary>Captures the existing borrowed native client and actual Management policy target; no transport or worker is started.</summary>
    public ManagementSchedulerOutcomeMessageHandler(IManagementSchedulerWorkerClient client, string managementApplication, string managementEnvironment)
    {
        ArgumentNullException.ThrowIfNull(client);
        _ = new CapabilityTarget(managementApplication, managementEnvironment);
        this.client = client;
        this.managementApplication = managementApplication;
        this.managementEnvironment = managementEnvironment;
    }

    /// <inheritdoc />
    public async Task HandleAsync(MessageHandlerContext context, ManagementSchedulerOutcomeIntent value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        _ = new ManagementSchedulerOutcomeIntentCodec().Encode(value);
        CapabilityTarget target = ManagementSchedulerDeliveryAuthority.OutcomeTarget(managementApplication, managementEnvironment, value.ApplicationId, value.RunId);
        if (value.Report.Phase == "progress")
        {
            await ForwardAsync(context, value, value.Entered, target, cancellationToken).ConfigureAwait(false);
            await ForwardAsync(context, value, value.Report, target, cancellationToken).ConfigureAwait(false);
            return;
        }
        // Establish the committed original first: an old registration may have closed
        // before its in-memory entry report arrived. Its exact durable entry is then
        // recoverable under original-report authority without inventing a new entry.
        await ForwardAsync(context, value, value.Report, target, cancellationToken).ConfigureAwait(false);
        await ForwardAsync(context, value, value.Entered, target, cancellationToken).ConfigureAwait(false);
    }

    private async Task ForwardAsync(MessageHandlerContext context, ManagementSchedulerOutcomeIntent value,
        ManagementSchedulerAttemptReport report, CapabilityTarget target, CancellationToken cancellationToken)
    {
        await ManagementSchedulerDeliveryAuthority.RequireAsync(context, value.Executor.Application, value.Executor.Environment,
            ManagementSchedulerDeliveryAuthority.OriginalReport, target, cancellationToken).ConfigureAwait(false);
        ManagementSchedulerCallResult<ManagementReportReceipt> result;
        try
        {
            result = await client.ReportAttemptAsync(value.ApplicationId, value.RunId, value.AttemptId, report,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            context.Transaction.MarkRollbackOnly("management.scheduler.outcome_handoff_unknown");
            throw;
        }
        await ManagementSchedulerDeliveryAuthority.RequireAsync(context, value.Executor.Application, value.Executor.Environment,
            ManagementSchedulerDeliveryAuthority.OriginalReport, target, cancellationToken).ConfigureAwait(false);
        if (!result.Exchange.Success || result.Exchange.Value is not { } receipt || receipt.RegistrationId != value.RegistrationId
            || receipt.Stream != "scheduler-attempt" || receipt.SubmittedSequence != report.Sequence
            || receipt.Disposition is not ("accepted" or "replayed")
            || !long.TryParse(receipt.AcceptedSequence, NumberStyles.None, CultureInfo.InvariantCulture, out long accepted)
            || accepted < long.Parse(report.Sequence, CultureInfo.InvariantCulture)
                && !(report.Phase == "progress" && receipt.Disposition == "replayed" && accepted >= 2))
        {
            context.Transaction.MarkRollbackOnly("management.scheduler.outcome_handoff_unconfirmed");
            throw new InvalidOperationException("Retain the original committed outcome intent until its exact native receipt is confirmed.");
        }
    }
}
