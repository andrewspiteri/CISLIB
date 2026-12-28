using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CIS.Management.Service.Configuration;
using CIS.Management.Wire;
using CIS.Messaging;

namespace CIS.Management.Service.Scheduler;

internal sealed record SchedulerMappedInvocation(string ResourceId, string InputJson);

/// <summary>Finite admission-side mapping of already declared source data; performs no external work.</summary>
internal static class ManagementSchedulerAdmissionMapper
{
    internal static readonly MessageContract CalendarLocalDateContract = new("cis.scheduler.calendar-local-date", 1);
    internal static readonly MessageContract ManualEventContract = new("cis.scheduler.manual", 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth
    };

    internal static bool TryMap(ManagementSchedulerTaskDraft draft, ManagementCapabilityDefinition job,
        ManagementCapabilityDefinition provider, ManagementSchedulerEventCommand source,
        out SchedulerMappedInvocation? mapped, out string? code)
    {
        mapped = null;
        code = "management.scheduler.event_invalid";
        try
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(provider);
            // Ordinary events retain their closed source framing, contract and full payload checks.
            ManagementSchedulerWire.EncodeRequest(source);
            if (provider.EventContract != source.Contract)
            {
                code = "management.scheduler.input_contract_mismatch";
                return false;
            }
            return TryMapPayload(draft, job, provider, source.PayloadJson, manual: false, out mapped, out code);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static bool TryMapManual(ManagementSchedulerTaskDraft draft, ManagementCapabilityDefinition job,
        ManagementCapabilityDefinition provider, out SchedulerMappedInvocation? mapped, out string? code)
        // The native owner supplies the fixed manual contract and original occurrence facts.
        // This private empty payload fabricates none of the configured provider's required fields.
        => TryMapPayload(draft, job, provider, "{}", manual: true, out mapped, out code);

    private static bool TryMapPayload(ManagementSchedulerTaskDraft draft, ManagementCapabilityDefinition job,
        ManagementCapabilityDefinition provider, string payloadJson, bool manual,
        out SchedulerMappedInvocation? mapped, out string? code)
    {
        mapped = null;
        code = "management.scheduler.input_invalid";
        try
        {
            ArgumentNullException.ThrowIfNull(draft);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(provider);
            // The existing codec preserves strict mapping JSON and individual bounds for both paths.
            ManagementSchedulerWire.EncodeRequest(new ManagementSchedulerTaskPreviewCommand(1, draft));
            if (job.Key != draft.Job || job.Key.Kind != "job" || !job.IsSupported || job.InputShape is null || job.InputContract is null
                || provider.Key.Kind != "triggerProvider" || !provider.IsSupported || provider.EventShape is null)
            {
                code = "management.scheduler.input_contract_mismatch";
                return false;
            }

            code = "management.scheduler.event_invalid";
            using JsonDocument payload = JsonDocument.Parse(payloadJson,
                new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
            if (!manual && !ManagementConfigurationStructure.ValidateComplete(provider.EventShape, payload.RootElement).Valid)
            {
                return false;
            }
            if (draft.InputMappings.Any(mapping => draft.InputMappings.Any(other =>
                other.TargetPath.StartsWith(mapping.TargetPath + "/", StringComparison.Ordinal))))
            {
                code = "management.scheduler.mapper_unsupported";
                return false;
            }

            code = "management.scheduler.resource_invalid";
            string? resource;
            if (draft.Resource.Kind == "constant")
            {
                resource = draft.Resource.Constant;
            }
            else if (draft.Resource.Kind == "field"
                && ShapeAt(provider.EventShape, draft.Resource.EventPath!)?.Kind == "string"
                && ValueAt(payload.RootElement, draft.Resource.EventPath!, out JsonElement value)
                && value.ValueKind == JsonValueKind.String)
            {
                resource = value.GetString();
            }
            else
            {
                return false;
            }
            if (!ManagementWire.IsUtf8Text(resource, 512))
            {
                return false;
            }

            var input = new JsonObject();
            foreach (ManagementSchedulerInputMapping mapping in draft.InputMappings)
            {
                code = "management.scheduler.mapper_unsupported";
                ManagementConfigurationShape? targetShape = ShapeAt(job.InputShape, mapping.TargetPath);
                if (targetShape is null)
                {
                    return false;
                }
                string raw;
                if (mapping.Kind == "constant")
                {
                    raw = mapping.ConstantJson!;
                }
                else if (mapping.Kind == "field")
                {
                    ManagementConfigurationShape? sourceShape = ShapeAt(provider.EventShape, mapping.SourcePath!);
                    if (sourceShape is null || JsonSerializer.Serialize(sourceShape, Json) != JsonSerializer.Serialize(targetShape, Json))
                    {
                        code = "management.scheduler.input_contract_mismatch";
                        return false;
                    }
                    code = "management.scheduler.input_invalid";
                    if (!ValueAt(payload.RootElement, mapping.SourcePath!, out JsonElement field))
                    {
                        return false;
                    }
                    raw = field.GetRawText();
                }
                else if (IsCalendarLocalDateMapping(mapping, ShapeAt(provider.EventShape, mapping.SourcePath!), targetShape))
                {
                    code = "management.scheduler.input_invalid";
                    if (!ValueAt(payload.RootElement, mapping.SourcePath!, out JsonElement instant)
                        || instant.ValueKind != JsonValueKind.String || !ManagementWire.IsTimestamp(instant.GetString()))
                    {
                        return false;
                    }
                    _ = TryCalendarTimeZone(mapping, out TimeZoneInfo? zone);
                    DateTimeOffset utc = DateTimeOffset.ParseExact(instant.GetString()!, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                    raw = JsonSerializer.Serialize(TimeZoneInfo.ConvertTime(utc, zone!).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                }
                else
                {
                    return false;
                }

                code = "management.scheduler.input_invalid";
                using JsonDocument selected = JsonDocument.Parse(raw,
                    new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
                if (!ManagementConfigurationStructure.ValidateComplete(targetShape, selected.RootElement).Valid)
                {
                    return false;
                }
                // JsonNode retains numbers as parsed JSON tokens, without converting through double.
                Assign(input, mapping.TargetPath, JsonNode.Parse(selected.RootElement.GetRawText()));
            }

            string inputJson = input.ToJsonString(Json);
            if (Encoding.UTF8.GetByteCount(inputJson) > ManagementSchedulerLimits.MaximumPayloadBytes)
            {
                code = "management.scheduler.input_too_large";
                return false;
            }
            code = "management.scheduler.input_invalid";
            using JsonDocument complete = JsonDocument.Parse(inputJson,
                new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
            if (!ManagementConfigurationStructure.ValidateComplete(job.InputShape, complete.RootElement).Valid)
            {
                return false;
            }
            mapped = new(resource!, inputJson);
            code = null;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or JsonException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    internal static bool IsCalendarLocalDateMapping(ManagementSchedulerInputMapping mapping,
        ManagementConfigurationShape? sourceShape, ManagementConfigurationShape? targetShape)
        => mapping.Kind == "transform" && mapping.Transformation == CalendarLocalDateContract
            && sourceShape?.Kind == "string" && targetShape?.Kind == "string" && TryCalendarTimeZone(mapping, out _);

    private static bool TryCalendarTimeZone(ManagementSchedulerInputMapping mapping, out TimeZoneInfo? zone)
    {
        zone = null;
        if (mapping.ParametersJson is null)
        {
            return false;
        }
        try
        {
            using JsonDocument parameters = JsonDocument.Parse(mapping.ParametersJson,
                new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
            if (parameters.RootElement.ValueKind != JsonValueKind.Object || parameters.RootElement.EnumerateObject().Count() != 1
                || !parameters.RootElement.TryGetProperty("timeZoneId", out JsonElement value) || value.ValueKind != JsonValueKind.String
                || !ManagementWire.IsScalarText(value.GetString(), 255))
            {
                return false;
            }
            zone = TimeZoneInfo.FindSystemTimeZoneById(value.GetString()!);
            return zone.HasIanaId;
        }
        catch (Exception error) when (error is JsonException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    private static ManagementConfigurationShape? ShapeAt(ManagementConfigurationShape shape, string pointer)
    {
        ManagementConfigurationShape? current = shape;
        foreach (string part in Parts(pointer))
        {
            current = current?.Kind == "object" ? current.Members?.FirstOrDefault(member => member.Name == part)?.Shape : null;
        }
        return current;
    }

    private static bool ValueAt(JsonElement value, string pointer, out JsonElement selected)
    {
        selected = value;
        foreach (string part in Parts(pointer))
        {
            if (selected.ValueKind != JsonValueKind.Object || !selected.TryGetProperty(part, out selected))
            {
                return false;
            }
        }
        return true;
    }

    private static string[] Parts(string pointer)
        => pointer.Split('/').Skip(1).Select(part => part.Replace("~1", "/", StringComparison.Ordinal)
            .Replace("~0", "~", StringComparison.Ordinal)).ToArray();

    private static void Assign(JsonObject root, string pointer, JsonNode? value)
    {
        string[] path = Parts(pointer);
        JsonObject parent = root;
        foreach (string part in path.Take(path.Length - 1))
        {
            if (parent[part] is not JsonObject child)
            {
                child = new JsonObject();
                parent[part] = child;
            }
            parent = child;
        }
        parent[path[^1]] = value;
    }
}
