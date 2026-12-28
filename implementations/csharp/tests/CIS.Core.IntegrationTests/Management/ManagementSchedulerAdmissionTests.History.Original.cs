using System.Net;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Operations;
using CIS.Security;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeSixtyFourthControlRecordRetainsRealCommittedOriginalForADifferentTypedResolverAndOnlyOneTerminalRecord()
    {
        await using PostgresOperationFixture business = await PostgresOperationFixture.CreateAsync();
        var semantic = new MessageContract("admission.execution", 1);
        var execution = new JobExecutionContract(semantic, [semantic], [semantic], operationName: business.Definition.Name);
        ManagementJobExecutionSupport support = ManagementJobExecutionSupport.FromJobExecutionContract(execution, business.Definition);
        var job = new ManagementCapabilityKey("managed-a", "job", "alpha", "original-job", "1");
        var configuration = new ManagementConfigurationContractReference("shared.settings", "1", SettingsShape);
        ManagementSchedulerOptions selected = ManagementSchedulerPersistenceTests.Deployment(
        [
            new(ProviderKey, "Original source", ["inspect", "createConfigured", "configure"], configurationContract: configuration,
                eventContract: EventContract, eventShape: new("object", false, [new("Value", true, new("string", false))])),
            new(job, "Typed original Job", ["inspect", "configure", "manual"], configurationContract: configuration,
                inputContract: new("admission.input", 1), inputShape: new("object", false, [new("Value", true, new("string", false))]),
                executionSupport: support, resultSummaryContract: new("admission.summary", 1),
                resultSummaryShape: new("object", false, [new("Data", true, new("string", false))]))
        ], 8L * 1024 * 1024 * 1024);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup, resource: new("constant", "account-alpha"), jobKey: job);
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"real original\"}")))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        Assert.AreEqual(new MessageContract(business.Definition.ResultContract.Identifier, business.Definition.ResultContract.Version),
            capsule.OriginalResultContract);
        string registration = await HistoryRegistration(fixture, "workload-a");
        await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                Grant("workload-a", SchedulerAuthority.WorkerAdmit, SchedulerAuthority.RunResource),
                Grant("workload-a", SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource),
                Grant("workload-a", SchedulerAuthority.WorkerLateReport, SchedulerAuthority.RunResource),
                Grant("workload-a", SchedulerAuthority.WorkerReconcile, SchedulerAuthority.RunResource)
            }).ToArray()));
        long originalCharge = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        string path = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + capsule.RunId;
        var buildA = new ManagementWorkerBuildReference("1.0.0", "observed-original-build-A", "observed-original-handler-A");
        string summary = System.Text.Json.JsonSerializer.Serialize(new
        {
            Data = new string('x', 16000)
        });
        ManagementSchedulerAttemptCommand? last = null;
        for (int number = 1; number <= 64; number++)
        {
            last = new(1, Guid.NewGuid().ToString("D"), registration, "execution", semantic, buildA,
                number.ToString(System.Globalization.CultureInfo.InvariantCulture), Guid.NewGuid().ToString("D"));
            ManagementSchedulerAttemptAdmission admission = await HistorySend<ManagementSchedulerAttemptAdmission>(
                fixture.Client("workload-a", 2), HttpMethod.Post, path + "/attempts", last);
            Assert.AreEqual("admitted", admission.Disposition, admission.ReasonCode);
            Assert.AreEqual(number.ToString(System.Globalization.CultureInfo.InvariantCulture), admission.Attempt!.Number);
            if (number == 64)
            {
                break;
            }
            var noCode = new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "settled", "failed", "notCommitted", true, true, SummaryJson: summary)
            {
                CallbackEntered = number == 1 ? null : false
            };
            await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put,
                path + "/attempts/" + last.AttemptId + "/report", noCode);
            if (number == 1)
            {
                ManagementSchedulerRunDetail legacy = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), path);
                Assert.IsNull(legacy.Attempts.Single().CallbackEntered);
                await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put,
                    path + "/attempts/" + last.AttemptId + "/report", noCode with
                    {
                        Sequence = "3",
                        ObservedAtUtc = Timestamp(),
                        CallbackEntered = false
                    });
                ManagementSchedulerRunDetail clarified = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), path);
                Assert.IsFalse(clarified.Attempts.Single().CallbackEntered);
                Assert.IsNull(clarified.Attempts.Single().EnteredAtUtc);
                Assert.AreEqual(legacy.Run.State, clarified.Run.State);
                Assert.AreEqual(legacy.Run.WaitingReason, clarified.Run.WaitingReason);
                Assert.AreEqual(legacy.Run.NextAttemptAtUtc, clarified.Run.NextAttemptAtUtc);
            }
            // These attempts settled before entry and consumed no business start. Honor the actual
            // captured backoff rather than rewriting database authority time to accelerate a test.
            await Task.Delay(TimeSpan.FromMilliseconds(5050));
            if (number % 8 == 0)
            {
                using var observation = new HttpRequestMessage(HttpMethod.Put, "registrations/" + registration + "/observation")
                {
                    Content = new ByteArrayContent(ManagementWire.EncodeRequest(new ManagementObservation(
                        (100 + number).ToString(System.Globalization.CultureInfo.InvariantCulture), Timestamp(), "ready", "healthy")))
                };
                observation.Content.Headers.ContentType = new("application/json");
                using HttpResponseMessage refreshed = await fixture.Client("workload-a", 2).SendAsync(observation);
                Assert.AreEqual(HttpStatusCode.OK, refreshed.StatusCode, await refreshed.Content.ReadAsStringAsync());
            }
            if (number == 63)
            {
                Assert.AreEqual(63L, await Rows(fixture, "scheduler_attempt"));
            }
            if (number == 8)
            {
                ManagementSchedulerRunDetail beforeAnyCallback = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), path);
                Assert.HasCount(8, beforeAnyCallback.Attempts);
                Assert.IsTrue(beforeAnyCallback.Attempts.All(item => item.CallbackEntered == false && item.EnteredAtUtc is null));
                Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
                    $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{capsule.RunId}'::uuid"),
                    "Actual confirmed pre-entry failures release possible-start capacity without burning the business allowance.");
            }
        }
        Assert.IsNotNull(last);
        string reportPath = path + "/attempts/" + last.AttemptId + "/report";
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put, reportPath,
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "entered"));
        // Reuse the existing Operations participant fixture for actual application-owned SQL and
        // typed result storage. Its established test authorizer is not native Management security;
        // the Scheduler handoffs above/below use the independent real native HTTP owners.
        var lookup = new OperationLookupRequest(capsule.OriginalOperation.OperationName,
            capsule.OriginalOperation.RequestedScope, capsule.OriginalOperation.Key);
        IDurableOperationService executor;
        int businessCalls = 0;
        OperationExecution<DebitReceipt> prepared;
        await using (AsyncServiceScope executionScope = business.CreateScope())
        {
            executor = executionScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
            for (int poll = 0; poll < 3; poll++)
            {
                Assert.AreEqual(OperationLookupDisposition.NotFound, (await executor.GetResultAsync<DebitReceipt>(lookup)).Disposition);
            }
            Assert.AreEqual(64L, await Rows(fixture, "scheduler_attempt"));
            await using (ILocalTransaction transaction = await business.Factory.BeginAsync("Ledger"))
            {
                prepared = await executor.ExecuteAsync<DebitInput, DebitReceipt>(transaction.Context,
                    new(lookup.OperationName, lookup.RequestedScope, lookup.Key, new("account-alpha", 10, true)),
                    async (context, input, token) =>
                    {
                        Assert.AreSame(transaction.Context, context);
                        businessCalls++;
                        return await business.HandleAsync(context, input, Guid.Parse(last.AttemptId), token);
                    });
                Assert.AreEqual(OperationExecutionDisposition.Prepared, prepared.Disposition);
                await using var observer = await business.Source.OpenConnectionAsync();
                Assert.AreEqual(new OperationTableCounts(0, 0, 0), await business.CountsAsync(observer));
                Assert.AreEqual(TransactionOutcome.Committed, (await transaction.CommitAsync()).Outcome);
                Assert.AreEqual(new OperationTableCounts(1, 1, 1), await business.CountsAsync(observer));
            }
        }
        // Model notification loss after the actual commit, not a killed dispatcher/process.
        // Full worker entry and A/B process interruption remain WORK161/162/169 obligations.
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put, reportPath,
            new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "interrupted", BusinessCompletion: "unknown", SummaryJson: summary));
        var blocked = last with
        {
            AttemptId = Guid.NewGuid().ToString("D"),
            Role = "recovery"
        };
        Assert.AreEqual("refused", (await HistorySend<ManagementSchedulerAttemptAdmission>(fixture.Client("workload-a", 2),
            HttpMethod.Post, path + "/attempts", blocked)).Disposition);
        Assert.AreEqual(64L, await Rows(fixture, "scheduler_attempt"));
        string resolverRegistration = Guid.NewGuid().ToString("D");
        using (var register = new HttpRequestMessage(HttpMethod.Put, "registrations/" + resolverRegistration)
        {
            Content = new ByteArrayContent(ManagementWire.EncodeRequest(ManagementHostFixture.Request("typed-resolver-B") with { ApplicationVersion = "2.0.0" }))
        })
        {
            register.Content.Headers.ContentType = new("application/json");
            using HttpResponseMessage registered = await fixture.Client("workload-a", 2).SendAsync(register);
            Assert.AreEqual(HttpStatusCode.OK, registered.StatusCode, await registered.Content.ReadAsStringAsync());
        }
        await using AsyncServiceScope resolutionScope = business.CreateScope();
        IDurableOperationService resolver = resolutionScope.ServiceProvider.GetRequiredService<IDurableOperationService>();
        Assert.AreNotSame(executor, resolver);
        OperationLookup<DebitReceipt> found = await resolver.GetResultAsync<DebitReceipt>(lookup);
        Assert.AreEqual(OperationLookupDisposition.Found, found.Disposition);
        DebitReceipt originalResult = found.Decision?.Value ?? throw new InvalidOperationException("The typed original result is required.");
        Assert.AreEqual(prepared.Decision!.Value, originalResult);
        Assert.AreEqual(Guid.Parse(last.AttemptId), originalResult.Identifier,
            "The fresh typed original result must identify its producer persisted in the same actual application transaction.");
        Assert.AreEqual(1, businessCalls);
        var buildB = new ManagementWorkerBuildReference("2.0.0", "observed-resolving-build-B", "observed-resolving-handler-B");
        var proof = new ManagementSchedulerReconciliationCommand(1, Guid.NewGuid().ToString("D"), resolverRegistration,
            semantic, buildB, capsule.OriginalOperation, originalResult.Identifier.ToString("D"),
            capsule.OriginalResultContract!, Timestamp(), "succeeded", summary);
        ManagementSchedulerReconciliationResult settled = await HistorySend<ManagementSchedulerReconciliationResult>(
            fixture.Client("workload-a", 2), HttpMethod.Post, path + "/reconcile", proof);
        Assert.AreEqual("settled", settled.Disposition);
        Assert.AreEqual("65", settled.Attempt!.Number);
        Assert.AreEqual("terminalReconciliation", settled.Attempt.AdmissionKind);
        Assert.AreEqual(buildB, settled.Attempt.Build);
        Assert.IsNull(settled.Attempt.EnteredAtUtc);
        Assert.IsNull(settled.Attempt.AcquisitionId);
        await HistorySend<ManagementSchedulerReconciliationResult>(fixture.Client("workload-a", 2), HttpMethod.Post, path + "/reconcile", proof);
        Assert.AreEqual(65L, await Rows(fixture, "scheduler_attempt"));
        ManagementSchedulerRunDetail detail = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a"), path);
        Assert.AreEqual("succeeded", detail.Run.State);
        Assert.AreEqual(buildA, detail.OriginalEffectProvenance!.Build);
        Assert.AreEqual(last.AttemptId, detail.OriginalEffectProvenance.AttemptId);
        Assert.IsTrue(detail.Attempts.Count < 65, "The first detail page must obey the actual one-MiB encoded response bound.");
        Assert.IsNotNull(detail.NextAttemptCursor);
        Assert.IsTrue(ManagementSchedulerWire.EncodeResponse(detail).Length <= ManagementSchedulerLimits.MaximumHttpBytes);
        var all = detail.Attempts.ToList();
        string? next = detail.NextAttemptCursor;
        while (next is not null)
        {
            ManagementPage<ManagementSchedulerAttempt> page = await HistoryGet<ManagementPage<ManagementSchedulerAttempt>>(
                fixture.Client("operator-a"), path + "/attempts?pageSize=100&cursor=" + Uri.EscapeDataString(next));
            Assert.IsTrue(ManagementSchedulerWire.EncodeResponse(page).Length <= ManagementSchedulerLimits.MaximumHttpBytes);
            Assert.IsNotEmpty(page.Items);
            all.AddRange(page.Items);
            next = page.NextCursor;
        }
        Assert.HasCount(65, all);
        Assert.AreEqual(65, all.Select(attempt => attempt.AttemptId).Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual("65", all[^1].Number);
        Assert.AreEqual(originalCharge, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(1, businessCalls);

        using (HttpResponseMessage closed = await fixture.Client("workload-a", 2).DeleteAsync("registrations/" + registration))
        {
            Assert.AreEqual(HttpStatusCode.OK, closed.StatusCode, await closed.Content.ReadAsStringAsync());
        }
        // Age only this fixture's retention-selection columns. No authority clock, immutable
        // report/capsule or original operation identity is rewritten to manufacture settlement.
        await using (var age = fixture.Source.CreateCommand($"""
            UPDATE {AdmissionLimitTable(fixture, "scheduler_run")} SET completed_at=clock_timestamp()-interval '31 days' WHERE run_id=@run;
            UPDATE {AdmissionLimitTable(fixture, "management_registration")} SET registered_at=clock_timestamp()-interval '32 days',
                observation_received_at=clock_timestamp()-interval '31 days',closed_at=clock_timestamp()-interval '31 days'
                WHERE registration_id=@registration
            """))
        {
            age.Parameters.AddWithValue("run", Guid.Parse(capsule.RunId));
            age.Parameters.AddWithValue("registration", Guid.Parse(registration));
            await age.ExecuteNonQueryAsync();
        }
        string[] protectedRows = await AdmissionLimitRetainedBytes(fixture);
        var protectedCleanup = await setup.Store.CleanupAsync(100, selected, CancellationToken.None);
        Assert.IsTrue(protectedCleanup.IsKnownCommitted, protectedCleanup.Code);
        Assert.AreEqual(0, protectedCleanup.Value!.RemovedSchedulerAttempts);
        Assert.AreEqual(0, protectedCleanup.Value.RemovedSchedulerCapsules);
        Assert.AreEqual(65L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run_capsule"));
        CollectionAssert.AreEqual(protectedRows, await AdmissionLimitRetainedBytes(fixture));
        Assert.IsGreaterThan(0L, await HistoryOriginalPins(fixture, registration));

        // The original authenticated principal supplies actual joined completion only now.
        // Terminal resolver provenance cannot substitute for this older callback's settlement.
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put, reportPath,
            new ManagementSchedulerAttemptReport(1, "4", Timestamp(), "settled", "succeeded", "committed", true, true, SummaryJson: summary));
        await using (var due = fixture.Source.CreateCommand(
            $"UPDATE {AdmissionLimitTable(fixture, "scheduler_run")} SET completed_at=clock_timestamp()-interval '31 days' WHERE run_id=@run"))
        {
            due.Parameters.AddWithValue("run", Guid.Parse(capsule.RunId));
            await due.ExecuteNonQueryAsync();
        }
        var partial = await setup.Store.CleanupAsync(1, selected, CancellationToken.None);
        Assert.IsTrue(partial.IsKnownCommitted, partial.Code);
        Assert.AreEqual(1, partial.Value!.RemovedSchedulerAttempts);
        Assert.AreEqual(0, partial.Value.RemovedSchedulerCapsules);
        Assert.AreEqual(64L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run_capsule"));
        Assert.IsGreaterThan(0L, await HistoryOriginalPins(fixture, registration));
        ManagementSchedulerRunDetail partiallyExpired = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a"), path);
        Assert.AreEqual("succeeded", partiallyExpired.Run.State);
        Assert.AreEqual("unavailable", partiallyExpired.CapturedContentAccess);
        Assert.IsEmpty(partiallyExpired.Attempts);
        Assert.IsNull(partiallyExpired.Capsule);
        Assert.IsNull(partiallyExpired.NextAttemptCursor);
        using (HttpResponseMessage expiredPage = await fixture.Client("operator-a").GetAsync(path + "/attempts"))
        {
            Assert.AreEqual(HttpStatusCode.Gone, expiredPage.StatusCode);
        }
        var pruned = await setup.Store.CleanupAsync(99, selected, CancellationToken.None);
        Assert.IsTrue(pruned.IsKnownCommitted, pruned.Code);
        Assert.AreEqual(64, pruned.Value!.RemovedSchedulerAttempts);
        Assert.AreEqual(1, pruned.Value.RemovedSchedulerCapsules);
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_run_capsule"));
        Assert.AreEqual(0L, await HistoryOriginalPins(fixture, registration));
        ManagementSchedulerRunDetail compact = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a"), path);
        Assert.AreEqual("succeeded", compact.Run.State);
        Assert.AreEqual(buildA, compact.OriginalEffectProvenance!.Build);
        Assert.AreEqual("unavailable", compact.CapturedContentAccess);
        Assert.IsNull(compact.Capsule);
        Assert.AreEqual(1, businessCalls);
    }

    private static async Task<long> HistoryOriginalPins(ManagementHostFixture fixture, string registration)
    {
        await using var command = fixture.Source.CreateCommand($"""
            SELECT count(*) FROM {AdmissionLimitTable(fixture, "scheduler_registration_reference")}
            WHERE registration_id=@registration
            """);
        command.Parameters.AddWithValue("registration", Guid.Parse(registration));
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
