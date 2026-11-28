using System.Text.Json;
using CIS.Audit;
using CIS.Management.Wire;

namespace CIS.Management.Service.Scheduler;

internal sealed record ManagementSchedulerAuditDetails(string ApplicationId, string ObjectId, string Family,
    string Intent, string Reason, string Code, string? PreviousETag, string? ResultingETag, string? Revision);

internal static class ManagementSchedulerAudit
{
    internal static readonly AuditEventDefinition<ManagementSchedulerAuditDetails> Definition = new(
        "cis.management.scheduler.decision", 1, AuditCategory.Administration, new Codec(),
        requireTarget: true, requireOperationReference: true);

    internal static readonly AuditEventDefinition<ManagementSchedulerAuditDetails> EventDefinition = new(
        "cis.management.scheduler.event-admission", 1, AuditCategory.Administration, new Codec(), requireTarget: true);

    private sealed class Codec : IAuditDetailsCodec<ManagementSchedulerAuditDetails>
    {
        public void Validate(ManagementSchedulerAuditDetails value)
        {
            if (!ManagementWire.IsUuid(value.ApplicationId) || !ManagementWire.IsUuid(value.ObjectId)
                || value.Family is not ("trigger" or "task" or "run") || value.Intent is not ("create" or "update" or "state" or "manual" or "event" or "cancel")
                || !ManagementWire.IsUtf8Text(value.Reason, 1024) || !ManagementWire.IsUtf8Text(value.Code, 128)
                || value.PreviousETag is not null && !ManagementWire.IsStrongETag(value.PreviousETag)
                || value.ResultingETag is not null && !ManagementWire.IsStrongETag(value.ResultingETag)
                || value.Revision is not null && !ManagementWire.IsOrderedInteger(value.Revision))
            {
                throw new ArgumentException("Capture only bounded actual scheduler decision metadata.", nameof(value));
            }
        }

        public void Write(Utf8JsonWriter writer, ManagementSchedulerAuditDetails value)
        {
            writer.WriteStartObject();
            writer.WriteString("applicationId", value.ApplicationId);
            writer.WriteString("objectId", value.ObjectId);
            writer.WriteString("family", value.Family);
            writer.WriteString("intent", value.Intent);
            writer.WriteString("reason", value.Reason);
            writer.WriteString("code", value.Code);
            if (value.PreviousETag is not null)
            {
                writer.WriteString("previousETag", value.PreviousETag);
            }
            if (value.ResultingETag is not null)
            {
                writer.WriteString("resultingETag", value.ResultingETag);
            }
            if (value.Revision is not null)
            {
                writer.WriteString("revision", value.Revision);
            }
            writer.WriteEndObject();
        }
    }
}
