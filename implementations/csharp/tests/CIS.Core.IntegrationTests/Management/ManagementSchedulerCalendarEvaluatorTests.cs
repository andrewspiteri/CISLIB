using System.Globalization;
using CIS.CommonTesting;
using CIS.Management;
using CIS.Management.Service.Scheduler;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("ManagementService")]
public sealed class ManagementSchedulerCalendarEvaluatorTests
{
    [TestMethod]
    public void DailyPreviewSkipsNonexistentTimeAndChoosesEarlierRepeatedInstant()
    {
        ManagementSchedulerCalendar calendar = Daily("runLatestOnce", "Europe/Malta", "02:30:00.0000000");
        CollectionAssert.AreEqual(new[] { Utc("2027-03-29T00:30:00Z"), Utc("2027-03-30T00:30:00Z") },
            ManagementSchedulerCalendarEvaluator.Preview(calendar, Utc("2027-03-28T00:00:00Z"), 2).ToArray());
        CollectionAssert.AreEqual(new[] { Utc("2026-10-25T00:30:00Z"), Utc("2026-10-26T01:30:00Z") },
            ManagementSchedulerCalendarEvaluator.Preview(calendar, Utc("2026-10-25T00:00:00Z"), 2).ToArray());
    }

    [TestMethod]
    public void WeeklyGapRetainsNextWeekAndUnavailableZoneRefusesActivation()
    {
        var weekly = new ManagementSchedulerCalendar("weekly", "runLatestOnce", LocalTime: "02:30:00.0000000",
            TimeZoneId: "Europe/Malta", Weekdays: [0]);
        Assert.AreEqual(Utc("2027-04-04T00:30:00Z"), ManagementSchedulerCalendarEvaluator.NextAfter(weekly, Utc("2027-03-27T12:00:00Z")));
        Assert.ThrowsExactly<TimeZoneNotFoundException>(() => ManagementSchedulerCalendarEvaluator.Validate(weekly with { TimeZoneId = "Missing/CalendarZone" }));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerCalendarEvaluator.Validate(
            new("weekly", "runLatestOnce", LocalTime: "02:30:00.0000000", TimeZoneId: "Europe/Malta", Weekdays: [0, 0])));
    }

    [TestMethod]
    public void AllMissedPoliciesPreserveBoundedChronologicalContinuation()
    {
        DateTimeOffset after = Utc("2026-11-20T09:00:00Z");
        DateTimeOffset now = Utc("2026-11-28T10:00:00Z");
        ManagementSchedulerCalendarBatch skipped = ManagementSchedulerCalendarEvaluator.EvaluateDue(Daily("skip"), after, now, true);
        Assert.AreEqual(0, skipped.Instants.Count);
        Assert.AreEqual(8L, skipped.SkippedCount);
        Assert.AreEqual(Utc("2026-11-29T09:00:00Z"), skipped.NextUtc);
        ManagementSchedulerCalendarBatch latest = ManagementSchedulerCalendarEvaluator.EvaluateDue(Daily("runLatestOnce"), after, now, true);
        CollectionAssert.AreEqual(new[] { Utc("2026-11-28T09:00:00Z") }, latest.Instants.ToArray());
        var bounded = Daily("catchUpBounded") with
        {
            MaximumCatchUp = 2,
            CatchUpWindowMs = "259200000"
        };
        ManagementSchedulerCalendarBatch first = ManagementSchedulerCalendarEvaluator.EvaluateDue(bounded, after, now, true);
        CollectionAssert.AreEqual(new[] { Utc("2026-11-26T09:00:00Z"), Utc("2026-11-27T09:00:00Z") }, first.Instants.ToArray());
        Assert.AreEqual(5L, first.SkippedCount);
        Assert.IsTrue(first.MoreDue);
        ManagementSchedulerCalendarBatch remaining = ManagementSchedulerCalendarEvaluator.EvaluateDue(bounded, first.Instants[^1], now, false);
        CollectionAssert.AreEqual(new[] { Utc("2026-11-28T09:00:00Z") }, remaining.Instants.ToArray());
        Assert.IsFalse(remaining.MoreDue);
    }

    [TestMethod]
    public void OrdinaryWakeupLatenessDoesNotTurnSkipIntoNeverRun()
    {
        var clock = new ManualTimeProvider(Utc("2026-11-28T08:59:59Z"));
        clock.Advance(TimeSpan.FromSeconds(6));
        ManagementSchedulerCalendarBatch due = ManagementSchedulerCalendarEvaluator.EvaluateDue(Daily("skip"),
            Utc("2026-11-27T09:00:00Z"), clock.GetUtcNow(), false);
        CollectionAssert.AreEqual(new[] { Utc("2026-11-28T09:00:00Z") }, due.Instants.ToArray());
        Assert.AreEqual(0, ManagementSchedulerCalendarEvaluator.EvaluateDue(Daily("skip"),
            Utc("2026-11-27T09:00:00Z"), clock.GetUtcNow(), true).Instants.Count);
    }

    [TestMethod]
    public void ActivationBoundaryIsStrictAndBatchCannotExceed100()
    {
        DateTimeOffset boundary = Utc("2026-11-28T09:00:00Z");
        Assert.AreEqual(Utc("2026-11-29T09:00:00Z"), ManagementSchedulerCalendarEvaluator.Preview(Daily("runLatestOnce"), boundary, 1)[0]);
        var bounded = Daily("catchUpBounded") with
        {
            MaximumCatchUp = 1000,
            CatchUpWindowMs = "4233600000"
        };
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerCalendarEvaluator.EvaluateDue(bounded, boundary, boundary, false, 101));
    }

    [TestMethod]
    public void FixedDelayUsesActualCompletionAndNeverInventsRepeatedPreviewOrUnknownSuccessor()
    {
        var calendar = new ManagementSchedulerCalendar("fixedDelay", "skip", DelayMs: "1000.0001");
        DateTimeOffset boundary = Utc("2026-11-28T09:00:00Z");
        TimeSpan delay = TimeSpan.FromTicks(10_000_001);
        Assert.AreEqual(1, ManagementSchedulerCalendarEvaluator.Preview(calendar, boundary, 10).Count);
        Assert.AreEqual(boundary + delay, ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, null, false, false, false));
        DateTimeOffset completed = boundary.AddMinutes(2);
        Assert.AreEqual(completed + delay, ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, completed, false, false, false));
        Assert.IsNull(ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, completed, true, false, false));
        Assert.AreEqual(completed + delay, ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar with
        {
            FailurePolicy = "continue"
        }, boundary,
            completed, true, false, false));
        Assert.IsNull(ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, null, false, true, true));
        Assert.AreEqual(boundary + delay, ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, completed, true, false, true));
    }

    [TestMethod]
    public void CanonicalCalendarIdentityUsesAuthoritySourceEnvironmentAndInstantOnly()
    {
        DateTimeOffset due = Utc("2026-11-28T09:00:00Z");
        string first = ManagementSchedulerCalendarProvider.EventId("authority", "Development", "application", "trigger", due);
        Assert.AreEqual(first, ManagementSchedulerCalendarProvider.EventId("authority", "Development", "application", "trigger", due.ToOffset(TimeSpan.FromHours(2))));
        Assert.AreNotEqual(first, ManagementSchedulerCalendarProvider.EventId("other", "Development", "application", "trigger", due));
        Assert.AreNotEqual(first, ManagementSchedulerCalendarProvider.EventId("authority", "Production", "application", "trigger", due));
        Assert.AreNotEqual(first, ManagementSchedulerCalendarProvider.EventId("authority", "Development", "application", "other", due));
        Assert.AreNotEqual(first, ManagementSchedulerCalendarProvider.EventId("authority", "Development", "application", "trigger", due.AddTicks(1)));
    }

    [TestMethod]
    public void SharedDatabaseScanGapDistinguishesOrdinaryLatenessFromInterruptedProduction()
    {
        DateTimeOffset previous = Utc("2026-11-28T08:59:59Z");
        Assert.IsFalse(ManagementSchedulerCalendarEvaluator.HasProductionGap(previous, previous.AddSeconds(5)));
        Assert.IsFalse(ManagementSchedulerCalendarEvaluator.HasProductionGap(previous, previous.AddSeconds(55)));
        Assert.IsFalse(ManagementSchedulerCalendarEvaluator.HasProductionGap(previous, previous.AddMinutes(2)));
        Assert.IsTrue(ManagementSchedulerCalendarEvaluator.HasProductionGap(previous, previous.AddMinutes(2).AddTicks(1)));
        ManagementSchedulerCalendarBatch result = ManagementSchedulerCalendarEvaluator.EvaluateDue(Daily("skip"),
            Utc("2026-11-27T09:00:00Z"), previous.AddMinutes(3), true);
        Assert.AreEqual(0, result.Instants.Count);
        Assert.AreEqual(Utc("2026-11-29T09:00:00Z"), result.NextUtc);
    }

    [TestMethod]
    public void CatchUpAtTheRepresentableBoundaryDoesNotInventASentinelOccurrence()
    {
        var calendar = Daily("catchUpBounded", time: "00:00:00.0000000") with
        {
            MaximumCatchUp = 1,
            CatchUpWindowMs = "1"
        };
        ManagementSchedulerCalendarBatch result = ManagementSchedulerCalendarEvaluator.EvaluateDue(calendar,
            Utc("9999-12-30T00:00:00Z"), DateTimeOffset.MaxValue, true);
        Assert.AreEqual(0, result.Instants.Count);
        Assert.IsNull(result.NextUtc);
        Assert.IsFalse(result.MoreDue);
    }

    private static ManagementSchedulerCalendar Daily(string policy, string zone = "UTC", string time = "09:00:00.0000000")
        => new("daily", policy, LocalTime: time, TimeZoneId: zone);

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
