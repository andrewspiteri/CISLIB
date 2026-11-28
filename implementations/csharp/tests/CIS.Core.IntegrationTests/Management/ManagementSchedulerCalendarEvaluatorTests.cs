using System.Globalization;
using System.Text.Json;
using CIS.CommonTesting;
using CIS.Management;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("ManagementService")]
public sealed class ManagementSchedulerCalendarEvaluatorTests
{
    [TestMethod]
    public void ExplicitCalendarFormVersionPreservesLegacyDefinitionAndUsesTheSameNativeEvaluator()
    {
        var contract = new ManagementConfigurationContractReference("calendar.settings", "1", ManagementSchedulerCalendarProvider.FormSettingsShape);
        ManagementCapabilityDefinition legacy = ManagementSchedulerCalendarProvider.Definition(contract);
        ManagementCapabilityDefinition current = ManagementSchedulerCalendarProvider.DefinitionWithForm(contract);
        Assert.AreEqual("1", legacy.Key.DefinitionVersion);
        Assert.IsNull(legacy.Form);
        Assert.AreEqual("2", current.Key.DefinitionVersion);
        Assert.AreNotEqual(legacy.SemanticDigest, current.SemanticDigest);
        Assert.IsTrue(current.IsSupported);
        Assert.IsTrue(ManagementSchedulerCalendarProvider.IsCalendar(legacy.Key));
        Assert.IsTrue(ManagementSchedulerCalendarProvider.IsCalendar(current.Key));
        Assert.IsFalse(ManagementSchedulerCalendarProvider.IsCalendar(new(current.Key.OwnerApplication, "triggerProvider", current.Key.ExecutionScope, "calendar", "3")));
        ManagementCapabilityDefinition decoded = ManagementSchedulerWire.DecodeResponse<ManagementCapabilityDefinition>(ManagementSchedulerWire.EncodeResponse(current))!;
        Assert.AreEqual("/calendar", decoded.Form!.Fields.Single().Path);
        Assert.AreEqual("calendar", decoded.Form.Fields.Single().Editor);
        ManagementSchedulerCalendar weekly = ManagementSchedulerCalendarProvider.ReadSettings("""
            {"calendar":{"form":"weekly","missedRunPolicy":"skip","localTime":"09:00:00.0000000","timeZoneId":"Europe/Malta","weekdays":[1,2,3,4,5]}}
            """);
        Assert.AreEqual(Utc("2026-11-30T08:00:00Z"), ManagementSchedulerCalendarEvaluator.Preview(weekly, Utc("2026-11-28T00:00:00Z"), 1).Single());
    }

    [TestMethod]
    [DataRow("daily")]
    [DataRow("weekly")]
    [DataRow("fixedDelay")]
    public void FormVersionTwoComposesCompleteNullableDefaultsAndUsesTheStrictNativeCalendarEvaluator(string form)
    {
        const string declared = """{"form":"daily","missedRunPolicy":"skip","delayMs":null,"initialDelayMs":null,"localTime":"09:00:00.0000000","timeZoneId":"Europe/Malta","weekdays":null,"maximumCatchUp":null,"catchUpWindowMs":null,"runImmediately":false,"failurePolicy":"pause"}""";
        string payload = form switch
        {
            "daily" => "{\"calendar\":" + declared + "}",
            "weekly" => """{"calendar":{"form":"weekly","missedRunPolicy":"skip","delayMs":null,"initialDelayMs":null,"localTime":"09:00:00.0000000","timeZoneId":"Europe/Malta","weekdays":[1,2,3,4,5],"maximumCatchUp":null,"catchUpWindowMs":null,"runImmediately":false,"failurePolicy":"pause"}}""",
            _ => """{"calendar":{"form":"fixedDelay","missedRunPolicy":"skip","delayMs":"250","initialDelayMs":null,"localTime":null,"timeZoneId":null,"weekdays":null,"maximumCatchUp":null,"catchUpWindowMs":null,"runImmediately":false,"failurePolicy":"pause"}}"""
        };
        ManagementConfigurationManifest original = ManagementConfigurationCatalogTests.Deployment().Manifest;
        var schema = new ManagementConfigurationSchema("shared.settings", "1", ManagementSchedulerCalendarProvider.FormSettingsShape,
            "{\"calendar\":" + declared + "}")
        {
            ObjectDefaults = [new("/members/calendar", declared)]
        };
        var selected = new ManagementConfigurationOptions(JsonSerializer.Serialize(original with
        {
            Definitions = [schema]
        }, ManagementConfigurationOptions.Json),
            32L * 1024 * 1024);
        ManagementConfigurationSchema captured = selected.Manifest.Definitions.Single();
        var binding = new ManagementConfigurationBindingResource(Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"),
            "managed-a", "Development", "shared.settings", "1", "FirstHost", captured.Shape, captured.DefaultsJson, true, null, null)
        {
            ObjectDefaults = captured.ObjectDefaults
        };
        string digest = ManagementConfigurationWire.ComputePayloadSha256(payload);
        var source = new ManagementConfigurationSourceContent("present", Guid.NewGuid().ToString("D"), digest, payload);
        string composed = ManagementConfigurationComposition.Compose(binding, new(source, new("absent"))).ToJsonString();
        ManagementSchedulerCalendar calendar = ManagementSchedulerCalendarProvider.ReadSettings(composed, ManagementSchedulerCalendarProvider.FormKey);
        Assert.AreEqual(form, calendar.Form);
        Assert.AreEqual("skip", calendar.MissedRunPolicy);
        Assert.AreEqual(form == "fixedDelay" ? "250" : null, calendar.DelayMs);
        Assert.AreEqual(form == "fixedDelay" ? null : "Europe/Malta", calendar.TimeZoneId);
        if (form == "weekly")
        {
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, calendar.Weekdays!.ToArray());
        }
        else
        {
            Assert.IsNull(calendar.Weekdays);
        }
        Assert.IsNotNull(ManagementSchedulerWire.DecodeRequest<ManagementSchedulerCalendar>(ManagementSchedulerWire.EncodeRequest(calendar)));
        Assert.HasCount(form == "fixedDelay" ? 1 : 3, ManagementSchedulerCalendarEvaluator.Preview(calendar, Utc("2026-11-28T00:00:00Z"), 3));
        Assert.AreEqual(payload, source.PayloadJson, "Native interpretation cannot reserialize the original Configuration source.");
        Assert.AreEqual(digest, source.Sha256);
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerCalendarProvider.ReadSettings(composed));
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerCalendarProvider.ReadSettings(composed, ManagementSchedulerCalendarProvider.Key));
    }

    [TestMethod]
    [DataRow("{\"calendar\":{\"form\":null,\"missedRunPolicy\":\"skip\"}}")]
    [DataRow("{\"calendar\":{\"form\":\"daily\",\"missedRunPolicy\":null}}")]
    [DataRow("{\"calendar\":{\"form\":\"daily\",\"missedRunPolicy\":\"skip\",\"localTime\":\"09:00:00.0000000\",\"timeZoneId\":\"UTC\",\"runImmediately\":null}}")]
    [DataRow("{\"calendar\":{\"form\":\"daily\",\"missedRunPolicy\":\"skip\",\"localTime\":\"09:00:00.0000000\",\"timeZoneId\":\"UTC\",\"failurePolicy\":null}}")]
    [DataRow("{\"calendar\":{\"form\":\"daily\",\"missedRunPolicy\":\"skip\",\"localTime\":\"09:00:00.0000000\",\"timeZoneId\":\"UTC\",\"unknown\":null}}")]
    [DataRow("{\"calendar\":{\"form\":\"daily\",\"missedRunPolicy\":\"skip\",\"localTime\":\"09:00:00.0000000\",\"timeZoneId\":\"UTC\",\"delayMs\":null,\"delayMs\":null}}")]
    [DataRow("{\"calendar\":{\"form\":\"fixedDelay\",\"missedRunPolicy\":\"skip\",\"delayMs\":250}}")]
    [DataRow("{\"calendar\":{\"form\":\"weekly\",\"missedRunPolicy\":\"skip\",\"localTime\":\"09:00:00.0000000\",\"timeZoneId\":\"UTC\",\"weekdays\":[1,null]}}")]
    public void FormVersionTwoNullNormalizationRetainsRequiredUnknownDuplicateAndTypeRejection(string payload)
    {
        Assert.ThrowsExactly<ArgumentException>(() => ManagementSchedulerCalendarProvider.ReadSettings(payload, ManagementSchedulerCalendarProvider.FormKey));
    }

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
