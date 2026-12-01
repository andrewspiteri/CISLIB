using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CIS.CommonTesting;
using CIS.Management;
using CIS.Management.Hosting;
using CIS.Management.Wire;
using CIS.RestClient;
using CIS.RestClient.Hosting;
using CIS.RestClient.Http;
using CIS.Tests.UnitTests.RestClient;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementSchedulerClientTests
{
    private const string TriggerId = "22222222-2222-2222-2222-222222222222";
    private const string TaskId = "33333333-3333-3333-3333-333333333333";
    private const string EventId = "44444444-4444-4444-4444-444444444444";
    private const string RunId = "55555555-5555-5555-5555-555555555555";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConsumerDiscoveryUsesBoundedNativeReadsAndRetainsTheActualPublisher(bool providers)
    {
        string sample = providers ? "scheduler-provider-choice-page-retains-cross-application-identity"
            : "scheduler-available-trigger-page-retains-source-application";
        byte[] body = CaseBytes(sample);
        int calls = 0;
        await using RestHttpLocalServer server = await RestHttpLocalServer.StartAsync(async context =>
        {
            calls++;
            Assert.AreEqual("GET", context.Request.Method);
            Assert.AreEqual("/tenant/control/management/v1/applications/" + AppId + "/scheduler/"
                + (providers ? "available-trigger-providers" : "available-triggers"), context.Request.Path.Value);
            Assert.AreEqual("2", context.Request.Query["pageSize"].Single());
            Assert.AreEqual("publisher-page-2", context.Request.Query["cursor"].Single());
            Assert.IsFalse(context.Request.Headers.ContainsKey("Idempotency-Key"));
            Assert.IsFalse(context.Request.Headers.ContainsKey("If-Match"));
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        });
        ManagementSchedulerClientOptions options = OptionsFor();
        RestClientOptions native = NativeFor(options);
        native.AllowedOrigins.Add(new Uri(server.Address).GetLeftPart(UriPartial.Authority));
        native.Handlers.Add(new LocalTransport(server.Address));
        await using var rest = new HttpRestClient(native);
        IManagementSchedulerDiscoveryClient client = new ManagementSchedulerClient(rest, options);
        var page = new ManagementPageRequest(2, "publisher-page-2");
        if (providers)
        {
            var result = await client.ListAvailableTriggerProvidersAsync(AppId, page);
            Assert.IsTrue(result.Exchange.Success, result.Exchange.ErrorMessage);
            Assert.AreEqual("99999999-9999-9999-9999-999999999999", result.Exchange.Value!.Items.Single().ApplicationId);
        }
        else
        {
            var result = await client.ListAvailableTriggersAsync(AppId, page);
            Assert.IsTrue(result.Exchange.Success, result.Exchange.ErrorMessage);
            Assert.AreEqual("99999999-9999-9999-9999-999999999999", result.Exchange.Value!.Items.Single().ApplicationId);
        }
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("scheduler-provider-choice-rejects-non-uuid-publisher")]
    [DataRow("scheduler-provider-choice-rejects-non-provider-kind")]
    [DataRow("scheduler-provider-choice-rejects-incomplete-event-contract")]
    public async Task AvailableProviderReadsRejectInvalidActualPublisherOrDefinitionInsideTheNativeResponse(string sample)
    {
        byte[] row = CaseBytes(sample);
        byte[] body = Encoding.UTF8.GetBytes("{\"items\":[" + Encoding.UTF8.GetString(row) + "]}");
        ManagementSchedulerClientOptions options = OptionsFor();
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(200, new MemoryStream(body))))));
        var result = await new ManagementSchedulerClient(rest, options).ListAvailableTriggerProvidersAsync(AppId);
        Assert.AreEqual(RestFailureKind.InvalidResponse, result.Exchange.Context.FailureKind);
        Assert.IsNull(result.Exchange.Value);
    }

    [TestMethod]
    public async Task AvailableTriggerReadsRejectKnownNonProviderKeysWhileKeepingFutureMetadataInert()
    {
        JsonObject page = JsonNode.Parse(CaseBytes("scheduler-available-trigger-page-retains-source-application"))!.AsObject();
        page["items"]![0]!["definition"]!["provider"]!["kind"] = "job";
        byte[] body = Encoding.UTF8.GetBytes(page.ToJsonString());
        Assert.IsNotNull(ManagementSchedulerWire.DecodeResponse<ManagementPage<ManagementSchedulerTrigger>>(body),
            "The existing observation codec continues to retain bounded response metadata without interpreting it as authority.");
        ManagementSchedulerClientOptions options = OptionsFor();
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(200, new MemoryStream(body))))));
        var client = new ManagementSchedulerClient(rest, options);
        var result = await client.ListAvailableTriggersAsync(AppId);
        Assert.AreEqual(RestFailureKind.InvalidResponse, result.Exchange.Context.FailureKind);
        Assert.IsNull(result.Exchange.Value);

        page["items"]![0]!["definition"]!["provider"]!["kind"] = "futureProvider";
        body = Encoding.UTF8.GetBytes(page.ToJsonString());
        var future = await client.ListAvailableTriggersAsync(AppId);
        Assert.IsTrue(future.Exchange.Success, future.Exchange.ErrorMessage);
        Assert.AreEqual("futureProvider", future.Exchange.Value!.Items.Single().Definition.Provider.Kind);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DiscoveryDeadlineJoinsTheActualNativeResponseOwnerBeforeReturning(bool providers)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var cleaning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] body = CaseBytes(providers ? "scheduler-provider-choice-page-retains-cross-application-identity"
            : "scheduler-available-trigger-page-retains-source-application");
        var stream = new HeldCleanup(body, cleaning, release);
        ManagementSchedulerClientOptions options = OptionsFor();
        options.Timeout = TimeSpan.FromSeconds(1);
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(200, stream)))), clock: clock);
        IManagementSchedulerDiscoveryClient client = new ManagementSchedulerClient(rest, options, clock: clock);
        Task<RestFailureKind> call = FailureAsync();
        try
        {
            await cleaning.Task.WaitAsync(Deadline);
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.IsFalse(call.IsCompleted, "A discovery timeout must join actual response disposal.");
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.AreEqual(RestFailureKind.Timeout, await call.WaitAsync(Deadline));

        async Task<RestFailureKind> FailureAsync()
        {
            if (providers)
            {
                var result = await client.ListAvailableTriggerProvidersAsync(AppId);
                Assert.IsNull(result.Exchange.Value);
                Assert.IsNull(result.OperationKey);
                return result.Exchange.Context.FailureKind;
            }

            var triggers = await client.ListAvailableTriggersAsync(AppId);
            Assert.IsNull(triggers.Exchange.Value);
            Assert.IsNull(triggers.OperationKey);
            return triggers.Exchange.Context.FailureKind;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OptionalWorkerObservationUsesActualNativeTransportWithoutAdministrativeKeysOrNewAttemptIdentity(bool waiting)
    {
        int calls = 0;
        ManagementSchedulerRun run = ResponseValue<ManagementSchedulerRun>("scheduler-run-attempt-counter-is-lossless");
        await using RestHttpLocalServer server = await RestHttpLocalServer.StartAsync(async context =>
        {
            calls++;
            Assert.AreEqual(waiting ? "PUT" : "GET", context.Request.Method);
            Assert.IsFalse(context.Request.Headers.ContainsKey("Idempotency-Key"));
            if (waiting)
            {
                Assert.IsTrue(context.Request.Path.Value!.EndsWith("/runs/" + run.RunId + "/waiting", StringComparison.Ordinal));
                using var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body, context.RequestAborted);
                ManagementSchedulerWaitingObservation command = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerWaitingObservation>(body.ToArray())!;
                Assert.AreEqual("noCompatibleWorkerVersion", command.ReasonCode);
            }
            else
            {
                Assert.IsTrue(context.Request.Path.Value!.EndsWith("/responsibilities", StringComparison.Ordinal));
            }
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(waiting ? ManagementSchedulerWire.EncodeResponse(run)
                : ManagementSchedulerWire.EncodeResponse(new ManagementPage<ManagementSchedulerRun>([run])), context.RequestAborted);
        });
        ManagementSchedulerClientOptions options = OptionsFor();
        RestClientOptions native = NativeFor(options);
        native.AllowedOrigins.Add(new Uri(server.Address).GetLeftPart(UriPartial.Authority));
        native.Handlers.Add(new LocalTransport(server.Address));
        await using var rest = new HttpRestClient(native);
        IManagementSchedulerWorkerObservationClient client = new ManagementSchedulerClient(rest, options);
        if (waiting)
        {
            var response = await client.ReportWaitingAsync(Registration, run.RunId, new(1, "noCompatibleWorkerVersion"));
            Assert.IsTrue(response.Exchange.Success, response.Exchange.ErrorMessage);
            Assert.AreEqual(run.RunId, response.Exchange.Value!.RunId);
        }
        else
        {
            var response = await client.GetResponsibilitiesAsync(Registration);
            Assert.IsTrue(response.Exchange.Success, response.Exchange.ErrorMessage);
            Assert.AreEqual(run.RunId, response.Exchange.Value!.Items.Single().RunId);
        }
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("progress", "3", "2", "replayed", "valid", true)]
    [DataRow("settled", "3", "99", "accepted", "valid", true)]
    [DataRow("settled", "3", "99", "replayed", "valid", true)]
    [DataRow("entered", "3", "99", "accepted", "valid", false)]
    [DataRow("progress", "5", "20", "replayed", "valid", true)]
    [DataRow("progress", "5", "20", "accepted", "valid", false)]
    [DataRow("progress", "5", "2", "accepted", "valid", false)]
    [DataRow("settled", "3", "2", "accepted", "valid", false)]
    [DataRow("settled", "3", "99", "future", "valid", false)]
    [DataRow("settled", "3", "99", "accepted", "stream", false)]
    [DataRow("settled", "3", "99", "accepted", "registration", false)]
    [DataRow("entered", "2", "4", "accepted", "valid", true)]
    [DataRow("entered", "2", "20", "replayed", "valid", true)]
    [DataRow("entered", "2", "1", "replayed", "valid", false)]
    [DataRow("entered", "2", "4", "future", "valid", false)]
    [DataRow("entered", "2", "4", "accepted", "stream", false)]
    [DataRow("entered", "2", "4", "accepted", "submitted", false)]
    [DataRow("entered", "2", "4", "accepted", "entry-payload", false)]
    [DataRow("settled", "4", "20", "accepted", "cleanup", true)]
    [DataRow("settled", "4", "20", "replayed", "cleanup", true)]
    [DataRow("settled", "4", "3", "replayed", "cleanup", false)]
    [DataRow("settled", "5", "20", "accepted", "cleanup", false)]
    [DataRow("settled", "4", "20", "accepted", "cleanup-unsettled", false)]
    [DataRow("interrupted", "2", "20", "replayed", "valid", false)]
    public async Task NativeReportTransportRetainsCoalescedAndOlderTerminalFactsWithoutAcceptingUnrelatedEchoes(
        string phase, string submitted, string accepted, string disposition, string scenario, bool success)
    {
        int calls = 0;
        var body = new JsonObject
        {
            ["registrationId"] = scenario == "registration" ? Guid.Empty.ToString("D") : Registration,
            ["stream"] = scenario == "stream" ? "inventory" : "scheduler-attempt",
            ["submittedSequence"] = scenario == "submitted" ? "99" : submitted,
            ["acceptedSequence"] = accepted,
            ["disposition"] = disposition,
            ["receivedAtUtc"] = Time
        };
        await using RestHttpLocalServer server = await RestHttpLocalServer.StartAsync(async context =>
        {
            calls++;
            Assert.AreEqual("PUT", context.Request.Method);
            Assert.IsTrue(context.Request.Path.Value!.EndsWith("/attempts/" + EventId + "/report", StringComparison.Ordinal));
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(body.ToJsonString()), context.RequestAborted);
        });
        ManagementSchedulerClientOptions options = OptionsFor();
        RestClientOptions native = NativeFor(options);
        native.AllowedOrigins.Add(new Uri(server.Address).GetLeftPart(UriPartial.Authority));
        native.Handlers.Add(new LocalTransport(server.Address));
        await using var rest = new HttpRestClient(native);
        var report = new ManagementSchedulerAttemptReport(1, submitted, Time, phase,
            BusinessOutcome: phase == "settled" || scenario == "entry-payload" ? "succeeded" : null,
            BusinessCompletion: phase == "settled" ? scenario.StartsWith("cleanup", StringComparison.Ordinal) ? "unknown" : "committed" : null,
            CallbackSettled: phase == "settled" ? scenario != "cleanup-unsettled" : null,
            CleanupSucceeded: phase == "settled" ? true : null,
            Progress: phase == "progress" ? new("1", "10") : null);
        var result = await new ManagementSchedulerClient(rest, options).ReportAttemptAsync(AppId, RunId, EventId, report);
        Assert.AreEqual(success, result.Exchange.Success, result.Exchange.ErrorMessage);
        if (success)
        {
            Assert.AreEqual(accepted, result.Exchange.Value!.AcceptedSequence);
            Assert.AreEqual(submitted, result.Exchange.Value.SubmittedSequence);
        }
        else
        {
            Assert.AreEqual(RestFailureKind.InvalidResponse, result.Exchange.Context.FailureKind);
        }
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task OriginalCreateUpdateAndLookupUseExactNativeRoutesHeadersAndRetainSeparateCompletionFacts()
    {
        int calls = 0;
        ManagementSchedulerOperationResult original = ResponseValue<ManagementSchedulerOperationResult>("scheduler-original-commit-survives-current-cleanup");
        await using RestHttpLocalServer server = await RestHttpLocalServer.StartAsync(async context =>
        {
            int index = calls++;
            Assert.AreEqual("/tenant/control/management/v1/applications/" + AppId + "/scheduler/tasks"
                + (index == 0 ? "" : "/" + TaskId + (index == 2 ? "/operations/original_1" : "")), context.Request.Path.Value);
            Assert.AreEqual(index == 0 ? "POST" : index == 1 ? "PUT" : "GET", context.Request.Method);
            if (index < 2)
            {
                Assert.AreEqual(index == 0 ? "original_1" : "update_1", context.Request.Headers["Idempotency-Key"].Single());
                Assert.AreEqual(index == 0 ? "*" : "", context.Request.Headers.IfNoneMatch.ToString());
                Assert.AreEqual(index == 1 ? "\"task-1\"" : "", context.Request.Headers.IfMatch.ToString());
                using var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body, context.RequestAborted);
                Assert.IsNotNull(ManagementSchedulerWire.DecodeRequest<ManagementSchedulerTaskCommand>(body.ToArray()));
            }
            context.Response.ContentType = "application/json";
            var response = index == 1 ? original with
            {
                Operation = original.Operation with
                {
                    Key = "update_1"
                },
                Result = original.Result! with
                {
                    Kind = "taskUpdated"
                }
            } : original;
            await context.Response.Body.WriteAsync(ManagementSchedulerWire.EncodeResponse(response), context.RequestAborted);
        });
        ManagementSchedulerClientOptions options = OptionsFor();
        RestClientOptions native = NativeFor(options);
        native.AllowedOrigins.Add(new Uri(server.Address).GetLeftPart(UriPartial.Authority));
        native.Handlers.Add(new LocalTransport(server.Address));
        await using var rest = new HttpRestClient(native);
        var client = new ManagementSchedulerClient(rest, options);
        ManagementSchedulerTaskCommand command = RequestValue<ManagementSchedulerTaskCommand>("scheduler-task-command-passive-exact-settings");
        Assert.IsTrue((await client.CreateTaskAsync(AppId, "original_1", command)).Exchange.Success);
        Assert.IsTrue((await client.UpdateTaskAsync(AppId, TaskId, "update_1", "\"task-1\"", command)).Exchange.Success);
        var found = await client.GetTaskOperationAsync(AppId, TaskId, "original_1");
        Assert.IsTrue(found.Exchange.Success, found.Exchange.ErrorMessage);
        Assert.AreEqual("committed", found.Exchange.Value!.OriginalCompletion);
        Assert.IsFalse(found.Exchange.Value.AttemptCompletion!.CleanupSucceeded);
        Assert.AreEqual(3, calls);
    }

    [TestMethod]
    [DataRow("key")]
    [DataRow("family")]
    [DataRow("object")]
    [DataRow("application")]
    public async Task ForeignOperationFactsAreRejectedInsideTheNativeOwnerWithoutLosingCallerKey(string mismatch)
    {
        ManagementSchedulerOperationResult original = ResponseValue<ManagementSchedulerOperationResult>("scheduler-original-commit-survives-current-cleanup");
        original = mismatch switch
        {
            "key" => original with { Operation = original.Operation with { Key = "another-key" } },
            "family" => original with { Operation = original.Operation with { Name = ManagementSchedulerOperations.TriggerWrite } },
            "application" => original with { Result = original.Result! with { ApplicationId = EventId } },
            _ => original with { Result = original.Result! with { ObjectId = EventId } }
        };
        ManagementSchedulerClientOptions options = OptionsFor();
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(200, new MemoryStream(ManagementSchedulerWire.EncodeResponse(original)))))));
        var result = await new ManagementSchedulerClient(rest, options).GetTaskOperationAsync(AppId, TaskId, "original_1");
        Assert.AreEqual(RestFailureKind.InvalidResponse, result.Exchange.Context.FailureKind);
        Assert.AreEqual("original_1", result.OperationKey);
        Assert.IsNull(result.Exchange.Value);
    }

    [TestMethod]
    public async Task UncertainWriteKeepsTheOriginalProblemAndKeyWithoutAutomaticReplay()
    {
        int calls = 0;
        ManagementSchedulerClientOptions options = OptionsFor();
        options.ReadRetryPolicy = RestRetryPolicy.TransientHttp;
        var problem = new ManagementSchedulerProblem("about:blank", "Original outcome unknown", 503,
            "scheduler.operation_unknown", Operation: new(ManagementSchedulerOperations.TaskWrite, "actual-resolved-scope", "original_1"));
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
        {
            calls++;
            return ValueTask.FromResult<IRestResponse>(new Response(503,
                new MemoryStream(ManagementSchedulerWire.EncodeResponse(problem)), media: "application/problem+json"));
        })));
        var client = new ManagementSchedulerClient(rest, options, [RestRetryPolicy.TransientHttp]);
        var result = await client.CreateTaskAsync(AppId, "original_1",
            RequestValue<ManagementSchedulerTaskCommand>("scheduler-task-command-passive-exact-settings"));
        Assert.AreEqual(1, calls);
        Assert.AreEqual("original_1", result.OperationKey);
        Assert.AreEqual(problem.Code, result.Problem!.Code);
        Assert.IsNull(result.Exchange.Value);
    }

    [TestMethod]
    public async Task EventRunLinksRetainTheSourceOccurrenceEvenForAnotherTargetApplication()
    {
        ManagementSchedulerRun run = ResponseValue<ManagementSchedulerRun>("scheduler-run-attempt-counter-is-lossless");
        run = run with
        {
            ApplicationId = "99999999-9999-9999-9999-999999999999"
        };
        ManagementSchedulerClientOptions options = OptionsFor();
        int calls = 0;
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((request, _) =>
        {
            calls++;
            Assert.IsTrue(new Uri(request.Url).AbsolutePath.EndsWith("/triggers/" + TriggerId + "/events/" + EventId + "/runs", StringComparison.Ordinal));
            var page = new ManagementPage<ManagementSchedulerRun>([run]);
            return ValueTask.FromResult<IRestResponse>(new Response(200, new MemoryStream(ManagementSchedulerWire.EncodeResponse(page))));
        })));
        var client = new ManagementSchedulerClient(rest, options);
        Assert.IsTrue((await client.GetEventRunsAsync(AppId, TriggerId, EventId)).Exchange.Success);
        run = run with
        {
            Trigger = run.Trigger with
            {
                TriggerId = TaskId
            }
        };
        var foreign = await client.GetEventRunsAsync(AppId, TriggerId, EventId);
        Assert.AreEqual(RestFailureKind.InvalidResponse, foreign.Exchange.Context.FailureKind);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    [DataRow("task")]
    [DataRow("job")]
    [DataRow("event")]
    [DataRow("resource")]
    [DataRow("state")]
    public async Task HistoryPagesCannotSubstituteAnotherSelectorWithinTheSameApplication(string selector)
    {
        ManagementSchedulerRun run = ResponseValue<ManagementSchedulerRun>("scheduler-run-attempt-counter-is-lossless");
        ManagementSchedulerHistoryQuery query = selector switch
        {
            "task" => new(TaskId: run.TaskId),
            "job" => new(ExecutionScope: run.Job.ExecutionScope, JobId: run.Job.DefinitionId),
            "event" => new(EventId: run.EventId, TriggerApplicationId: run.Trigger.ApplicationId, TriggerId: run.Trigger.TriggerId),
            "resource" => new(TaskId: run.TaskId, ResourceId: run.ResourceId),
            _ => new(TaskId: run.TaskId, State: run.State)
        };
        ManagementSchedulerClientOptions options = OptionsFor();
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(200,
                new MemoryStream(ManagementSchedulerWire.EncodeResponse(new ManagementPage<ManagementSchedulerRun>([run]))))))));
        var client = new ManagementSchedulerClient(rest, options);
        Assert.IsTrue((await client.GetRunsAsync(AppId, query)).Exchange.Success);
        run = selector switch
        {
            "task" => run with { TaskId = EventId },
            "job" => run with { Job = new(run.Job.OwnerApplication, run.Job.Kind, "another-scope", run.Job.DefinitionId, run.Job.DefinitionVersion) },
            "event" => run with { Trigger = run.Trigger with { TriggerId = TaskId } },
            "resource" => run with { ResourceId = "another-resource" },
            _ => run with { State = "another-state" }
        };
        var foreign = await client.GetRunsAsync(AppId, query);
        Assert.AreEqual(RestFailureKind.InvalidResponse, foreign.Exchange.Context.FailureKind);
        Assert.IsNull(foreign.Exchange.Value);
    }

    [TestMethod]
    public async Task DeadlineDuringResponseDisposalJoinsActualCleanupAndOmitsEarlierProblem()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var cleaning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var problem = new ManagementSchedulerProblem("about:blank", "Unknown", 503, "scheduler.operation_unknown",
            Operation: new(ManagementSchedulerOperations.TaskWrite, "native-scope", "original_1"));
        var stream = new HeldCleanup(ManagementSchedulerWire.EncodeResponse(problem), cleaning, release);
        ManagementSchedulerClientOptions options = OptionsFor();
        options.Timeout = TimeSpan.FromSeconds(1);
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(503, stream, media: "application/problem+json")))), clock: clock);
        var client = new ManagementSchedulerClient(rest, options, clock: clock);
        Task<ManagementSchedulerCallResult<ManagementSchedulerOperationResult>> call = client.CreateTaskAsync(AppId, "original_1",
            RequestValue<ManagementSchedulerTaskCommand>("scheduler-task-command-passive-exact-settings"));
        try
        {
            await cleaning.Task.WaitAsync(Deadline);
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.IsFalse(call.IsCompleted, "Deadline cancellation does not replace actual response disposal.");
        }
        finally
        {
            release.TrySetResult();
        }
        var result = await call.WaitAsync(Deadline);
        Assert.AreEqual(RestFailureKind.Timeout, result.Exchange.Context.FailureKind);
        Assert.AreEqual("original_1", result.OperationKey);
        Assert.IsNull(result.Problem);
    }

    [TestMethod]
    public async Task TaskPreviewRequiresBoundWholeDraftWhileCalendarUsesItsOwnExactContext()
    {
        ManagementSchedulerTaskPreviewCommand command = RequestValue<ManagementSchedulerTaskPreviewCommand>("scheduler-preview-side-effect-free-exact-whole-draft");
        var calendar = new ManagementSchedulerTaskPreview(true, [], [], true, [], "unavailable");
        ManagementSchedulerClientOptions options = OptionsFor();
        ManagementSchedulerTaskPreview response = calendar;
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(200, new MemoryStream(ManagementSchedulerWire.EncodeResponse(response)))))));
        var client = new ManagementSchedulerClient(rest, options);
        var invalid = await client.PreviewTaskAsync(AppId, command);
        Assert.AreEqual(RestFailureKind.InvalidResponse, invalid.Exchange.Context.FailureKind);
        ManagementSchedulerCalendar schedule = RequestValue<ManagementSchedulerCalendar>("scheduler-calendar-daily-exact-time-only");
        Assert.IsTrue((await client.PreviewCalendarAsync(AppId, new(1, schedule, Time))).Exchange.Success);
        response = new(true, [], [], true, [], "unavailable", DraftDigest: new string('a', 64),
            TriggerETag: "\"trigger-1\"", TaskETag: "\"task-1\"",
            Preconditions: [command.Definition.JobConfiguration], Definition: command.Definition);
        Assert.IsTrue((await client.PreviewTaskAsync(AppId, command)).Exchange.Success);
        response = response with
        {
            Definition = command.Definition with
            {
                Name = "Another task"
            }
        };
        Assert.AreEqual(RestFailureKind.InvalidResponse, (await client.PreviewTaskAsync(AppId, command)).Exchange.Context.FailureKind);
    }

    [TestMethod]
    public async Task ExactCapabilityKeysTravelAsQueryValuesAndCompanionsRetainExistingConfigurationRoutes()
    {
        ManagementCapabilityDefinition original = ResponseValue<ManagementCapabilityDefinition>("scheduler-capability-logical-job-definition");
        var key = new ManagementCapabilityKey(original.Key.OwnerApplication, original.Key.Kind,
            "customer/work?region=Europe", original.Key.DefinitionId, original.Key.DefinitionVersion);
        var definition = new ManagementCapabilityDefinition(key, original.DisplayName, original.SupportedOperations,
            original.Description, original.CategoryId, original.ConfigurationContract, original.InputContract, original.InputShape,
            original.EventContract, original.EventShape, original.ResultSummaryContract, original.ResultSummaryShape,
            original.Form, original.ExecutionSupport);
        int calls = 0;
        await using RestHttpLocalServer server = await RestHttpLocalServer.StartAsync(async context =>
        {
            int call = calls++;
            context.Response.ContentType = "application/json";
            byte[] bytes;
            if (call == 0)
            {
                Assert.IsTrue(context.Request.Path.Value!.EndsWith("/capability-definition", StringComparison.Ordinal));
                Assert.AreEqual(key.ExecutionScope, context.Request.Query["executionScope"].Single());
                Assert.AreEqual(key.OwnerApplication, context.Request.Query["ownerApplication"].Single());
                bytes = ManagementSchedulerWire.EncodeResponse(definition);
            }
            else
            {
                Assert.IsTrue(context.Request.Path.Value!.EndsWith("/configuration/customer.settings/" + (call == 1 ? "actions" : "cohorts"), StringComparison.Ordinal));
                Assert.AreEqual("9007199254740993", context.Request.Query["schemaVersion"].Single());
                bytes = call == 1 ? ManagementSchedulerWire.EncodeResponse(new ManagementConfigurationActions(Source,
                    [new("configuration.assignment.replace", true, false, "security.denied")]))
                    : ManagementSchedulerWire.EncodeResponse(new ManagementPage<ManagementConfigurationCohortChoice>([new("canary", "Canary instances")]));
            }
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        });
        ManagementSchedulerClientOptions options = OptionsFor();
        RestClientOptions native = NativeFor(options);
        native.AllowedOrigins.Add(new Uri(server.Address).GetLeftPart(UriPartial.Authority));
        native.Handlers.Add(new LocalTransport(server.Address));
        await using var rest = new HttpRestClient(native);
        var client = new ManagementSchedulerClient(rest, options);
        Assert.IsTrue((await client.GetCapabilityDefinitionAsync(AppId, key)).Exchange.Success);
        var actions = await client.GetBindingActionsAsync(AppId, "customer.settings", "9007199254740993");
        Assert.IsTrue(actions.Exchange.Success);
        Assert.IsFalse(actions.Exchange.Value!.Actions.Single().Allowed);
        Assert.IsTrue((await client.GetCohortsAsync(AppId, "customer.settings", "9007199254740993")).Exchange.Success);
        Assert.AreEqual(3, calls);
    }

    [TestMethod]
    public async Task PassiveRegistrationSharesOneNativeOwnerAndAddsNoRuntimeStartup()
    {
        var services = new ServiceCollection();
        ManagementSchedulerClientOptions options = OptionsFor();
        RestClientOptions native = NativeFor(options);
        native.Limits.MaxResponseBytes = 1024;
        services.AddCisRestClient(native);
        int hosted = services.Count(item => item.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
        services.AddCisManagementSchedulerClient(options);
        Assert.AreEqual(hosted, services.Count(item => item.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)));
        Assert.IsFalse(services.Any(item => item.ServiceType == typeof(CIS.Startup.IStartable)));
        await using ServiceProvider root = services.BuildServiceProvider();
        object client = root.GetRequiredService<IManagementSchedulerClient>();
        Assert.AreSame(client, root.GetRequiredService<IManagementSchedulerWorkerClient>());
        Assert.AreSame(client, root.GetRequiredService<IManagementSchedulerDiscoveryClient>());
        Assert.AreSame(client, root.GetRequiredKeyedService<IManagementSchedulerDiscoveryClient>(options.RestClientName));
        Assert.AreSame(client, root.GetRequiredService<IManagementSchedulerReconciliationClient>());
        Assert.AreSame(client, root.GetRequiredService<IManagementTriggerEventPort>());
        Assert.AreSame(client, root.GetRequiredService<IManagementApplicationCatalogClient>());
        Assert.AreSame(client, root.GetRequiredService<IManagementConfigurationAdministrationClient>());
        Assert.AreEqual(1024L, native.Limits.MaxResponseBytes);
        Assert.AreEqual(4, RestClientSnapshot.Capture(native).Operations.Count);
    }

    [TestMethod]
    public async Task WrongRouteIntentAndMismatchedCommandTargetFailBeforeDispatch()
    {
        ManagementSchedulerClientOptions options = OptionsFor();
        int dispatches = 0;
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
        {
            dispatches++;
            throw new InvalidOperationException("Unexpected transport.");
        })));
        var client = new ManagementSchedulerClient(rest, options);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.ChangeTaskStateAsync(AppId, TaskId, "original_1", "\"task-1\"", new(1, "cancel", "Cancel")));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.CancelRunAsync(AppId, RunId, "original_1", new(1, "enable", "Enable")));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.UpdateTaskAsync(AppId, RunId, "original_1", "\"task-1\"",
            RequestValue<ManagementSchedulerTaskCommand>("scheduler-task-command-passive-exact-settings")));
        Assert.AreEqual(0, dispatches);
    }

    [TestMethod]
    public async Task ReconciliationUsesTheExactSchedulerRunRouteWithoutLeasesAdministrativeKeysOrAutomaticReplay()
    {
        ManagementSchedulerReconciliationCommand command = ReconciliationCommand();
        int calls = 0;
        await using RestHttpLocalServer server = await RestHttpLocalServer.StartAsync(async context =>
        {
            int call = calls++;
            Assert.AreEqual("/tenant/control/management/v1/applications/" + AppId + "/scheduler/runs/" + RunId + "/reconcile", context.Request.Path.Value);
            Assert.AreEqual("POST", context.Request.Method);
            Assert.AreEqual("", context.Request.Headers["Idempotency-Key"].ToString());
            Assert.AreEqual("", context.Request.Headers.IfMatch.ToString());
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            ManagementSchedulerReconciliationCommand? received = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerReconciliationCommand>(body.ToArray());
            Assert.AreEqual(command, received);
            if (call == 0)
            {
                context.Response.ContentType = "application/json";
                await context.Response.Body.WriteAsync(ManagementSchedulerWire.EncodeResponse(
                    new ManagementSchedulerReconciliationResult(RunId, "unchanged")), context.RequestAborted);
            }
            else
            {
                context.Response.StatusCode = 503;
                context.Response.ContentType = "application/problem+json";
                await context.Response.Body.WriteAsync(ManagementSchedulerWire.EncodeResponse(
                    new ManagementSchedulerProblem("about:blank", "Unknown", 503, "scheduler.reconciliation_unknown")), context.RequestAborted);
            }
        });
        ManagementSchedulerClientOptions options = OptionsFor();
        options.ReadRetryPolicy = RestRetryPolicy.TransientHttp;
        RestClientOptions native = NativeFor(options);
        native.AllowedOrigins.Add(new Uri(server.Address).GetLeftPart(UriPartial.Authority));
        native.Handlers.Add(new LocalTransport(server.Address));
        await using var rest = new HttpRestClient(native);
        IManagementSchedulerReconciliationClient client = new ManagementSchedulerClient(rest, options, [RestRetryPolicy.TransientHttp]);
        var unchanged = await client.ReconcileRunAsync(AppId, RunId, command);
        Assert.IsTrue(unchanged.Exchange.Success, unchanged.Exchange.ErrorMessage);
        Assert.AreEqual("unchanged", unchanged.Exchange.Value!.Disposition);
        Assert.IsNull(unchanged.OperationKey);
        var uncertain = await client.ReconcileRunAsync(AppId, RunId, command);
        Assert.AreEqual("scheduler.reconciliation_unknown", uncertain.Problem!.Code);
        Assert.IsNull(uncertain.Exchange.Value);
        Assert.AreEqual(2, calls, "POST does not inherit the registered GET retry policy.");
    }

    [TestMethod]
    [DataRow("run")]
    [DataRow("attempt")]
    [DataRow("registration")]
    [DataRow("build")]
    [DataRow("outcome")]
    [DataRow("observation")]
    [DataRow("summary")]
    [DataRow("none")]
    public async Task ReconciliationAcceptsOnlyExactResolverAndBusinessFactsInsideTheNativeResponseOwner(string mismatch)
    {
        ManagementSchedulerReconciliationCommand command = ReconciliationCommand();
        ManagementSchedulerAttempt original = ResponseValue<ManagementSchedulerAttempt>("scheduler-recovery-number-is-not-business-retry-ceiling");
        ManagementSchedulerAttempt attempt = original with
        {
            AttemptId = command.AttemptId,
            RegistrationId = command.RegistrationId,
            Build = command.Build,
            AdmissionKind = "terminalReconciliation",
            BusinessOutcome = command.BusinessOutcome,
            ObservedAtUtc = command.ObservedAtUtc,
            SummaryJson = command.SummaryJson
        };
        attempt = mismatch switch
        {
            "attempt" => attempt with { AttemptId = TaskId },
            "registration" => attempt with { RegistrationId = TaskId },
            "build" => attempt with { Build = new("another-version", "another-build", "another-handler") },
            "outcome" => attempt with { BusinessOutcome = "succeeded" },
            "observation" => attempt with { ObservedAtUtc = "2026-11-25T01:00:00.0000000Z" },
            "summary" => attempt with { SummaryJson = "{\"different\":true}" },
            "run" => attempt with { RunId = TaskId },
            _ => attempt
        };
        var response = new ManagementSchedulerReconciliationResult(attempt.RunId, "settled", attempt);
        ManagementSchedulerClientOptions options = OptionsFor();
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
            ValueTask.FromResult<IRestResponse>(new Response(200, new MemoryStream(ManagementSchedulerWire.EncodeResponse(response)))))));
        var result = await new ManagementSchedulerClient(rest, options).ReconcileRunAsync(AppId, RunId, command);
        if (mismatch == "none")
        {
            Assert.IsTrue(result.Exchange.Success, result.Exchange.ErrorMessage);
            Assert.AreEqual(command.BusinessOutcome, result.Exchange.Value!.Attempt!.BusinessOutcome);
        }
        else
        {
            Assert.AreEqual(RestFailureKind.InvalidResponse, result.Exchange.Context.FailureKind);
            Assert.IsNull(result.Exchange.Value);
        }
    }

    [TestMethod]
    [DataRow("terminalReconciliation")]
    [DataRow("futureAdmission")]
    public async Task OrdinaryAdmissionCannotReturnAReadOnlyTerminalOrUnsupportedRecordAsCallbackPermission(string kind)
    {
        JsonObject attempt = JsonNode.Parse(CaseBytes("scheduler-recovery-number-is-not-business-retry-ceiling"))!.AsObject();
        attempt["admissionKind"] = kind;
        var response = new JsonObject { ["disposition"] = "admitted", ["attempt"] = attempt };
        byte[] bytes = Encoding.UTF8.GetBytes(response.ToJsonString());
        ManagementSchedulerAttemptCommand command = RequestValue<ManagementSchedulerAttemptCommand>("scheduler-attempt-command-retains-native-acquisition")
            with
        {
            AcquisitionId = null
        };
        ManagementSchedulerClientOptions options = OptionsFor();
        await using var rest = new HttpRestClient(NativeFor(options, new Handler((_, _) =>
        {
            return ValueTask.FromResult<IRestResponse>(new Response(200, new MemoryStream(bytes)));
        })));
        var result = await new ManagementSchedulerClient(rest, options).AdmitAttemptAsync(AppId, RunId, command);
        Assert.AreEqual(RestFailureKind.InvalidResponse, result.Exchange.Context.FailureKind);
        Assert.IsNull(result.Exchange.Value);
    }

    private static ManagementSchedulerReconciliationCommand ReconciliationCommand()
        => new(1, "99999999-9999-9999-9999-999999999999", Registration, new("customer.execution", 1),
            new("3.0", "resolver-build", "resolver"), new("customer.dormancy", "Europe", "original/key"),
            "66666666-6666-6666-6666-666666666666", new("customer.original-result", 1), Time, "failed", "{}");

    private static ManagementSchedulerClientOptions OptionsFor() => new("scheduler") { BaseUrl = "https://service.invalid/tenant/control" };
    private static RestClientOptions NativeFor(ManagementSchedulerClientOptions options, IRestExchangeHandler? handler = null)
    {
        var native = new RestClientOptions(options.RestClientName) { LogCalls = false };
        native.ConfigureCisManagementSchedulerRestClient(options);
        if (handler is not null)
        {
            native.Handlers.Add(handler);
        }
        return native;
    }

    private static T RequestValue<T>(string id) where T : class => ManagementSchedulerWire.DecodeRequest<T>(CaseBytes(id))!;
    private static T ResponseValue<T>(string id) where T : class => ManagementSchedulerWire.DecodeResponse<T>(CaseBytes(id))!;

    private static byte[] CaseBytes(string id)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "conformance", "management", "v1", "scheduler-cases.json");
            if (File.Exists(path))
            {
                using JsonDocument cases = JsonDocument.Parse(File.ReadAllBytes(path));
                return Encoding.UTF8.GetBytes(cases.RootElement.GetProperty("cases").EnumerateArray()
                    .Single(row => row.GetProperty("id").GetString() == id).GetProperty("json").GetString()!);
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException("Independent Scheduler cases are required.");
    }

    private sealed class LocalTransport(string address) : IRestExchangeHandler
    {
        public ValueTask<IRestResponse> HandleAsync(RestRequestContext request, RestExchange next, CancellationToken cancellationToken)
        {
            Uri source = new(request.Url);
            request.Url = new Uri(new Uri(address), source.PathAndQuery).AbsoluteUri;
            return next(request, cancellationToken);
        }
    }

    private sealed class HeldCleanup(byte[] bytes, TaskCompletionSource entered, TaskCompletionSource release) : MemoryStream(bytes)
    {
        public override async ValueTask DisposeAsync()
        {
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}

