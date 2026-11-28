using System.Data.Common;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal static string SchedulerParticipationPosition(ManagementCapabilityParticipation value)
        => JsonSerializer.Serialize(new[] { value.Key.OwnerApplication, value.Key.Kind, value.Key.ExecutionScope,
            value.Key.DefinitionId, value.Key.DefinitionVersion, value.RegistrationId });

    internal Task<ManagementStoreResult<IReadOnlyList<ManagementCapabilityParticipation>>> ReadSchedulerParticipationAsync(
        string applicationId, ManagementCapabilityQuery? query, string? after, int take, ManagementSchedulerOptions selected,
        CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Page(take);
        take = Math.Min(take, selected.WireLimits.MaximumPageSize);
        query ??= new();
        _ = ManagementSchedulerWire.EncodeRequest(query, selected.WireLimits);
        string[]? position = after is null ? null : JsonSerializer.Deserialize<string[]>(after);
        if (position is not null && (position.Length != 6 || !ManagementWire.IsUuid(position[5])))
        {
            throw new ArgumentException("Retain the complete exact capability and disclosed registration position.", nameof(after));
        }
        if (position is not null)
        {
            _ = new ManagementCapabilityKey(position[0], position[1], position[2], position[3], position[4]);
        }
        return RunCoreAsync<IReadOnlyList<ManagementCapabilityParticipation>>(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, next) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, next);
            string owner = "c.value->'key'->>'ownerApplication'";
            string kind = "c.value->'key'->>'kind'";
            string scope = "c.value->'key'->>'executionScope'";
            string id = "c.value->'key'->>'definitionId'";
            string version = "c.value->'key'->>'definitionVersion'";
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT r.registration_id,r.inventory_sequence::text,
                    convert_from(r.inventory_body,'UTF8')::jsonb->>'observedAtUtc',r.inventory_received_at,
                    CASE WHEN r.closed_at IS NOT NULL THEN 'closed'
                        WHEN GREATEST(r.registered_at,r.observation_received_at,r.inventory_received_at)<clock_timestamp()-(@stale*interval '1 second') THEN 'stale'
                        ELSE 'active' END,
                    CASE WHEN r.inventory_received_at<clock_timestamp()-(@stale*interval '1 second') THEN 'stale' ELSE 'current' END,
                    c.value::text,octet_length(d.body),d.body,d.digest
                FROM {Table("management_registration")} r JOIN {Table("management_application")} a ON a.application_id=r.application_id
                CROSS JOIN LATERAL jsonb_array_elements(COALESCE(convert_from(r.inventory_body,'UTF8')::jsonb->'capabilities','[]'::jsonb)) c(value)
                LEFT JOIN {Table("scheduler_definition")} d ON d.available AND d.owner_application={owner} AND d.kind={kind}
                    AND d.execution_scope={scope} AND d.definition_id={id} AND d.definition_version=CAST({version} AS bigint)
                WHERE r.application_id=@app AND {owner}=a.application
                    AND (CAST(@kind AS text) IS NULL OR {kind}=CAST(@kind AS text))
                    AND (CAST(@scope AS text) IS NULL OR {scope}=CAST(@scope AS text))
                    AND (CAST(@id AS text) IS NULL OR {id}=CAST(@id AS text))
                    AND (CAST(@version AS text) IS NULL OR {version}=CAST(@version AS text))
                    AND (CAST(@owner_after AS text) IS NULL OR
                        ({owner} COLLATE "C",{kind} COLLATE "C",{scope} COLLATE "C",{id} COLLATE "C",{version} COLLATE "C",r.registration_id)>
                        (CAST(@owner_after AS text) COLLATE "C",CAST(@kind_after AS text) COLLATE "C",CAST(@scope_after AS text) COLLATE "C",
                            CAST(@id_after AS text) COLLATE "C",CAST(@version_after AS text) COLLATE "C",CAST(@registration_after AS uuid)))
                ORDER BY {owner} COLLATE "C",{kind} COLLATE "C",{scope} COLLATE "C",{id} COLLATE "C",{version} COLLATE "C",r.registration_id LIMIT @take
                """, ("app", app), ("kind", query.Kind), ("scope", query.ExecutionScope), ("id", query.DefinitionId),
                ("version", query.DefinitionVersion), ("stale", Options.StaleAfter.TotalSeconds), ("take", take + 1),
                ("owner_after", position?[0]), ("kind_after", position?[1]), ("scope_after", position?[2]),
                ("id_after", position?[3]), ("version_after", position?[4]), ("registration_after", position is null ? null : Guid.Parse(position[5])));
            await using DbDataReader reader = await command.ExecuteReaderAsync(next);
            var rows = new List<ManagementCapabilityParticipation>();
            int remaining = selected.WireLimits.MaximumBodyBytes - 4096;
            bool more = false;
            while (await reader.ReadAsync(next))
            {
                if (rows.Count >= take)
                {
                    more = true;
                    break;
                }
                ManagementCapabilityInventory report = JsonSerializer.Deserialize<ManagementCapabilityInventory>(reader.GetString(6), Json)
                    ?? throw new ManagementSchemaException("The retained exact capability observation is unreadable.");
                ManagementCapabilityDefinition? definition = null;
                if (!reader.IsDBNull(7))
                {
                    if (reader.GetInt32(7) is < 1 or > ManagementCapabilityLimits.MaximumDefinitionBytes)
                    {
                        throw new ManagementSchemaException("The trusted capability descriptor exceeds its bound.");
                    }
                    definition = DecodeSchedulerDefinition(reader.GetFieldValue<byte[]>(8));
                }
                string state = definition is null ? "unregistered" : report.DefinitionDigest is null ? "unknown"
                    : report.DefinitionDigest == Convert.ToHexStringLower(reader.GetFieldValue<byte[]>(9)) ? "matched" : "conflict";
                var item = new ManagementCapabilityParticipation(report.Key, reader.GetGuid(0).ToString("D"), reader.GetString(1),
                    reader.GetString(2), ManagementSql.Timestamp(reader, 3), report.Availability, report.Draining, report.Build)
                {
                    Presence = reader.GetString(4),
                    ObservationState = reader.GetString(5),
                    DefinitionState = state,
                    ReportedDefinitionDigest = report.DefinitionDigest
                };
                int bytes = ManagementSchedulerWire.EncodeResponse(item, selected.WireLimits).Length + 32;
                if (bytes > remaining)
                {
                    if (rows.Count == 0)
                    {
                        return Candidate<IReadOnlyList<ManagementCapabilityParticipation>>.Refused("management.scheduler.response_too_large");
                    }
                    more = true;
                    break;
                }
                remaining -= bytes;
                rows.Add(item);
            }
            return Candidate<IReadOnlyList<ManagementCapabilityParticipation>>.Existing(rows.AsReadOnly(), more);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }
}
