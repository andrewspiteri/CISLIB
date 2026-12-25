using CIS.Management;
using CIS.Management.Wire;
using CIS.RestClient;
using CIS.RestClient.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport;

namespace CIS.Tests.UnitTests.Management;

public sealed partial class ManagementSchedulerClientTests
{
    private static readonly ManagementSchedulerActor Actor = new("operator", "issuer", "operator-id");

    private sealed class SchedulerEndpoint : IAsyncDisposable
    {
        private readonly HttpRestClient rest;

        public SchedulerEndpoint()
        {
            var options = OptionsFor();
            rest = new HttpRestClient(NativeFor(options, new Handler((request, _) =>
            {
                Path = new Uri(request.Url).AbsolutePath;
                return ValueTask.FromResult<IRestResponse>(new Response(Status, new MemoryStream(Body), media: Media));
            })));
            Client = new ManagementSchedulerClient(rest, options);
        }

        public ManagementSchedulerClient Client
        {
            get;
        }
        public string Path { get; private set; } = "";
        public int Status { get; set; } = 200;
        public string? Media { get; set; } = "application/json";
        public byte[] Body { get; private set; } = [];
        public void Reply<T>(T value) where T : class => Body = ManagementSchedulerWire.EncodeResponse(value);
        public ValueTask DisposeAsync() => rest.DisposeAsync();
    }

    private static void RejectForeign<T>(ManagementSchedulerCallResult<T> result) where T : class
    {
        Assert.AreEqual(RestFailureKind.InvalidResponse, result.Exchange.Context.FailureKind);
        Assert.IsNull(result.Exchange.Value);
    }

    [TestMethod]
    public async Task TriggerAndTaskQueriesRejectForeignPageEntriesAndSubstitutedIdentities()
    {
        await using var endpoint = new SchedulerEndpoint();
        var client = endpoint.Client;
        var definition = RequestValue<ManagementSchedulerTaskCommand>("scheduler-task-command-passive-exact-settings").Definition;
        var task = new ManagementSchedulerTask(AppId, TaskId, "2", "1", "\"t1\"", definition, "pending", Actor, Time);
        var trigger = new ManagementSchedulerTrigger(AppId, TriggerId, "1", "\"s1\"",
            new("Updates", new("Demo.CountryData", "triggerProvider", "customer-service", "trigger.daily", "1")), "enabled", Actor, Time);
        endpoint.Reply(new ManagementPage<ManagementSchedulerTrigger>([trigger]));
        Assert.IsTrue((await client.ListTriggersAsync(AppId)).Exchange.Success);
        RejectForeign(await client.ListTriggersAsync(Source, new(1)));
        endpoint.Reply(trigger);
        Assert.IsTrue((await client.GetTriggerAsync(AppId, TriggerId)).Exchange.Success);
        RejectForeign(await client.GetTriggerAsync(AppId, TaskId));
        RejectForeign(await client.GetTriggerAsync(Source, TriggerId));

        endpoint.Reply(new ManagementPage<ManagementSchedulerTask>([task]));
        Assert.IsTrue((await client.ListTasksAsync(AppId)).Exchange.Success);
        RejectForeign(await client.ListTasksAsync(Source, new(1)));
        endpoint.Reply(task);
        var selected = await client.GetTaskAsync(AppId, TaskId);
        Assert.AreEqual("2", selected.Exchange.Value?.DesiredRevision);
        Assert.AreEqual("1", selected.Exchange.Value?.ActiveRevision);
        RejectForeign(await client.GetTaskAsync(Source, TaskId));
        RejectForeign(await client.GetTaskAsync(AppId, EventId));
        foreach (var media in new[] { null, "application/problem+json", "invalid" })
        {
            endpoint.Media = media;
            RejectForeign(await client.GetTaskAsync(AppId, TaskId));
        }
    }

    [TestMethod]
    public async Task EventSubmissionReceiptAndDetailsShareTheSameThreePartIdentity()
    {
        await using var endpoint = new SchedulerEndpoint();
        var client = endpoint.Client;
        var command = RequestValue<ManagementSchedulerEventCommand>("scheduler-event-command-retains-correlation-scalars");
        var receipt = ResponseValue<ManagementSchedulerEventReceipt>("scheduler-receipt-authoritative-zero-run-selection");
        endpoint.Reply(receipt);
        var submitted = await client.SubmitEventAsync(AppId, TriggerId, command);
        Assert.AreEqual(0, submitted.Exchange.Value?.RunCount);
        StringAssert.EndsWith(endpoint.Path, $"/triggers/{TriggerId}/events");
        Assert.IsTrue((await client.GetEventReceiptAsync(AppId, TriggerId, EventId)).Exchange.Success);
        StringAssert.EndsWith(endpoint.Path, $"/triggers/{TriggerId}/events/{EventId}/receipt");
        RejectForeign(await client.GetEventReceiptAsync(Source, TriggerId, EventId));
        RejectForeign(await client.GetEventReceiptAsync(AppId, TaskId, EventId));
        RejectForeign(await client.GetEventReceiptAsync(AppId, TriggerId, RunId));

        var observed = new ManagementSchedulerEvent(AppId, TriggerId, EventId, Time, Time, command.Contract, Actor, "withheld");
        endpoint.Reply(observed);
        Assert.IsTrue((await client.GetEventAsync(AppId, TriggerId, EventId)).Exchange.Success);
        RejectForeign(await client.GetEventAsync(Source, TriggerId, EventId));
        RejectForeign(await client.GetEventAsync(AppId, TaskId, EventId));
        RejectForeign(await client.GetEventAsync(AppId, TriggerId, RunId));
    }

    [TestMethod]
    public async Task WorkerReadsAndRunHistoryMustRetainExactRunAndApplication()
    {
        await using var endpoint = new SchedulerEndpoint();
        var client = endpoint.Client;
        var detail = ResponseValue<ManagementSchedulerRunDetail>("scheduler-run-detail-attempt-page-has-continuation");
        endpoint.Reply(detail);
        Assert.IsTrue((await client.GetRunAsync(AppId, RunId)).Exchange.Success);
        RejectForeign(await client.GetRunAsync(Source, RunId));
        RejectForeign(await client.GetRunAsync(AppId, EventId));
        var attempt = ResponseValue<ManagementSchedulerAttempt>("scheduler-attempt-observes-acquisition-and-monotonic-duration");
        endpoint.Reply(new ManagementPage<ManagementSchedulerAttempt>([attempt]));
        Assert.IsTrue((await client.GetAttemptsAsync(AppId, RunId)).Exchange.Success);
        RejectForeign(await client.GetAttemptsAsync(AppId, TaskId, new(1)));
        endpoint.Reply(new ManagementPage<ManagementSchedulerRun>([detail.Run]));
        Assert.IsTrue((await client.GetReadyRunsAsync(Registration)).Exchange.Success);
        StringAssert.EndsWith(endpoint.Path, $"/registrations/{Registration}/scheduler/ready-runs");
        Assert.IsTrue((await client.GetReadyRunsAsync(Registration, new(1))).Exchange.Success);
        endpoint.Reply(ResponseValue<ManagementSchedulerRunCapsule>("scheduler-capsule-existing-command-and-original-business-key"));
        Assert.IsTrue((await client.GetRunCapsuleAsync(Registration, RunId)).Exchange.Success);
        RejectForeign(await client.GetRunCapsuleAsync(Registration, TaskId));
    }

    [TestMethod]
    public async Task WorkerAdmissionAndReportCannotSubstituteOwnershipOrAcknowledgedSequence()
    {
        await using var endpoint = new SchedulerEndpoint();
        var client = endpoint.Client;
        var command = RequestValue<ManagementSchedulerAttemptCommand>("scheduler-attempt-command-retains-native-acquisition");
        var attempt = ResponseValue<ManagementSchedulerAttempt>("scheduler-attempt-observes-acquisition-and-monotonic-duration");
        endpoint.Reply(new ManagementSchedulerAttemptAdmission("admitted", Attempt: attempt));
        Assert.IsTrue((await client.AdmitAttemptAsync(AppId, RunId, command)).Exchange.Success);
        Assert.IsTrue((await client.AdmitAttemptAsync(AppId, RunId, command with
        {
            EffectivePolicy = attempt.EffectivePolicy
        })).Exchange.Success);
        RejectForeign(await client.AdmitAttemptAsync(AppId, EventId, command));
        RejectForeign(await client.AdmitAttemptAsync(AppId, RunId, command with
        {
            EffectivePolicy = "policy-2"
        }));
        foreach (var other in new[]
        {
            attempt with { AttemptId = Source }, attempt with { RegistrationId = Source }, attempt with { Role = "initial" },
            attempt with { Build = new("updated", attempt.Build.BuildId, attempt.Build.HandlerId) }, attempt with { AcquisitionId = Source }
        })
        {
            endpoint.Reply(new ManagementSchedulerAttemptAdmission("replayed", Attempt: other));
            RejectForeign(await client.AdmitAttemptAsync(AppId, RunId, command));
        }
        endpoint.Reply(new ManagementSchedulerAttemptAdmission("denied", ReasonCode: "policy"));
        Assert.AreEqual("denied", (await client.AdmitAttemptAsync(AppId, RunId, command)).Exchange.Value?.Disposition);

        var report = new ManagementSchedulerAttemptReport(1, "2", Time, "progress", Progress: new("1", "3", "Working"));
        var receipt = new ManagementReportReceipt(command.RegistrationId, "scheduler-attempt", "2", "2", "accepted", Time);
        endpoint.Reply(receipt);
        Assert.IsTrue((await client.ReportAttemptAsync(AppId, RunId, attempt.AttemptId, report)).Exchange.Success);
        foreach (var other in new[]
        {
            receipt with { Stream = "observation" }, receipt with { SubmittedSequence = "1" }, receipt with { AcceptedSequence = "3" }
        })
        {
            endpoint.Reply(other);
            RejectForeign(await client.ReportAttemptAsync(AppId, RunId, attempt.AttemptId, report));
        }
    }
}
