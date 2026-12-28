using System.Net;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Security;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeCalendarLocalDatePreviewAndAdmissionPreserveTheFullResourceAndOriginalJobScope()
    {
        ManagementSchedulerOptions selected = Deployment(
            input: new("object", false, [new("Date", true, new("string", false))]),
            payload: new("object", false, [new("Instant", true, new("string", false))]));
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        string resource = new('r', 300);
        ManagementSchedulerTask task = await AddTask(fixture, setup,
            [new("/Date", "transform", SourcePath: "/Instant", Transformation: ManagementSchedulerAdmissionMapper.CalendarLocalDateContract,
                ParametersJson: "{\"timeZoneId\":\"Europe/Malta\"}")], resource: new("constant", resource));
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract,
            "{\"Instant\":\"2026-01-31T23:30:00.0000000Z\"}");
        using HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence);
        await Receipt(response);
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        Assert.AreEqual(task.TaskId, capsule.TaskId);
        Assert.AreEqual(resource, capsule.ResourceId);
        Assert.AreEqual(JobKey.ExecutionScope, capsule.OriginalOperation.RequestedScope);
        Assert.AreEqual(capsule.RunId, capsule.OriginalOperation.Key);
        using JsonDocument command = JsonDocument.Parse(capsule.InputEnvelopeJson);
        Assert.AreEqual("2026-02-01", command.RootElement.GetProperty("payload").GetProperty("Date").GetString());
        Assert.IsNull(capsule.OriginalResultContract,
            "A result summary or execution-contract name cannot invent a typed original business-result contract.");
    }

    [TestMethod]
    public async Task TwoGenuineSourcePublishersCannotCreateAnotherOccurrenceByChangingTheirActorScope()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        const string publisher = "workload-b-other";
        await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                Grant(publisher, "management.scheduler.events.submit", SchedulerAuthority.TriggerResource),
                Grant(publisher, "management.scheduler.receipts.read", SchedulerAuthority.TriggerResource)
            }).ToArray(), original.IdentityMappings.Append(new SecurityIdentityMapping(
                new(ManagementHostFixture.Issuer, publisher), "managed-b", "Development")).ToArray()));
        var occurrence = new ManagementSchedulerEventCommand(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"one source identity\"}");
        using (HttpResponseMessage first = await Submit(fixture.Client("workload-b"), fixture, setup, occurrence))
        {
            await Receipt(first);
        }
        long outgoing = await Rows(fixture, fixture.Options.MessagingSchema, "outbox");
        using (HttpResponseMessage conflict = await Submit(fixture.Client(publisher, 2), fixture, setup, occurrence))
        {
            await AdmissionLimitProblem(conflict, "management.scheduler.event_conflict");
        }
        ManagementSchedulerEventReceipt original = await ReadReceipt(fixture.Client(publisher, 2), fixture, setup, occurrence.EventId);
        Assert.IsNull(original.RunIds);
        Assert.IsNull(original.RunCount);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(outgoing, await Rows(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual("workload-b", (await Capsules(fixture)).Single().Producer.Subject);
    }
}
