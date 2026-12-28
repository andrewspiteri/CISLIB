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
    internal static readonly MessageContract EventContract = new("cis.scheduler.calendar-event", 1);

    internal static ManagementCapabilityDefinition Definition(ManagementConfigurationContractReference configuration)
        => new(Key, "Management calendar", ["inspect", "createConfigured", "configure"], configurationContract: configuration,
            eventContract: EventContract, eventShape: new("object", false,
            [new("scheduledAtUtc", true, new("string", false)), new("localDate", true, new("string", false)),
                new("timeZoneId", true, new("string", false)), new("form", true, new("string", false))]));

    internal static bool IsCalendar(ManagementCapabilityKey key) => key == Key;

    internal static ManagementSchedulerCalendar ReadSettings(string payload, bool validateAvailability = true)
    {
        using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Count() != 1
            || !document.RootElement.TryGetProperty("calendar", out JsonElement calendar))
        {
            throw new ArgumentException("Calendar settings contain only the fixed calendar object.", nameof(payload));
        }
        ManagementSchedulerCalendar captured = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerCalendar>(Encoding.UTF8.GetBytes(calendar.GetRawText()))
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
