using CIS.Management;
using CIS.Management.Wire;
using CIS.RestClient;
using CIS.RestClient.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport;

namespace CIS.Tests.UnitTests.Management;

public sealed partial class ManagementSchedulerClientTests
{
    private static ManagementSchedulerTriggerCommand TriggerCommand() => new(1, TriggerId,
        new("Updates", new("Demo.CountryData", "triggerProvider", "customer-service", "trigger.daily", "1")), "Add trigger");

    [TestMethod]
    public async Task EveryAdministrativeBodyUsesTheDeclaredCommandWireEncoding()
    {
        var codec = new ManagementSchedulerContentCodec();
        async Task VerifyAsync<T>(T command) where T : class
        {
            using var stream = new MemoryStream();
            await codec.EncodeAsync(RestBody.Json(command), stream, CancellationToken.None);
            CollectionAssert.AreEqual(ManagementSchedulerWire.EncodeRequest(command), stream.ToArray());
            Assert.IsNotNull(ManagementSchedulerWire.DecodeRequest<T>(stream.ToArray()));
            Assert.IsTrue(stream.CanWrite);
        }

        await VerifyAsync(TriggerCommand());
        await VerifyAsync(RequestValue<ManagementSchedulerTaskCommand>("scheduler-task-command-passive-exact-settings"));
        await VerifyAsync(new ManagementSchedulerStateCommand(1, "enable", "Enable"));
        await VerifyAsync(RequestValue<ManagementSchedulerTaskPreviewCommand>("scheduler-preview-side-effect-free-exact-whole-draft"));
        await VerifyAsync(new ManagementSchedulerCalendarPreviewCommand(1,
            RequestValue<ManagementSchedulerCalendar>("scheduler-calendar-daily-exact-time-only"), Time));
        await VerifyAsync(RequestValue<ManagementSchedulerEventCommand>("scheduler-event-command-retains-correlation-scalars"));
        await VerifyAsync(new ManagementSchedulerManualRunCommand(1, EventId, "Requested run"));
        await VerifyAsync(RequestValue<ManagementSchedulerAttemptCommand>("scheduler-attempt-command-retains-native-acquisition"));
        await VerifyAsync(new ManagementSchedulerAttemptReport(1, "2", Time, "progress", Progress: new("1", "3", "Working")));

        using var rejected = new MemoryStream();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            codec.EncodeAsync(RestBody.Text("{}"), rejected, CancellationToken.None).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            codec.EncodeAsync(RestBody.Json(Actor), rejected, CancellationToken.None).AsTask());
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            codec.EncodeAsync(RestBody.Json(TriggerCommand()), rejected, new(true)).AsTask());
        Assert.AreEqual(0L, rejected.Length);
    }

    [TestMethod]
    public async Task ResponseLimitsIncludeTrailingBytesWithoutTakingStreamOwnership()
    {
        var receipt = new ManagementReportReceipt(Registration, "scheduler-attempt", "2", "2", "accepted", Time);
        byte[] bytes = ManagementSchedulerWire.EncodeResponse(receipt);
        var codec = new ManagementSchedulerContentCodec(new(maximumBodyBytes: bytes.Length));
        using var exact = new MemoryStream(bytes);
        Assert.IsFalse(codec.CanDecode(typeof(ManagementReportReceipt), RestResponseFormat.Text));
        Assert.IsFalse(codec.CanDecode(typeof(ManagementSchedulerActor), RestResponseFormat.Json));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            codec.DecodeAsync<ManagementSchedulerActor>(exact, RestResponseFormat.Json, CancellationToken.None).AsTask());
        Assert.AreEqual(0L, exact.Position);
        var decoded = await codec.DecodeAsync<ManagementReportReceipt>(exact, RestResponseFormat.Json, CancellationToken.None);
        Assert.AreEqual(receipt, decoded.Value);
        Assert.IsTrue(exact.CanRead);

        using var padded = new MemoryStream([.. bytes, (byte)' ']);
        await Assert.ThrowsExactlyAsync<RestResponseLimitException>(() =>
            codec.DecodeAsync<ManagementReportReceipt>(padded, RestResponseFormat.Json, CancellationToken.None).AsTask());
        Assert.IsTrue(padded.CanRead);
    }

    [TestMethod]
    public async Task AdministrativeDecisionsMustMatchTheSelectedRouteAndCommand()
    {
        const string key = "change_2";
        const string tag = "\"v1\"";
        await using var endpoint = new SchedulerEndpoint();
        var client = endpoint.Client;
        var original = ResponseValue<ManagementSchedulerOperationResult>("scheduler-original-commit-survives-current-cleanup");

        void Reply(string family, string objectId, string kind)
        {
            endpoint.Reply(original with
            {
                Operation = original.Operation with
                {
                    Name = family,
                    Key = key
                },
                Result = original.Result! with
                {
                    Kind = kind,
                    ObjectId = objectId
                }
            });
        }

        var enable = new ManagementSchedulerStateCommand(1, "enable", "Enable");
        var activate = new ManagementSchedulerStateCommand(1, "activate", "Activate");
        Reply(ManagementSchedulerOperations.TriggerWrite, TriggerId, "triggerCreated");
        Assert.IsTrue((await client.CreateTriggerAsync(AppId, key, TriggerCommand())).Exchange.Success);
        RejectForeign(await client.UpdateTriggerAsync(AppId, TriggerId, key, tag, TriggerCommand()));
        Reply(ManagementSchedulerOperations.TriggerWrite, TriggerId, "triggerUpdated");
        Assert.IsTrue((await client.UpdateTriggerAsync(AppId, TriggerId, key, tag, TriggerCommand())).Exchange.Success);
        Reply(ManagementSchedulerOperations.TriggerWrite, TriggerId, "triggerStateChanged");
        Assert.IsTrue((await client.ChangeTriggerStateAsync(AppId, TriggerId, key, tag, enable)).Exchange.Success);

        Reply(ManagementSchedulerOperations.TaskWrite, TaskId, "taskActivated");
        Assert.IsTrue((await client.ChangeTaskStateAsync(AppId, TaskId, key, tag, activate)).Exchange.Success);
        RejectForeign(await client.ChangeTaskStateAsync(AppId, TaskId, key, tag, enable));
        Reply(ManagementSchedulerOperations.TaskWrite, TaskId, "taskStateChanged");
        Assert.IsTrue((await client.ChangeTaskStateAsync(AppId, TaskId, key, tag, enable)).Exchange.Success);
        Assert.IsTrue((await client.ChangeTaskStateAsync(AppId, TaskId, key, tag, activate)).Exchange.Success);
        Reply(ManagementSchedulerOperations.TaskWrite, TaskId, "manualRunAdmitted");
        Assert.IsTrue((await client.RunTaskNowAsync(AppId, TaskId, key, tag, new(1, EventId, "Run now"))).Exchange.Success);

        Reply(ManagementSchedulerOperations.RunWrite, RunId, "cancellationRequested");
        Assert.IsTrue((await client.CancelRunAsync(AppId, RunId, key, new(1, "cancel", "Stop run"))).Exchange.Success);
        Reply(ManagementSchedulerOperations.RunWrite, RunId, "taskStateChanged");
        RejectForeign(await client.GetRunOperationAsync(AppId, RunId, key));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("Access denied")]
    public async Task CatalogAndConfigurationProblemsRetainOnlyTheMatchingHttpStatus(string? detail)
    {
        var options = OptionsFor();
        var catalog = new ManagementProblem("about:blank", "Refused", 403, "catalog.refused", detail);
        var config = new ManagementConfigurationProblem("about:blank", "Refused", 409, "configuration.refused", detail);
        byte[] bytes = ManagementWire.EncodeResponse(catalog);
        int status = 403;
        string media = "application/problem+json";
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(status, new MemoryStream(bytes), media: media)))));
        var client = new ManagementSchedulerClient(rest, options);
        var key = ResponseValue<ManagementCapabilityDefinition>("scheduler-capability-logical-job-definition").Key;
        var first = await client.GetCapabilityDefinitionAsync(AppId, key);
        Assert.AreEqual(catalog, first.Problem);
        Assert.IsFalse(first.Exchange.Success);

        bytes = ManagementConfigurationWire.EncodeResponse(config);
        var mismatch = await client.GetBindingActionsAsync(AppId, "customer.settings", "1");
        Assert.IsNull(mismatch.Problem);
        Assert.AreEqual(403, mismatch.Exchange.Context.HttpStatusCode);
        status = 409;
        var conflict = await client.GetBindingActionsAsync(AppId, "customer.settings", "1");
        Assert.AreEqual(config, conflict.Problem);
        Assert.IsFalse(conflict.Exchange.Success);

        foreach (string other in new[] { "application/json", "not a media type" })
        {
            media = other;
            var response = await client.GetBindingActionsAsync(AppId, "customer.settings", "1");
            Assert.IsNull(response.Problem);
            Assert.AreEqual(409, response.Exchange.Context.HttpStatusCode);
        }
    }
}
