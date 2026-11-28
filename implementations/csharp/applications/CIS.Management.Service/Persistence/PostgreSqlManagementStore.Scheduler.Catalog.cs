using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal static string SchedulerDefinitionPosition(ManagementCapabilityKey key)
        => JsonSerializer.Serialize(new[] { key.OwnerApplication, key.Kind, key.ExecutionScope, key.DefinitionId, key.DefinitionVersion });

    internal async Task<ManagementSchedulerCatalogState> ApplySchedulerCatalogAsync(ILocalTransactionContext context,
        ManagementSchedulerOptions selected, CancellationToken cancellationToken)
    {
        ManagementSql.RequireContext(context);
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, cancellationToken);
        }
        return await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            ManagementSchedulerCatalogState state = await LockSchedulerCatalogAsync(connection, transaction, token);
            if (state.ManifestDigest == selected.ManifestDigest && state.QuotaBytes == selected.QuotaBytes)
            {
                return state;
            }
            if (state.Revision == long.MaxValue)
            {
                throw new ManagementBackendException("management.scheduler.revision_exhausted");
            }
            var additions = new List<(ManagementCapabilityDefinition Definition, byte[] Body, byte[] Digest)>();
            long delta = 0;
            foreach (ManagementCapabilityDefinition definition in selected.Definitions)
            {
                byte[] body = ManagementSchedulerWire.EncodeResponse(definition, selected.WireLimits);
                byte[] digest = SHA256.HashData(body);
                await using DbCommand find = ManagementSql.Command(connection, transaction,
                    $"SELECT digest FROM {Table("scheduler_definition")} WHERE key_text=@key", ("key", SchedulerDefinitionPosition(definition.Key)));
                object? existing = await find.ExecuteScalarAsync(token);
                if (existing is byte[] previous)
                {
                    if (!CryptographicOperations.FixedTimeEquals(previous, digest))
                    {
                        throw new ManagementBackendException("management.scheduler.definition_immutable");
                    }
                }
                else
                {
                    additions.Add((definition, body, digest));
                    delta = checked(delta + body.LongLength + 256);
                }
            }
            await using (DbCommand count = ManagementSql.Command(connection, transaction, $"SELECT count(*) FROM {Table("scheduler_definition")}"))
            {
                if ((long)(await count.ExecuteScalarAsync(token))! + additions.Count > ManagementCapabilityLimits.MaximumDefinitions)
                {
                    throw new ManagementBackendException("management.scheduler.capacity_exceeded");
                }
            }
            long previousMetadata;
            await using (DbCommand metadata = ManagementSql.Command(connection, transaction,
                $"SELECT metadata_bytes FROM {Table("scheduler_catalog")} WHERE singleton=true"))
            {
                previousMetadata = (long)(await metadata.ExecuteScalarAsync(token))!;
            }
            long nextMetadata = checked(256 + JsonSerializer.SerializeToUtf8Bytes(selected.WorkloadBindings, Json).LongLength);
            delta = checked(delta + nextMetadata - previousMetadata);
            if (state.UsedBytes > selected.QuotaBytes - delta)
            {
                throw new ManagementBackendException("management.scheduler.capacity_exceeded");
            }
            // Every immutable conflict and complete quota check precedes catalog effects.
            await ExecuteSchedulerAsync(connection, transaction, $"UPDATE {Table("scheduler_definition")} SET available=false", token);
            foreach (var addition in additions)
            {
                ManagementCapabilityKey key = addition.Definition.Key;
                await ExecuteSchedulerAsync(connection, transaction, $"""
                    INSERT INTO {Table("scheduler_definition")}(key_text,owner_application,kind,execution_scope,definition_id,
                        definition_version,body,digest,available,logical_bytes)
                    VALUES(@key,@owner,@kind,@scope,@definition,@version,@body,@digest,true,@bytes)
                    """, token, ("key", SchedulerDefinitionPosition(key)), ("owner", key.OwnerApplication), ("kind", key.Kind),
                    ("scope", key.ExecutionScope), ("definition", key.DefinitionId),
                    ("version", long.Parse(key.DefinitionVersion, CultureInfo.InvariantCulture)),
                    ("body", addition.Body), ("digest", addition.Digest), ("bytes", addition.Body.LongLength + 256));
            }
            foreach (ManagementCapabilityDefinition definition in selected.Definitions)
            {
                await ExecuteSchedulerAsync(connection, transaction,
                    $"UPDATE {Table("scheduler_definition")} SET available=true WHERE key_text=@key", token,
                    ("key", SchedulerDefinitionPosition(definition.Key)));
            }
            await ExecuteSchedulerAsync(connection, transaction,
                $"UPDATE {Table("scheduler_task")} SET revalidation_required=true", token);
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_catalog")} SET revision=revision+1,manifest_digest=@digest,quota_bytes=@quota,
                    metadata_bytes=@metadata,used_bytes=used_bytes+@delta WHERE singleton=true
                """, token, ("digest", selected.ManifestDigest), ("quota", selected.QuotaBytes), ("metadata", nextMetadata), ("delta", delta));
            return state with
            {
                Revision = state.Revision + 1,
                ManifestDigest = selected.ManifestDigest,
                QuotaBytes = selected.QuotaBytes,
                UsedBytes = checked(state.UsedBytes + delta)
            };
        }, cancellationToken);
    }

    internal Task<ManagementStoreResult<ManagementSchedulerCatalogState>> ReadSchedulerCatalogAsync(
        ManagementSchedulerOptions selected, CancellationToken cancellationToken)
        => RunCoreAsync(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            ManagementSchedulerCatalogState state = await ReadSchedulerCatalogRowAsync(connection, transaction, false, sqlToken);
            return state.ManifestDigest is not null && (state.ManifestDigest != selected.ManifestDigest || state.QuotaBytes != selected.QuotaBytes)
                ? Candidate<ManagementSchedulerCatalogState>.Refused("management.scheduler.manifest_unavailable")
                : Candidate<ManagementSchedulerCatalogState>.Existing(state);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);

    internal Task<ManagementStoreResult<ManagementApplication>> ResolveSchedulerApplicationAsync(string application,
        string environment, CancellationToken cancellationToken)
        => RunCoreAsync(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT application_id,application,environment,display_name,description,metadata_revision
                FROM {Table("management_application")} WHERE application=@application AND environment=@environment
                """, ("application", application), ("environment", environment));
            await using DbDataReader reader = await command.ExecuteReaderAsync(sqlToken);
            return await reader.ReadAsync(sqlToken) ? Candidate<ManagementApplication>.Existing(Application(reader))
                : Candidate<ManagementApplication>.Refused("management.not_found");
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);

    internal Task<ManagementStoreResult<IReadOnlyList<ManagementCapabilityDefinition>>> ReadSchedulerDefinitionsAsync(
        string applicationId, ManagementCapabilityQuery? query, string? after, int take, CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Page(take);
        query ??= new();
        ManagementSchedulerWire.EncodeRequest(query);
        return RunCoreAsync<IReadOnlyList<ManagementCapabilityDefinition>>(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, sqlToken);
            var keys = new List<string>();
            bool more = false;
            int remaining = SchedulerPageBudget;
            await using (DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT d.key_text,octet_length(d.body) FROM {Table("scheduler_definition")} d JOIN {Table("management_application")} a
                    ON a.application=d.owner_application
                WHERE a.application_id=@app AND d.available AND (@after IS NULL OR d.key_text>@after)
                    AND (@kind IS NULL OR d.kind=@kind) AND (@scope IS NULL OR d.execution_scope=@scope)
                    AND (@definition IS NULL OR d.definition_id=@definition)
                    AND (@version IS NULL OR d.definition_version=CAST(@version AS bigint))
                ORDER BY d.key_text COLLATE "C" LIMIT @take
                """, ("app", app), ("after", after), ("kind", query.Kind), ("scope", query.ExecutionScope),
                ("definition", query.DefinitionId), ("version", query.DefinitionVersion), ("take", take + 1)))
            await using (DbDataReader reader = await command.ExecuteReaderAsync(sqlToken))
            {
                while (await reader.ReadAsync(sqlToken))
                {
                    if (!AdmitSchedulerPageItem(reader.GetInt32(1) + 2L, keys.Count, take, ref remaining, ref more))
                    {
                        break;
                    }
                    keys.Add(reader.GetString(0));
                }
            }
            var rows = new List<ManagementCapabilityDefinition>();
            foreach (string key in keys)
            {
                await using DbCommand body = ManagementSql.Command(connection, transaction,
                    $"SELECT body FROM {Table("scheduler_definition")} WHERE key_text=@key", ("key", key));
                rows.Add(DecodeSchedulerDefinition((byte[])(await body.ExecuteScalarAsync(sqlToken))!));
            }
            return Candidate<IReadOnlyList<ManagementCapabilityDefinition>>.Existing(rows.AsReadOnly(), more);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }

    internal Task<ManagementStoreResult<ManagementCapabilityDefinition>> ReadSchedulerDefinitionAsync(string applicationId,
        ManagementCapabilityKey key, CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        return RunCoreAsync(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, sqlToken);
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT d.body FROM {Table("scheduler_definition")} d JOIN {Table("management_application")} a
                    ON a.application=d.owner_application WHERE a.application_id=@app AND d.key_text=@key AND d.available
                """, ("app", app), ("key", SchedulerDefinitionPosition(key)));
            return await command.ExecuteScalarAsync(sqlToken) is byte[] body
                ? Candidate<ManagementCapabilityDefinition>.Existing(DecodeSchedulerDefinition(body))
                : Candidate<ManagementCapabilityDefinition>.Refused("management.scheduler.not_found");
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }

    private static ManagementCapabilityDefinition DecodeSchedulerDefinition(byte[] body)
        => ManagementSchedulerWire.DecodeResponse<ManagementCapabilityDefinition>(body)
            ?? throw new ManagementSchemaException("The immutable scheduler definition is unreadable.");

    private async Task<ManagementSchedulerCatalogState> LockSchedulerCatalogAsync(DbConnection connection,
        DbTransaction transaction, CancellationToken token)
    {
        // One order for provisioning, writes, reference installers and cleanup: authority, capacity, Configuration, Scheduler, rows.
        await using (DbCommand native = ManagementSql.Command(connection, transaction,
            $"SELECT recovery_hold FROM {Table("management_authority")} WHERE singleton=true FOR SHARE"))
        {
            if (await native.ExecuteScalarAsync(token) is not false)
            {
                throw new ManagementBackendException("management.authority.unavailable");
            }
        }
        _ = await LockCapacityAsync(connection, transaction, token);
        await using (DbCommand configuration = ManagementSql.Command(connection, transaction,
            $"SELECT catalog_id FROM {Table("configuration_catalog")} WHERE singleton=true FOR UPDATE"))
        {
            if (await configuration.ExecuteScalarAsync(token) is not Guid)
            {
                throw new ManagementSchemaException("The installed Configuration catalog is absent.");
            }
        }
        return await ReadSchedulerCatalogRowAsync(connection, transaction, true, token);
    }

    private async Task<ManagementSchedulerCatalogState> ReadSchedulerCatalogRowAsync(DbConnection connection,
        DbTransaction transaction, bool write, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT catalog_id,revision,manifest_digest,quota_bytes,used_bytes FROM {Table("scheduler_catalog")} WHERE singleton=true
            """ + (write ? " FOR UPDATE" : " FOR SHARE"));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            throw new ManagementSchemaException("The installed Scheduler catalog is absent.");
        }
        return new(reader.GetGuid(0).ToString("D"), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.GetInt64(4));
    }

    private static void RequireSchedulerCatalog(ManagementSchedulerCatalogState state, ManagementSchedulerOptions selected)
    {
        if (!state.Ready || state.ManifestDigest != selected.ManifestDigest || state.QuotaBytes != selected.QuotaBytes)
        {
            throw new ManagementBackendException("management.scheduler.uninitialized");
        }
    }

    private static async Task ExecuteSchedulerAsync(DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken token, params (string Name, object? Value)[] parameters)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, sql, parameters);
        await command.ExecuteNonQueryAsync(token);
    }
}
