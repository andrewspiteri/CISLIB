using System.Data.Common;
using System.Text.Json;
using CIS.Management.Wire;
using CIS.Management.Service.Backends;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal sealed record AvailableSchedulerCandidate(string ApplicationId, string Position, string? TriggerId = null,
        ManagementCapabilityKey? Provider = null, string? Digest = null);

    internal static string AvailableSchedulerTriggerPosition(ManagementSchedulerTrigger trigger)
        => JsonSerializer.Serialize(new[] { trigger.ApplicationId, trigger.TriggerId });

    internal static string AvailableSchedulerProviderPosition(string applicationId, string digest)
        => JsonSerializer.Serialize(new[] { applicationId, digest });

    internal static bool TryAvailableSchedulerPosition(string? position, bool provider, out string? applicationId, out string? item)
    {
        applicationId = null;
        item = null;
        if (position is null)
        {
            return true;
        }
        try
        {
            string[]? parts = JsonSerializer.Deserialize<string[]>(position);
            if (parts is not { Length: 2 } || !ManagementWire.IsUuid(parts[0])
                || (provider ? parts[1] is null || parts[1].Length != 64
                    || parts[1].Any(value => value is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
                    : !ManagementWire.IsUuid(parts[1])))
            {
                return false;
            }
            applicationId = parts[0];
            item = parts[1];
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Candidate scans contain identifiers only. The backend authorizes each publisher/resource
    // before fetching a body, so hidden applications need no application-list grant.
    internal Task<ManagementStoreResult<IReadOnlyList<AvailableSchedulerCandidate>>> ReadAvailableSchedulerCandidatesAsync(
        string environment, string? after, int take, bool provider, CancellationToken cancellationToken)
    {
        Page(take);
        if (!TryAvailableSchedulerPosition(after, provider, out string? afterApplication, out string? afterItem))
        {
            throw new ArgumentException("Retain the exact published Scheduler position.", nameof(after));
        }
        return RunCoreAsync<IReadOnlyList<AvailableSchedulerCandidate>>(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, sqlToken);
            var rows = new List<AvailableSchedulerCandidate>();
            string sql = provider ? $"""
                SELECT a.application_id,d.owner_application,d.kind,d.execution_scope,d.definition_id,d.definition_version,
                    encode(d.digest,'hex'),count(*) OVER (PARTITION BY a.application_id,d.digest)
                FROM {Table("scheduler_definition")} d JOIN {Table("management_application")} a ON a.application=d.owner_application
                WHERE a.environment=@environment AND d.available AND d.kind='triggerProvider'
                    AND (@afterApp IS NULL OR (a.application_id,d.digest)>(CAST(@afterApp AS uuid),decode(@afterItem,'hex')))
                ORDER BY a.application_id,d.digest LIMIT @take
                """ : $"""
                SELECT t.application_id,t.trigger_id FROM {Table("scheduler_trigger")} t
                    JOIN {Table("management_application")} a ON a.application_id=t.application_id
                WHERE a.environment=@environment
                    AND (@afterApp IS NULL OR (t.application_id,t.trigger_id)>(CAST(@afterApp AS uuid),CAST(@afterItem AS uuid)))
                ORDER BY t.application_id,t.trigger_id LIMIT @take
                """;
            await using DbCommand command = ManagementSql.Command(connection, transaction, sql,
                ("environment", environment), ("afterApp", afterApplication), ("afterItem", afterItem), ("take", take + 1));
            await using DbDataReader reader = await command.ExecuteReaderAsync(sqlToken);
            bool more = false;
            while (await reader.ReadAsync(sqlToken))
            {
                if (rows.Count == take)
                {
                    more = true;
                    break;
                }
                string app = reader.GetGuid(0).ToString("D");
                if (provider)
                {
                    if (reader.GetInt64(7) != 1)
                    {
                        throw new ManagementBackendException("management.scheduler.definition_integrity");
                    }
                    string digest = reader.GetString(6);
                    var key = new ManagementCapabilityKey(reader.GetString(1), reader.GetString(2), reader.GetString(3),
                        reader.GetString(4), reader.GetInt64(5).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    rows.Add(new(app, AvailableSchedulerProviderPosition(app, digest), Provider: key, Digest: digest));
                }
                else
                {
                    string trigger = reader.GetGuid(1).ToString("D");
                    rows.Add(new(app, JsonSerializer.Serialize(new[] { app, trigger }), TriggerId: trigger));
                }
            }
            return Candidate<IReadOnlyList<AvailableSchedulerCandidate>>.Existing(rows.AsReadOnly(), more);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }
}
