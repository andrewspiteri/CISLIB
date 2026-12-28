using CIS.Audit;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Messaging;
using CIS.Operations;
using CIS.Security;
using CIS.Security.Hosting;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerCalendarProductionTests
{
    [TestMethod]
    public async Task NativeCalendarCommitAcknowledgementLossKeepsCursorEventRunsAndRealOutgoingIntentAtomic()
    {
        CalendarSetup setup = await CalendarSetupAsync();
        await using ManagementHostFixture fixture = setup.Fixture;
        await CalendarWaitUntilDue(setup);
        long before = await CalendarCount(fixture, "outbox", fixture.Options.MessagingSchema);
        using var boundary = new NativeCommitBoundarySource(fixture.Source);
        var services = new ServiceCollection();
        services.AddCisAdoNetDatabase("management", _ => boundary, new()
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
        await using ServiceProvider participant = services.BuildServiceProvider();
        ILocalTransactionFactory transactions = participant.GetRequiredService<ILocalTransactionFactory>();
        await using (SecurityHostContextScope caller = await CalendarScope(setup.Roots[0], fixture, "calendar-owner"))
        {
            IServiceProvider actual = caller.Services;
            var authority = actual.GetRequiredService<PostgreSqlManagementAuthority>();
            var service = new ManagementSchedulerService(actual.GetRequiredService<IDurableOperationService>(), transactions,
                new PostgreSqlManagementStore(transactions, fixture.Options.Persistence, authority),
                actual.GetRequiredService<ICallerContextAccessor>(), actual.GetRequiredService<ICapabilityAuthorizer>(), new(),
                actual.GetRequiredService<IAuditCapture>(), actual.GetRequiredService<IAuditWriter>(), authority, fixture.Options,
                actual.GetRequiredService<IMessageOutbox>());
            // Only this original transaction uses the existing native fault source. Its real
            // commit persists all product rows before the acknowledgement is deliberately lost.
            boundary.FailAfterNextCommit();
            ManagementSchedulerResponse unknown = await service.ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None);
            Assert.AreEqual(503, unknown.Status);
            Assert.AreEqual("management.scheduler.operation_unknown", unknown.Code);
        }
        Assert.AreEqual(1L, await CalendarCount(fixture, "scheduler_event"));
        Assert.AreEqual(1L, await CalendarCount(fixture, "scheduler_run"));
        Assert.AreEqual(before + 2, await CalendarCount(fixture, "outbox", fixture.Options.MessagingSchema));
        string cursor = await CalendarScalarText(fixture, "SELECT last_scheduled_utc::text||'|'||next_due_utc::text FROM {schema}.scheduler_calendar");
        await CalendarProduce(setup, 1);
        Assert.AreEqual(1L, await CalendarCount(fixture, "scheduler_event"));
        Assert.AreEqual(1L, await CalendarCount(fixture, "scheduler_run"));
        Assert.AreEqual(before + 2, await CalendarCount(fixture, "outbox", fixture.Options.MessagingSchema));
        Assert.AreEqual(cursor, await CalendarScalarText(fixture, "SELECT last_scheduled_utc::text||'|'||next_due_utc::text FROM {schema}.scheduler_calendar"));
    }
}
