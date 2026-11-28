using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CIS.Management.Wire;
using CIS.Messaging;

namespace CIS.Management.Service.Scheduler;

internal static class ManagementSchedulerCalendarProvider
{
    internal static ManagementCapabilityKey Key => new(EnvironmentOptions.ApplicationName, "triggerProvider", "management.scheduler", "calendar", "1");
    internal static ManagementCapabilityKey FormKey => new(EnvironmentOptions.ApplicationName, "triggerProvider", "management.scheduler", "calendar", "2");
    internal static readonly MessageContract EventContract = new("cis.scheduler.calendar-event", 1);

    internal static ManagementCapabilityDefinition Definition(ManagementConfigurationContractReference configuration)
        => new(Key, "Management calendar", ["inspect", "createConfigured", "configure"], configurationContract: configuration,
            eventContract: EventContract, eventShape: new("object", false,
            [new("scheduledAtUtc", true, new("string", false)), new("localDate", true, new("string", false)),
                new("timeZoneId", true, new("string", false)), new("form", true, new("string", false))]));

    // Version one remains byte-for-byte the legacy immutable declaration. Hosts
    // explicitly select version two when provisioning the supported owner form.
    internal static ManagementCapabilityDefinition DefinitionWithForm(ManagementConfigurationContractReference configuration)
        => new(FormKey, "Management calendar", ["inspect", "createConfigured", "configure"], configurationContract: configuration,
            eventContract: EventContract, eventShape: new("object", false,
            [new("scheduledAtUtc", true, new("string", false)), new("localDate", true, new("string", false)),
                new("timeZoneId", true, new("string", false)), new("form", true, new("string", false))]),
            form: new([new("/calendar", "calendar", "Schedule",
                "Daily, Weekly or completion-based FixedDelay. Preview uses the authoritative calendar evaluator.")]));

    internal static ManagementConfigurationShape FormSettingsShape => new("object", false,
    [new("calendar", true, new("object", false,
        [new("form", true, new("string", false, AllowedValues: ["daily", "weekly", "fixedDelay"])),
            new("missedRunPolicy", true, new("string", false, AllowedValues: ["skip", "runLatestOnce", "catchUpBounded"])),
            new("delayMs", false, new("string", true)), new("initialDelayMs", false, new("string", true)),
            new("localTime", false, new("string", true)), new("timeZoneId", false, new("string", true)),
            new("weekdays", false, new("array", true, Element: new("integer", false))),
            new("maximumCatchUp", false, new("integer", true)), new("catchUpWindowMs", false, new("string", true)),
            new("runImmediately", false, new("boolean", false)),
            new("failurePolicy", false, new("string", false, AllowedValues: ["pause", "continue"]))]))]);

    internal static bool IsCalendar(ManagementCapabilityKey key) => key == Key || key == FormKey;

    internal static ManagementSchedulerCalendar ReadSettings(string payload, bool validateAvailability = true)
        => ReadSettingsCore(payload, validateAvailability, optionalNulls: false);

    internal static ManagementSchedulerCalendar ReadSettings(string payload, ManagementCapabilityKey provider, bool validateAvailability = true)
        => ReadSettingsCore(payload, validateAvailability, optionalNulls: provider == FormKey);

    private static ManagementSchedulerCalendar ReadSettingsCore(string payload, bool validateAvailability, bool optionalNulls)
    {
        // The existing source codec rejects duplicate members and invalid/bounded
        // JSON before any v2 null normalization can remove an original token.
        _ = ManagementConfigurationWire.ComputePayloadSha256(payload);
        byte[] source = Encoding.UTF8.GetBytes(payload);
        using JsonDocument document = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Count() != 1
            || !document.RootElement.TryGetProperty("calendar", out JsonElement calendar))
        {
            throw new ArgumentException("Calendar settings contain only the fixed calendar object.", nameof(payload));
        }
        byte[] calendarBytes = Encoding.UTF8.GetBytes(calendar.GetRawText());
        if (optionalNulls && calendar.ValueKind == JsonValueKind.Object)
        {
            // V2's nullable inactive form fields survive Configuration composition.
            // Interpret only those explicit nulls as absent in a detached evaluator
            // candidate; the original source, release bytes and digest stay intact.
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output))
            {
                writer.WriteStartObject();
                foreach (JsonProperty property in calendar.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Null && property.Name is ("delayMs" or "initialDelayMs"
                        or "localTime" or "timeZoneId" or "weekdays" or "maximumCatchUp" or "catchUpWindowMs"))
                    {
                        continue;
                    }
                    property.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            calendarBytes = output.ToArray();
        }
        ManagementSchedulerCalendar captured = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerCalendar>(calendarBytes)
            ?? throw new ArgumentException("Supply a complete supported calendar.", nameof(payload));
        if (validateAvailability)
        {
            _ = ManagementSchedulerCalendarEvaluator.Validate(captured);
        }
        return captured;
    }

    internal static string EventId(string authorityId, string environment, string applicationId, string triggerId, DateTimeOffset scheduledUtc)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', "cis.management.calendar.instant.v1",
            authorityId, environment, applicationId, triggerId, Timestamp(scheduledUtc))));
        bytes[6] = (byte)((bytes[6] & 15) | 80);
        bytes[8] = (byte)((bytes[8] & 63) | 128);
        return new Guid(bytes.AsSpan(0, 16), bigEndian: true).ToString("D");
    }

    internal static string Payload(ManagementSchedulerCalendar calendar, DateTimeOffset scheduledUtc)
    {
        TimeZoneInfo zone = calendar.TimeZoneId is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZoneId);
        return JsonSerializer.Serialize(new
        {
            scheduledAtUtc = Timestamp(scheduledUtc),
            localDate = TimeZoneInfo.ConvertTime(scheduledUtc, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            timeZoneId = calendar.TimeZoneId ?? "UTC",
            form = calendar.Form
        });
    }

    internal static string Timestamp(DateTimeOffset instant)
        => instant.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
}
