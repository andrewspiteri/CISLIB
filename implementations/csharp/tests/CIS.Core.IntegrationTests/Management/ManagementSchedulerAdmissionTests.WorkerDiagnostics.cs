using System.Net;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Transactions;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeSessionDiagnosticsAreIdempotentSeparatelyChargedAndCannotSpendCancellationOrAttemptCapacity()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        for (int index = 0; index < 2; index++)
        {
            using HttpResponseMessage accepted = await Submit(fixture.Client("workload-b"), fixture, setup,
                new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"scoped optional diagnostic\"}"));
            await Receipt(accepted);
        }
        ManagementSchedulerRunCapsule[] capsules = await Capsules(fixture);
        string run = capsules[0].RunId;
        string otherRun = capsules[1].RunId;
        string originalRegistration = await HistoryRegistration(fixture, "workload-a");
        string secondRegistration = await ParticipationRegister(fixture, "workload-a", "second-real-session");
        string foreignRegistration = await HistoryRegistration(fixture, "workload-b");
        await DiagnosticReplica(fixture);
        HttpClient original = fixture.Client("workload-a", 2);
        string[] core = await DiagnosticCoreFacts(fixture);
        long before = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        long runCharge = await AdmissionLimitScalar(fixture, $"SELECT logical_bytes FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{run}'::uuid");
        ManagementSchedulerRun observed = await DiagnosticReport(original, originalRegistration, run, "noCompatibleWorkerVersion");
        Assert.AreEqual("pending", observed.State);
        Assert.IsNull(observed.WaitingReason);
        Assert.AreEqual("0", observed.AttemptCount);
        Assert.AreEqual("noCompatibleWorkerVersion", observed.WorkerWaitingReason);
        Assert.AreEqual(originalRegistration, observed.WorkerWaitingRegistrationId);
        long diagnosticCharge = await AdmissionLimitScalar(fixture,
            $"SELECT worker_waiting_bytes FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{run}'::uuid");
        Assert.IsGreaterThan(128L, diagnosticCharge);
        Assert.IsLessThanOrEqualTo(1152L, diagnosticCharge);
        Assert.AreEqual(before + diagnosticCharge, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        Assert.AreEqual(runCharge + diagnosticCharge, await AdmissionLimitScalar(fixture,
            $"SELECT logical_bytes FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{run}'::uuid"));
        CollectionAssert.AreEqual(core, await DiagnosticCoreFacts(fixture));
        ManagementSchedulerRun replay = await DiagnosticReport(original, originalRegistration, run, "noCompatibleWorkerVersion");
        Assert.AreEqual(observed.WorkerWaitingReceivedAtUtc, replay.WorkerWaitingReceivedAtUtc);
        Assert.AreEqual(before + diagnosticCharge, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
        ManagementSchedulerRun otherSession = await DiagnosticReport(original, secondRegistration, run, "compatible");
        Assert.AreEqual(originalRegistration, otherSession.WorkerWaitingRegistrationId,
            "A different compatible session cannot erase another session's retained local observation.");
        using (HttpResponseMessage wrongOwner = await DiagnosticRequest(fixture.Client("workload-b", 2), foreignRegistration, run, "noCompatibleWorkerVersion"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, wrongOwner.StatusCode);
        }
        using (HttpResponseMessage human = await DiagnosticRequest(fixture.Client("operator-a", 2), originalRegistration, run, "noCompatibleWorkerVersion"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, human.StatusCode);
        }
        var full = new ManagementSchedulerOptions(selected.Definitions, (await AdmissionLimitCatalog(setup, selected)).UsedBytes, selected.WorkloadBindings);
        await using (ILocalTransaction owner = await fixture.Transactions.BeginAsync("management"))
        {
            await setup.Store.ApplySchedulerCatalogAsync(owner.Context, full, CancellationToken.None);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        await DiagnosticReplica(fixture, HistoryStoreOptions(fixture.Options, full));
        HttpClient atCapacity = fixture.Client("workload-a", 3);
        using (HttpResponseMessage refused = await DiagnosticRequest(atCapacity, originalRegistration, otherRun, "noCompatibleWorkerVersion"))
        {
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
            Assert.AreEqual("management.scheduler.capacity_exceeded", problem.RootElement.GetProperty("code").GetString());
        }
        Assert.AreEqual(full.QuotaBytes, (await AdmissionLimitCatalog(setup, full)).UsedBytes);
        CollectionAssert.AreEqual(core, await DiagnosticCoreFacts(fixture));
        Assert.AreEqual(diagnosticCharge, await AdmissionLimitScalar(fixture,
            $"SELECT worker_waiting_bytes FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{run}'::uuid"));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
            $"SELECT worker_waiting_bytes FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{otherRun}'::uuid"));
        ManagementPage<ManagementSchedulerRun> responsibilities = await HistoryGet<ManagementPage<ManagementSchedulerRun>>(atCapacity,
            "registrations/" + originalRegistration + "/scheduler/responsibilities");
        Assert.HasCount(2, responsibilities.Items, "Optional diagnostic quota failure does not close native read readiness.");
        using (HttpResponseMessage cancelled = await Cancel(fixture.Client("operator-a", 3), fixture, run, "diagnostic-full-quota-cancel"))
        {
            await OperationResult(cancelled);
        }
        Assert.AreEqual(before, (await AdmissionLimitCatalog(setup, full)).UsedBytes,
            "Cancellation releases only the optional charge and consumes only its original protected control reservation.");
        Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
            $"SELECT worker_waiting_bytes FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{run}'::uuid"));
        ManagementSchedulerRun secondObservation = await DiagnosticReport(atCapacity, originalRegistration, otherRun, "noCompatibleWorkerVersion");
        Assert.AreEqual("pending", secondObservation.State);
        ManagementSchedulerRun cleared = await DiagnosticReport(atCapacity, originalRegistration, otherRun, "compatible");
        Assert.IsNull(cleared.WorkerWaitingReason);
        Assert.AreEqual("pending", cleared.State);
        Assert.AreEqual(before, (await AdmissionLimitCatalog(setup, full)).UsedBytes);
        string[] terminal = await DiagnosticCoreFacts(fixture);
        using (HttpResponseMessage refused = await DiagnosticRequest(atCapacity, originalRegistration, run, "noCompatibleWorkerVersion"))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode);
        }
        CollectionAssert.AreEqual(terminal, await DiagnosticCoreFacts(fixture));
        Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(0L, await AdmissionLimitScalar(fixture,
            $"SELECT sum(ordinary_records_used+terminal_records_used+business_attempts_used)::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")}"));
    }

    private static Task DiagnosticReplica(ManagementHostFixture fixture, CIS.Management.Service.ManagementServiceOptions? options = null)
        => fixture.StartReplicaAsync(selectSecurity: policy => NativeGrants(policy, policy.Grants.Concat(AdmissionGrants()).Concat(new[]
        {
            Grant("workload-a", SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource),
            Grant("workload-b", SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource),
            Grant("workload-a", SchedulerAuthority.WorkerRead, "management.registration")
        }).ToArray()), serviceOptions: options);

    private static async Task<ManagementSchedulerRun> DiagnosticReport(HttpClient actor, string registration, string run, string reason)
    {
        using HttpResponseMessage response = await DiagnosticRequest(actor, registration, run, reason);
        return await HistoryDecode<ManagementSchedulerRun>(response);
    }

    private static Task<HttpResponseMessage> DiagnosticRequest(HttpClient actor, string registration, string run, string reason)
        => SchedulerAdminRequest(actor, HttpMethod.Put, "registrations/" + registration + "/scheduler/runs/" + run + "/waiting",
            new ManagementSchedulerWaitingObservation(1, reason));

    private static Task<string[]> DiagnosticCoreFacts(ManagementHostFixture fixture)
        => HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',run_id,encode(body,'hex'),record_byte_limit,control_reserved_bytes,ordinary_reserved_bytes,
                terminal_reserved_bytes,ordinary_records_used,terminal_records_used,business_attempts_used,control_revision)
            FROM {AdmissionLimitTable(fixture, "scheduler_run")} ORDER BY run_id
            """);
}
