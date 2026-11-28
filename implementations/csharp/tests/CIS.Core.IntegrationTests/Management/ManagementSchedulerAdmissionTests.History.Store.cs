using System.Net;
using CIS.Management;
using CIS.Management.Service;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeLowerTerminalEvidenceIsIdempotentAndMonotonicWhileRetainedSummaryContractsSurviveCatalogRetirement()
    {
        ManagementSchedulerOptions selected = HistoryStoreDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"terminal fence\"}")))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        string registration = await HistoryRegistration(fixture, "workload-a");
        await HistoryStoreReplica(fixture);
        HttpClient worker = fixture.Client("workload-a", 2);
        string path = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + capsule.RunId;
        var build = new ManagementWorkerBuildReference("1.0.0", "observed-store-build", "observed-store-handler");
        var command = new ManagementSchedulerAttemptCommand(1, Guid.NewGuid().ToString("D"), registration,
            "execution", capsule.ExecutionContract, build, "1", Guid.NewGuid().ToString("D"));
        long originalCharge = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        ManagementSchedulerAttemptAdmission admitted = await HistorySend<ManagementSchedulerAttemptAdmission>(worker, HttpMethod.Post, path + "/attempts", command);
        Assert.AreEqual("admitted", admitted.Disposition, admitted.ReasonCode);
        Assert.AreEqual(await HistoryStoreRegisteredLabel(fixture, registration), admitted.Attempt!.ReportedInstanceId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(admitted.Attempt.ReportedInstanceId));
        ManagementSchedulerAttemptAdmission duplicate = await HistorySend<ManagementSchedulerAttemptAdmission>(worker, HttpMethod.Post, path + "/attempts", command);
        Assert.AreEqual("replayed", duplicate.Disposition);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
        string report = path + "/attempts/" + command.AttemptId + "/report";
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, report,
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "entered"));
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, report,
            new ManagementSchedulerAttemptReport(1, "10", Timestamp(), "progress", SummaryJson: "{\"Counter\":10}"));
        var interrupted = new ManagementSchedulerAttemptReport(1, "20", Timestamp(), "interrupted",
            BusinessCompletion: "unknown", CallbackSettled: true, CleanupSucceeded: true, SummaryJson: "{\"Counter\":20}");
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, report, interrupted);
        ManagementSchedulerRunDetail newer = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), path);
        Assert.AreEqual("outcomeUnknown", newer.Run.State);
        ManagementSchedulerAttempt progress = newer.Attempts.Single();
        var terminal = new ManagementSchedulerAttemptReport(1, "5", Timestamp(), "settled", "succeeded", "committed",
            false, false, SummaryJson: "{\"Counter\":5}");
        ManagementReportReceipt accepted = await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, report, terminal);
        Assert.AreEqual("20", accepted.AcceptedSequence);
        ManagementSchedulerRunDetail resolved = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), path);
        ManagementSchedulerAttempt retained = resolved.Attempts.Single();
        Assert.AreEqual("succeeded", resolved.Run.State);
        Assert.IsTrue(retained.CallbackSettled);
        Assert.IsTrue(retained.CleanupSucceeded);
        Assert.AreEqual(progress.ObservedAtUtc, retained.ObservedAtUtc);
        Assert.AreEqual(progress.ReceivedAtUtc, retained.ReceivedAtUtc);
        Assert.AreEqual(progress.SummaryJson, retained.SummaryJson);
        Assert.AreEqual("20", retained.Sequence);
        Assert.AreEqual(command.AttemptId, resolved.OriginalEffectProvenance!.AttemptId);
        Assert.AreEqual(build, resolved.OriginalEffectProvenance.Build);
        string[] facts = await HistoryStoreAttemptFacts(fixture);
        ManagementReportReceipt replay = await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, report, terminal);
        Assert.AreEqual("replayed", replay.Disposition);
        Assert.AreEqual(accepted.ReceivedAtUtc, replay.ReceivedAtUtc);
        CollectionAssert.AreEqual(facts, await HistoryStoreAttemptFacts(fixture));
        using (HttpResponseMessage conflict = await HistoryRequest(worker, HttpMethod.Put, report,
            terminal with
            {
                SummaryJson = "{\"Counter\":999}"
            }))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        }
        using (HttpResponseMessage oldProgress = await HistoryRequest(worker, HttpMethod.Put, report,
            new ManagementSchedulerAttemptReport(1, "4", Timestamp(), "progress")))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, oldProgress.StatusCode);
        }
        CollectionAssert.AreEqual(facts, await HistoryStoreAttemptFacts(fixture));

        // Retire the current catalog entry without changing the immutable version used by this run.
        var retired = new ManagementSchedulerOptions(selected.Definitions.Where(item => item.Key.Kind != "job").ToArray(),
            selected.QuotaBytes, selected.WorkloadBindings);
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            await setup.Store.ApplySchedulerCatalogAsync(owner.Context, retired, CancellationToken.None);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        await HistoryStoreReplica(fixture, HistoryStoreOptions(fixture.Options, retired));
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 3), HttpMethod.Put, report,
            new ManagementSchedulerAttemptReport(1, "21", Timestamp(), "settled", "succeeded", "committed", true, true,
                SummaryJson: "{\"Counter\":21}"));
        ManagementSchedulerRunDetail final = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 3), path);
        Assert.AreEqual("{\"Counter\":21}", final.Attempts.Single().SummaryJson);
        Assert.AreEqual(command.AttemptId, final.OriginalEffectProvenance!.AttemptId);
        Assert.AreEqual(originalCharge, (await AdmissionLimitCatalog(setup, retired)).UsedBytes,
            "Actual record/report growth transfers the existing reserve and never charges the global quota twice.");
    }

    [TestMethod]
    public async Task NativeExistingCleanupRetainsAnOldUnknownAttemptRegistrationAndPrunesOnlySettledUnrelatedDetail()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        await AddTask(fixture, setup);
        string eventId = Guid.NewGuid().ToString("D");
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, eventId, Timestamp(), EventContract, "{\"Value\":\"protected history\"}")))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule[] capsules = await Capsules(fixture);
        ManagementSchedulerRunCapsule pending = capsules[0];
        ManagementSchedulerRunCapsule unused = capsules[1];
        await Effect(fixture, context => setup.Store.CancelSchedulerPendingRunAsync(context,
            fixture.ApplicationA, unused.RunId, selected, CancellationToken.None));
        string registration = await HistoryRegistration(fixture, "workload-a");
        await HistoryStoreReplica(fixture);
        HttpClient worker = fixture.Client("workload-a", 2);
        string path = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + pending.RunId;
        var command = new ManagementSchedulerAttemptCommand(1, Guid.NewGuid().ToString("D"), registration,
            "execution", pending.ExecutionContract, new("1.0.0", "observed-unsettled-build", "observed-unsettled-handler"), "1");
        ManagementSchedulerAttemptAdmission admitted = await HistorySend<ManagementSchedulerAttemptAdmission>(worker, HttpMethod.Post, path + "/attempts", command);
        Assert.AreEqual("admitted", admitted.Disposition, admitted.ReasonCode);
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, path + "/attempts/" + command.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "entered"));
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, path + "/attempts/" + command.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "interrupted", BusinessCompletion: "unknown"));
        using (HttpResponseMessage closed = await fixture.Client("workload-a").DeleteAsync("registrations/" + registration))
        {
            Assert.AreEqual(HttpStatusCode.OK, closed.StatusCode);
        }
        await HistoryStoreSql(fixture, $"""
            UPDATE {AdmissionLimitTable(fixture, "management_registration")} SET registered_at=clock_timestamp()-interval '40 days',
                observation_received_at=NULL,inventory_received_at=NULL,closed_at=clock_timestamp()-interval '40 days'
                WHERE registration_id='{registration}'::uuid;
            UPDATE {AdmissionLimitTable(fixture, "scheduler_run")} SET completed_at=clock_timestamp()-interval '31 days'
                WHERE run_id='{unused.RunId}'::uuid;
            """);
        string[] unknown = await HistoryStoreAttemptFacts(fixture);
        long before = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        ManagementStoreResult<ManagementCleanupResult> cleanup = await setup.Store.CleanupAsync(100, selected, CancellationToken.None);
        Assert.IsTrue(cleanup.IsKnownCommitted, cleanup.Code);
        Assert.AreEqual(0, cleanup.Value!.RemovedRegistrations);
        Assert.AreEqual(1, cleanup.Value.RemovedSchedulerCapsules);
        Assert.AreEqual(0, cleanup.Value.RemovedSchedulerAttempts);
        Assert.IsGreaterThan(0L, cleanup.Value.ReleasedSchedulerBytes);
        Assert.AreEqual(before - cleanup.Value.ReleasedSchedulerBytes, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
            $"SELECT count(*) FROM {AdmissionLimitTable(fixture, "management_registration")} WHERE registration_id='{registration}'::uuid"));
        Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
            $"SELECT count(*) FROM {AdmissionLimitTable(fixture, "scheduler_registration_reference")} WHERE owner_kind='attempt' AND object_id='{command.AttemptId}'::uuid AND registration_id='{registration}'::uuid"));
        CollectionAssert.AreEqual(unknown, await HistoryStoreAttemptFacts(fixture));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run_capsule"));
        ManagementSchedulerEventReceipt receipt = await ReadReceipt(fixture.Client("operator-a", 2), fixture, setup, eventId);
        CollectionAssert.AreEquivalent(capsules.Select(item => item.RunId).ToArray(), receipt.RunIds!.ToArray());
        ManagementSchedulerRunDetail protectedRun = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), path);
        Assert.AreEqual("outcomeUnknown", protectedRun.Run.State);
        Assert.IsNotNull(protectedRun.Capsule);
        ManagementSchedulerRunDetail compact = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2),
            "applications/" + fixture.ApplicationA + "/scheduler/runs/" + unused.RunId);
        Assert.AreEqual("cancelled", compact.Run.State);
        Assert.AreEqual("unavailable", compact.CapturedContentAccess);
        Assert.IsNull(compact.Capsule);

        // The 180-day statistic expires independently of protected duplicate and original-result facts.
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_daily_aggregate"));
        long aggregateCharge = await AdmissionLimitScalar(fixture,
            $"SELECT sum(logical_bytes)::bigint FROM {AdmissionLimitTable(fixture, "scheduler_daily_aggregate")}");
        string[] compactFacts = await HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',run_id,encode(body,'hex'),encode(provenance_body,'hex'),logical_bytes)
            FROM {AdmissionLimitTable(fixture, "scheduler_run")} ORDER BY run_id
            """);
        string[] receiptFacts = await HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',encode(semantic_digest,'hex'),encode(receipt_body,'hex'),encode(receipt_targets,'hex'))
            FROM {AdmissionLimitTable(fixture, "scheduler_event")} ORDER BY application_id,trigger_id,event_id,event_scope
            """);
        await HistoryStoreSql(fixture,
            $"UPDATE {AdmissionLimitTable(fixture, "scheduler_daily_aggregate")} SET day=(clock_timestamp() AT TIME ZONE 'UTC')::date-181");
        long beforeAggregateCleanup = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        ManagementStoreResult<ManagementCleanupResult> aggregateCleanup = await setup.Store.CleanupAsync(1, selected, CancellationToken.None);
        Assert.IsTrue(aggregateCleanup.IsKnownCommitted, aggregateCleanup.Code);
        Assert.AreEqual(1, aggregateCleanup.Value!.RemovedSchedulerAggregates);
        Assert.AreEqual(0, aggregateCleanup.Value.RemovedRegistrations);
        Assert.AreEqual(0, aggregateCleanup.Value.RemovedSchedulerAttempts);
        Assert.AreEqual(0, aggregateCleanup.Value.RemovedSchedulerCapsules);
        Assert.AreEqual(0, aggregateCleanup.Value.CompactedSchedulerEvents);
        Assert.AreEqual(aggregateCharge, aggregateCleanup.Value.ReleasedSchedulerBytes);
        Assert.AreEqual(beforeAggregateCleanup - aggregateCharge, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_daily_aggregate"));
        CollectionAssert.AreEqual(compactFacts, await HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',run_id,encode(body,'hex'),encode(provenance_body,'hex'),logical_bytes)
            FROM {AdmissionLimitTable(fixture, "scheduler_run")} ORDER BY run_id
            """));
        CollectionAssert.AreEqual(receiptFacts, await HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',encode(semantic_digest,'hex'),encode(receipt_body,'hex'),encode(receipt_targets,'hex'))
            FROM {AdmissionLimitTable(fixture, "scheduler_event")} ORDER BY application_id,trigger_id,event_id,event_scope
            """));
        CollectionAssert.AreEqual(unknown, await HistoryStoreAttemptFacts(fixture));
        ManagementSchedulerEventReceipt retainedReceipt = await ReadReceipt(fixture.Client("operator-a", 2), fixture, setup, eventId);
        CollectionAssert.AreEquivalent(receipt.RunIds!.ToArray(), retainedReceipt.RunIds!.ToArray());
        ManagementSchedulerRunDetail retainedCompact = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2),
            "applications/" + fixture.ApplicationA + "/scheduler/runs/" + unused.RunId);
        Assert.AreEqual("cancelled", retainedCompact.Run.State);
        Assert.AreEqual("unavailable", retainedCompact.CapturedContentAccess);
        Assert.IsNull(retainedCompact.Capsule);
        Assert.IsEmpty(retainedCompact.Attempts);
    }

    private static ManagementSchedulerOptions HistoryStoreDeployment()
    {
        ManagementSchedulerOptions original = Deployment();
        ManagementCapabilityDefinition job = original.Definitions.Single(item => item.Key.Kind == "job");
        var withSummary = new ManagementCapabilityDefinition(job.Key, job.DisplayName, job.SupportedOperations,
            job.Description, job.CategoryId, job.ConfigurationContract, job.InputContract, job.InputShape,
            resultSummaryContract: new MessageContract("history.store-summary", 1),
            resultSummaryShape: new("object", false, [new("Counter", true, new("integer", false))]), executionSupport: job.ExecutionSupport);
        return new(original.Definitions.Select(item => item.Key == job.Key ? withSummary : item).ToArray(),
            original.QuotaBytes, original.WorkloadBindings);
    }

    private static Task HistoryStoreReplica(ManagementHostFixture fixture, ManagementServiceOptions? options = null)
        => fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                Grant("workload-a", SchedulerAuthority.WorkerAdmit, SchedulerAuthority.RunResource),
                Grant("workload-a", SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource),
                Grant("workload-a", SchedulerAuthority.WorkerLateReport, SchedulerAuthority.RunResource)
            }).ToArray()), serviceOptions: options);

    private static ManagementServiceOptions HistoryStoreOptions(ManagementServiceOptions original, ManagementSchedulerOptions selected)
        => new(original.ConnectionString, original.CopyCursorSigningKey(), original.Persistence, original.BasePath,
            original.MaximumConcurrentRequests, original.OperationsSchema, original.MessagingSchema,
            original.Delivery, original.Backend, original.Configuration, selected);

    private static Task<string[]> HistoryStoreAttemptFacts(ManagementHostFixture fixture)
        => HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',run_id,attempt_id,encode(body,'hex'),encode(report_body,'hex'),report_sequence,
                encode(report_digest,'hex'),terminal_sequence,encode(terminal_digest,'hex'),terminal_received_at,logical_bytes)
            FROM {AdmissionLimitTable(fixture, "scheduler_attempt")} ORDER BY run_id,number
            """);

    private static async Task<string> HistoryStoreRegisteredLabel(ManagementHostFixture fixture, string registration)
    {
        await using var command = fixture.Source.CreateCommand(
            $"SELECT registration_body FROM {AdmissionLimitTable(fixture, "management_registration")} WHERE registration_id=@id");
        command.Parameters.AddWithValue("id", Guid.Parse(registration));
        ManagementRegistrationRequest? request = ManagementWire.DecodeRequest<ManagementRegistrationRequest>((byte[])(await command.ExecuteScalarAsync())!);
        Assert.IsNotNull(request);
        return request.ReportedInstanceId;
    }

    private static async Task HistoryStoreSql(ManagementHostFixture fixture, string sql)
    {
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("management");
        await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(token);
        });
        TransactionCompletion completion = await owner.CommitAsync();
        Assert.AreEqual(TransactionOutcome.Committed, completion.Outcome);
        Assert.IsEmpty(completion.CleanupErrors);
    }
}
