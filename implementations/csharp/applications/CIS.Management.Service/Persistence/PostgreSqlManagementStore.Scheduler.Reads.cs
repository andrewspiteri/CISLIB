using System.Data.Common;
using System.Globalization;
using CIS.Management.Service.Backends;
using CIS.Management.Wire;
using CIS.Management.Service.Scheduler;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    // Includes the page object, one maximum opaque cursor and finite native provenance/response framing.
    private const int SchedulerPageBudget = ManagementSchedulerLimits.MaximumHttpBytes - 4096;

    private static bool AdmitSchedulerPageItem(long bytes, int count, int take, ref int remaining, ref bool more)
    {
        if (bytes <= 0)
        {
            throw new ManagementSchemaException("A retained scheduler row has invalid encoded size.");
        }
        if (count >= take || bytes > remaining)
        {
            if (count == 0)
            {
                throw new ManagementBackendException("management.scheduler.response_too_large");
            }
            more = true;
            return false;
        }
        remaining -= checked((int)bytes);
        return true;
    }
    internal Task<ManagementStoreResult<ManagementSchedulerTrigger>> ReadSchedulerTriggerAsync(string applicationId,
        string triggerId, CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid id = ManagementSql.Uuid(triggerId, nameof(triggerId));
        return RunCoreAsync(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, sqlToken);
            ManagementSchedulerTrigger? trigger = await ReadSchedulerTriggerRowAsync(connection, transaction, app, id, false, sqlToken);
            return trigger is null ? Candidate<ManagementSchedulerTrigger>.Refused("management.scheduler.not_found")
                : Candidate<ManagementSchedulerTrigger>.Existing(trigger);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }

    internal Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>>> ReadSchedulerTriggersAsync(string applicationId,
        string? after, int take, CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid cursor = after is null ? Guid.Empty : ManagementSql.Uuid(after, nameof(after));
        Page(take);
        return RunCoreAsync<IReadOnlyList<ManagementSchedulerTrigger>>(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, sqlToken);
            var ids = new List<Guid>();
            bool more = false;
            int remaining = SchedulerPageBudget;
            await using (DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT t.trigger_id,octet_length(v.body) FROM {Table("scheduler_trigger")} t JOIN {Table("scheduler_trigger_revision")} v
                    USING(application_id,trigger_id,revision)
                WHERE t.application_id=@app AND t.trigger_id>@after ORDER BY t.trigger_id LIMIT @take FOR SHARE OF t
                """, ("app", app), ("after", cursor), ("take", take + 1)))
            await using (DbDataReader reader = await command.ExecuteReaderAsync(sqlToken))
            {
                while (await reader.ReadAsync(sqlToken))
                {
                    // Logical lifecycle observations may lengthen the retained ETag and add a
                    // bounded waiting reason without rewriting the immutable configuration body.
                    if (!AdmitSchedulerPageItem(reader.GetInt32(1) + 128L, ids.Count, take, ref remaining, ref more))
                    {
                        break;
                    }
                    ids.Add(reader.GetGuid(0));
                }
            }
            var rows = new List<ManagementSchedulerTrigger>();
            foreach (Guid id in ids)
            {
                rows.Add(await ReadSchedulerTriggerRowAsync(connection, transaction, app, id, false, sqlToken)
                    ?? throw new ManagementSchemaException("An admitted scheduler trigger disappeared."));
            }
            return Candidate<IReadOnlyList<ManagementSchedulerTrigger>>.Existing(rows.AsReadOnly(), more);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }

    internal Task<ManagementStoreResult<ManagementSchedulerTask>> ReadSchedulerTaskAsync(string applicationId,
        string taskId, CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid id = ManagementSql.Uuid(taskId, nameof(taskId));
        return RunCoreAsync(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, sqlToken);
            SchedulerTaskRow? row = await ReadSchedulerTaskRowAsync(connection, transaction, app, id, false, sqlToken);
            return row is null ? Candidate<ManagementSchedulerTask>.Refused("management.scheduler.not_found")
                : Candidate<ManagementSchedulerTask>.Existing(row.Value);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }

    internal Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>>> ReadSchedulerTasksAsync(string applicationId,
        string? after, int take, CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid cursor = after is null ? Guid.Empty : ManagementSql.Uuid(after, nameof(after));
        Page(take);
        return RunCoreAsync<IReadOnlyList<ManagementSchedulerTask>>(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, sqlToken) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, sqlToken);
            var ids = new List<Guid>();
            bool more = false;
            int remaining = SchedulerPageBudget;
            await using (DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT t.task_id,octet_length(d.body),COALESCE(octet_length(a.body),0)
                FROM {Table("scheduler_task")} t JOIN {Table("scheduler_task_revision")} d
                    ON d.application_id=t.application_id AND d.task_id=t.task_id AND d.revision=t.desired_revision
                LEFT JOIN {Table("scheduler_task_revision")} a
                    ON a.application_id=t.application_id AND a.task_id=t.task_id AND a.revision=t.active_revision
                WHERE t.application_id=@app AND t.task_id>@after ORDER BY t.task_id LIMIT @take FOR SHARE OF t
                """, ("app", app), ("after", cursor), ("take", take + 1)))
            await using (DbDataReader reader = await command.ExecuteReaderAsync(sqlToken))
            {
                while (await reader.ReadAsync(sqlToken))
                {
                    if (!AdmitSchedulerPageItem(reader.GetInt32(1) + (long)reader.GetInt32(2) + 1024, ids.Count, take, ref remaining, ref more))
                    {
                        break;
                    }
                    ids.Add(reader.GetGuid(0));
                }
            }
            var rows = new List<ManagementSchedulerTask>();
            foreach (Guid id in ids)
            {
                rows.Add((await ReadSchedulerTaskRowAsync(connection, transaction, app, id, false, sqlToken))?.Value
                    ?? throw new ManagementSchemaException("An admitted scheduler task disappeared."));
            }
            return Candidate<IReadOnlyList<ManagementSchedulerTask>>.Existing(rows.AsReadOnly(), more);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }

    private async Task RequireSchedulerSelectedAsync(DbConnection connection, DbTransaction transaction, CancellationToken token)
    {
        if (!(await ReadSchedulerCatalogRowAsync(connection, transaction, false, token)).Ready)
        {
            throw new ManagementBackendException("management.scheduler.uninitialized");
        }
    }

    private async Task<ManagementSchedulerTrigger?> ReadSchedulerTriggerRowAsync(DbConnection connection, DbTransaction transaction,
        Guid app, Guid id, bool write, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT t.change_revision,t.state,v.body FROM {Table("scheduler_trigger")} t JOIN {Table("scheduler_trigger_revision")} v
                USING(application_id,trigger_id,revision) WHERE t.application_id=@app AND t.trigger_id=@id
            """ + (write ? " FOR UPDATE OF t" : ""), ("app", app), ("id", id));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }
        ManagementSchedulerTrigger value = DecodeSchedulerTrigger(reader.GetFieldValue<byte[]>(2));
        string state = reader.GetString(1);
        long change = reader.GetInt64(0);
        await reader.DisposeAsync();
        SchedulerCalendarCursor? calendar = ManagementSchedulerCalendarProvider.IsCalendar(value.Definition.Provider)
            ? await ReadSchedulerCalendarCursorAsync(connection, transaction, app.ToString("D"), id.ToString("D"), token, write: false) : null;
        return value with
        {
            ETag = SchedulerETag("trigger", change),
            State = state,
            Calendar = calendar?.Calendar,
            WaitingReason = state == "pending" ? value.WaitingReason ?? "owner_adoption_pending" : calendar?.PauseReason
        };
    }

    private static ManagementSchedulerTrigger DecodeSchedulerTrigger(byte[] body)
        => ManagementSchedulerWire.DecodeResponse<ManagementSchedulerTrigger>(body)
            ?? throw new ManagementSchemaException("The captured scheduler trigger is unreadable.");

    private string SchedulerTaskSelect => $"""
        SELECT t.application_id,t.task_id,t.desired_revision,t.active_revision,t.change_revision,t.state,t.revalidation_required,
            d.body,a.body,d.identity_body,d.trigger_revision
        FROM {Table("scheduler_task")} t JOIN {Table("scheduler_task_revision")} d
            ON d.application_id=t.application_id AND d.task_id=t.task_id AND d.revision=t.desired_revision
        LEFT JOIN {Table("scheduler_task_revision")} a
            ON a.application_id=t.application_id AND a.task_id=t.task_id AND a.revision=t.active_revision
        """ + " ";

    private async Task<SchedulerTaskRow?> ReadSchedulerTaskRowAsync(DbConnection connection, DbTransaction transaction,
        Guid app, Guid id, bool write, CancellationToken token)
    {
        // Admit both immutable bodies before asking the provider to materialize either of them.
        await using (DbCommand sizes = ManagementSql.Command(connection, transaction, $"""
            SELECT octet_length(d.body),COALESCE(octet_length(a.body),0)
            FROM {Table("scheduler_task")} t JOIN {Table("scheduler_task_revision")} d
                ON d.application_id=t.application_id AND d.task_id=t.task_id AND d.revision=t.desired_revision
            LEFT JOIN {Table("scheduler_task_revision")} a
                ON a.application_id=t.application_id AND a.task_id=t.task_id AND a.revision=t.active_revision
            WHERE t.application_id=@app AND t.task_id=@id
            """ + (write ? " FOR UPDATE OF t" : " FOR SHARE OF t"), ("app", app), ("id", id)))
        await using (DbDataReader sizesReader = await sizes.ExecuteReaderAsync(token))
        {
            if (!await sizesReader.ReadAsync(token))
            {
                return null;
            }
            if (sizesReader.GetInt32(0) + (long)sizesReader.GetInt32(1) + 1024 > SchedulerPageBudget)
            {
                throw new ManagementBackendException("management.scheduler.response_too_large");
            }
        }
        await using DbCommand command = ManagementSql.Command(connection, transaction, SchedulerTaskSelect +
            "WHERE t.application_id=@app AND t.task_id=@id" + (write ? " FOR UPDATE OF t" : ""), ("app", app), ("id", id));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? ReadSchedulerTask(reader) : null;
    }

    private static SchedulerTaskRow ReadSchedulerTask(DbDataReader reader)
    {
        ManagementSchedulerTaskSnapshot desired = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerTaskSnapshot>(reader.GetFieldValue<byte[]>(7))
            ?? throw new ManagementSchemaException("The immutable desired task revision is unreadable.");
        ManagementSchedulerTaskSnapshot? active = reader.IsDBNull(8) ? null
            : ManagementSchedulerWire.DecodeResponse<ManagementSchedulerTaskSnapshot>(reader.GetFieldValue<byte[]>(8))
                ?? throw new ManagementSchemaException("The immutable active task revision is unreadable.");
        bool revalidation = reader.GetBoolean(6);
        string state = reader.GetString(5);
        var value = new ManagementSchedulerTask(reader.GetGuid(0).ToString("D"), reader.GetGuid(1).ToString("D"),
            reader.GetInt64(2).ToString(CultureInfo.InvariantCulture), reader.IsDBNull(3) ? null : reader.GetInt64(3).ToString(CultureInfo.InvariantCulture),
            SchedulerETag("task", reader.GetInt64(4)), desired.Definition,
            revalidation && state == "active" ? "pending" : state, desired.ConfiguredBy, desired.ChangedAtUtc,
            revalidation && state is not ("disabled" or "retired") ? "revalidation_required" : null)
        {
            ActiveSnapshot = active
        };
        return new(value, reader.GetInt64(4), state, revalidation, reader.IsDBNull(9) ? null : reader.GetFieldValue<byte[]>(9),
            reader.IsDBNull(10) ? null : reader.GetInt64(10));
    }

    private static string SchedulerETag(string kind, long revision) => $"\"scheduler.{kind}.{revision.ToString(CultureInfo.InvariantCulture)}\"";

    private static long SchedulerETagRevision(string etag, string kind)
        => long.Parse(etag[($"\"scheduler.{kind}.").Length..^1], CultureInfo.InvariantCulture);

    private sealed record SchedulerTaskRow(ManagementSchedulerTask Value, long ChangeRevision, string State,
        bool RevalidationRequired, byte[]? IdentityBody, long? TriggerRevision);
}
