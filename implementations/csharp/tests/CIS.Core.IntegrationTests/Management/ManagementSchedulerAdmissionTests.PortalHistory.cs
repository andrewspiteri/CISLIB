using System.Globalization;
using System.Net;
using System.Text.Json;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Service.Security;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Operations;
using CIS.Tests.IntegrationTests.Operations;
using Microsoft.Extensions.DependencyInjection;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationDistributionTests;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    internal sealed record PortalHistorySeed(string TaskId, string PrivateTaskId, string MainRunId, string PrivateRunId,
        string TriggerApplicationId, string TriggerId, string EventId, ManagementCapabilityKey Job,
        string OriginalAttemptId, string ResolverAttemptId, string OriginalBuildId, string ResolverBuildId, string PrivateMarker);

    internal static ManagementSecurityOptions PortalSchedulerNativeMappings(ManagementSecurityOptions original, string workloadIssuer)
        => NativeGrants(original, original.Grants,
            [.. original.IdentityMappings, .. ManagementPortalHostTests.PortalSchedulerWorkloadMappings(workloadIssuer)]);

    internal static ManagementSchedulerOptions PortalHistoryDeployment(PostgresOperationFixture business, string workloadIssuer)
    {
        var shape = new ManagementConfigurationShape("object", false,
            [new("Greeting", true, new("string", false)), new("Enabled", true, new("boolean", false)), new("Count", true, new("integer", false))]);
        var settings = new ManagementConfigurationContractReference("shared.settings", "1", shape);
        var semantic = new MessageContract("portal.history.execution", 1);
        var execution = new JobExecutionContract(semantic, [semantic], [semantic], operationName: business.Definition.Name);
        // The captured Operations scope must be one accepted by this actual
        // application's existing Debit resolver; a display category is not a scope.
        string executionScope = PostgresOperationFixture.Request().RequestedScope;
        return new(
        [
            new(ProviderKey, "History invoice source", ["inspect", "configure", "createConfigured"], configurationContract: settings,
                eventContract: EventContract, eventShape: new("object", false, [new("Value", true, new("string", false))])),
            new(new("managed-a", "job", executionScope, "portal.history", "1"), "History invoice Job", ["inspect", "configure", "manual"],
                configurationContract: settings, inputContract: new("admission.input", 1), inputShape: new("object", false, [new("Value", true, new("string", false))]),
                executionSupport: ManagementJobExecutionSupport.FromJobExecutionContract(execution, business.Definition),
                resultSummaryContract: new("portal.history.summary", 1), resultSummaryShape: new("object", false, [new("Data", true, new("string", false))]))
        ], 8L * 1024 * 1024 * 1024, ManagementPortalHostTests.PortalSchedulerBindings(workloadIssuer));
    }

    internal static async Task<PortalHistorySeed> SeedPortalHistoryAsync(ManagementHostFixture fixture, PostgresOperationFixture business,
        HttpClient actor, HttpClient worker, HttpClient producer, bool manualReview = false)
    {
        var selections = new List<ManagementSchedulerSettingsSelection>();
        foreach (string app in new[] { fixture.ApplicationA, fixture.ApplicationB })
        {
            ManagementConfigurationAssignmentMap map = await Map(actor, app);
            if (manualReview && map.DefaultReleaseId is not null)
            {
                selections.Add(new(app, "shared.settings", "1", map.DefaultReleaseId, map.Generation!));
            }
            else
            {
                string release = (await CreateRelease(actor, app, map.ETag, Guid.NewGuid().ToString("D"),
                    new(1, new("absent"), new("absent"), "History fixture exact defaults"))).Result!.ReleaseId!;
                ManagementConfigurationOperationResult assigned = await Assign(actor, app, map.ETag, Guid.NewGuid().ToString("D"),
                    new(1, "replace", release, [], "Select history fixture defaults"));
                selections.Add(new(app, "shared.settings", "1", release, assigned.Result!.Generation!));
            }
        }
        await Adopt(worker, selections[0]);
        await Adopt(producer, selections[1]);
        ManagementSchedulerOptions selected = fixture.Options.Scheduler!;
        var store = fixture.CreateSetupStore();
        string triggerId = Guid.NewGuid().ToString("D");
        await Effect(fixture, async context =>
        {
            await store.ApplySchedulerCatalogAsync(context, selected, CancellationToken.None);
            return await store.DecideSchedulerTriggerAsync(context,
                new(fixture.ApplicationB, "*", true, new(1, triggerId,
                    new(manualReview ? "European billing batch completed" : "Cross-application history source", ProviderKey, selections[1], true), "Seed history source")),
                Editor, selected, CancellationToken.None);
        });
        var setup = new AdmissionSetup(store, selected, triggerId, selections[0], selections[1]);
        ManagementCapabilityKey job = selected.Definitions.Single(item => item.Key.Kind == "job" && item.Key.DefinitionId == "portal.history").Key;
        ManagementSchedulerTask first = await AddTask(fixture, setup, resource: new("constant", "account-alpha"), jobKey: job,
            name: manualReview ? "Reconcile European invoice batch" : null);
        ManagementSchedulerTask second = await AddTask(fixture, setup,
            resource: new("constant", manualReview ? "account-beta" : "\uFFFD"), jobKey: job,
            name: manualReview ? "Validate UK invoice batch" : null);
        string firstEvent = "";
        int eventCount = manualReview ? 3 : 13;
        for (int number = 0; number < eventCount; number++)
        {
            string eventId = Guid.NewGuid().ToString("D");
            if (number == 0)
            {
                firstEvent = eventId;
            }
            using HttpResponseMessage submitted = await Submit(producer, fixture, setup,
                new(1, eventId, Timestamp(), EventContract,
                    manualReview ? "{\"Value\":\"European invoice batch ready\"}" : "{\"Value\":\"PORTAL_EVENT_PAYLOAD_PRIVATE\"}"));
            await Receipt(submitted);
        }
        ManagementSchedulerRunCapsule[] capsules = await Capsules(fixture);
        ManagementSchedulerRunCapsule main = capsules.Single(item => item.TaskId == first.TaskId && item.EventId == firstEvent);
        ManagementSchedulerRunCapsule privateRun = capsules.Single(item => item.TaskId == second.TaskId && item.EventId == firstEvent);
        Assert.AreEqual(ManagementPortalHostTests.SchedulerWorkloadA, main.ExecutionIdentity.Subject);
        Assert.AreEqual(ManagementPortalHostTests.SchedulerWorkloadB, main.Producer.Subject);
        Assert.AreEqual(main.ExecutionIdentity.Issuer, main.Producer.Issuer);
        Assert.AreEqual(PostgresOperationFixture.Request().RequestedScope, main.OriginalOperation.RequestedScope);
        Assert.AreEqual(job.ExecutionScope, main.OriginalOperation.RequestedScope);
        Assert.AreEqual(business.Definition.Name, main.OriginalOperation.OperationName);
        Assert.AreEqual(main.RunId, main.OriginalOperation.Key);
        string registration = await HistoryRegistration(fixture, ManagementPortalHostTests.SchedulerWorkloadA);
        var buildA = new ManagementWorkerBuildReference("1.0.0", "observed-portal-original-A", "observed-portal-handler-A");
        string path = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + main.RunId;
        ManagementSchedulerAttemptCommand? original = null;
        int executionAttempts = manualReview ? 1 : 12;
        for (int number = 1; number <= executionAttempts; number++)
        {
            original = new(1, Guid.NewGuid().ToString("D"), registration, "execution", main.ExecutionContract, buildA,
                number.ToString(CultureInfo.InvariantCulture), Guid.NewGuid().ToString("D"));
            ManagementSchedulerAttemptAdmission accepted = await HistorySend<ManagementSchedulerAttemptAdmission>(worker, HttpMethod.Post, path + "/attempts", original);
            Assert.AreEqual("admitted", accepted.Disposition, accepted.ReasonCode);
            Assert.AreEqual(number.ToString(CultureInfo.InvariantCulture), accepted.Attempt!.Number);
            if (number == executionAttempts)
            {
                break;
            }
            // These setup attempts never invoke a callback; retain that known fact
            // so the paged history fixture uses the genuine no-entry exemption.
            await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, path + "/attempts/" + original.AttemptId + "/report",
                new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled", "failed", "notCommitted", true, true) { CallbackEntered = false });
            await Task.Delay(TimeSpan.FromMilliseconds(5050));
            if (number % 4 == 0)
            {
                using HttpResponseMessage fresh = await ManagementServiceTests.Put(worker, "registrations/" + registration + "/observation",
                    new ManagementObservation((100 + number).ToString(CultureInfo.InvariantCulture), Timestamp(), "ready", "healthy"));
                Assert.AreEqual(HttpStatusCode.OK, fresh.StatusCode);
            }
        }
        Assert.IsNotNull(original);
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, path + "/attempts/" + original.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "entered"));
        var lookup = new OperationLookupRequest(main.OriginalOperation.OperationName, main.OriginalOperation.RequestedScope, main.OriginalOperation.Key);
        DebitReceipt originalResult;
        IDurableOperationService executor;
        await using (AsyncServiceScope scope = business.CreateScope())
        {
            executor = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            await using var transaction = await business.Factory.BeginAsync("Ledger");
            OperationExecution<DebitReceipt> execution = await executor.ExecuteAsync<DebitInput, DebitReceipt>(transaction.Context,
                new(lookup.OperationName, lookup.RequestedScope, lookup.Key, new("account-alpha", 10, true)),
                (context, input, token) => business.HandleAsync(context, input, Guid.Parse(original.AttemptId), token));
            Assert.AreEqual(OperationExecutionDisposition.Prepared, execution.Disposition);
            Assert.AreEqual(CIS.Transactions.TransactionOutcome.Committed, (await transaction.CommitAsync()).Outcome);
            originalResult = execution.Decision?.Value
                ?? throw new InvalidOperationException("The committed original transaction must retain its actual typed result.");
        }
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, path + "/attempts/" + original.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "interrupted", BusinessCompletion: "unknown"));
        string resolverRegistration = Guid.NewGuid().ToString("D");
        using (HttpResponseMessage registered = await ManagementServiceTests.Put(worker, "registrations/" + resolverRegistration,
            ManagementHostFixture.Request("portal-typed-resolver-B") with
            {
                ApplicationVersion = "2.0.0"
            }))
        {
            Assert.AreEqual(HttpStatusCode.OK, registered.StatusCode);
        }
        var buildB = new ManagementWorkerBuildReference("2.0.0", "observed-portal-resolver-B", "observed-portal-handler-B");
        string resolverAttempt = Guid.NewGuid().ToString("D");
        await using (AsyncServiceScope scope = business.CreateScope())
        {
            IDurableOperationService resolver = scope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            Assert.AreNotSame(executor, resolver);
            OperationLookup<DebitReceipt> found = await resolver.GetResultAsync<DebitReceipt>(lookup);
            Assert.AreEqual(OperationLookupDisposition.Found, found.Disposition);
            Assert.AreEqual(originalResult, found.Decision!.Value);
            Assert.AreEqual(Guid.Parse(original.AttemptId), originalResult.Identifier);
            ManagementSchedulerReconciliationResult resolved = await HistorySend<ManagementSchedulerReconciliationResult>(worker, HttpMethod.Post,
                path + "/reconcile", new ManagementSchedulerReconciliationCommand(1, resolverAttempt, resolverRegistration, main.ExecutionContract,
                    buildB, main.OriginalOperation, original.AttemptId, main.OriginalResultContract!, Timestamp(), "succeeded", "{\"Data\":\"Original result retained\"}"));
            Assert.AreEqual("settled", resolved.Disposition);
            Assert.AreEqual((executionAttempts + 1).ToString(CultureInfo.InvariantCulture), resolved.Attempt!.Number);
            Assert.IsNull(resolved.Attempt.EnteredAtUtc);
        }
        string privateMarker = manualReview ? "Invoice batch validation rejected before commit" : "PORTAL_RESTRICTED_SUMMARY_166";
        string privatePath = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + privateRun.RunId;
        string privateAttempt = Guid.NewGuid().ToString("D");
        ManagementSchedulerAttemptAdmission privateAdmission = await HistorySend<ManagementSchedulerAttemptAdmission>(worker, HttpMethod.Post,
            privatePath + "/attempts", new ManagementSchedulerAttemptCommand(1, privateAttempt, registration, "execution", main.ExecutionContract, buildA, "1", Guid.NewGuid().ToString("D")));
        Assert.AreEqual("admitted", privateAdmission.Disposition);
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, privatePath + "/attempts/" + privateAttempt + "/report",
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled", "failed", "notCommitted", true, true,
                SummaryJson: JsonSerializer.Serialize(new
                {
                    Data = privateMarker
                })));
        ManagementSchedulerRunDetail privileged = await HistoryGet<ManagementSchedulerRunDetail>(actor, privatePath);
        Assert.AreEqual(JsonSerializer.Serialize(new
        {
            Data = privateMarker
        }), privileged.Attempts.Single().SummaryJson,
            "The restricted summary is really retained before testing a status-only reader's redaction.");
        Assert.IsNotNull(privileged.Capsule);
        ManagementSchedulerEvent privilegedEvent = await HistoryGet<ManagementSchedulerEvent>(actor, EventPath(fixture, setup) + "/" + firstEvent);
        Assert.IsTrue(privilegedEvent.PayloadJson!.Contains(manualReview ? "European invoice batch ready" : "PORTAL_EVENT_PAYLOAD_PRIVATE", StringComparison.Ordinal));
        Assert.IsNotNull(privilegedEvent.SourceSettings);
        return new(first.TaskId, second.TaskId, main.RunId, privateRun.RunId, fixture.ApplicationB, triggerId, firstEvent,
            job, original.AttemptId, resolverAttempt, buildA.BuildId!, buildB.BuildId!, privateMarker);
    }
}
