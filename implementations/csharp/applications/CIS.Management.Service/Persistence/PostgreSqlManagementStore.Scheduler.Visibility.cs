using System.Data.Common;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    // Read only finite identities before the native object grant. Hidden bodies must not
    // consume the visible page's byte budget or cause decoding/size failures on that page.
    internal Task<ManagementStoreResult<IReadOnlyList<string>>> ReadSchedulerObjectCandidatesAsync(string applicationId,
        string? after, int take, bool trigger, CancellationToken cancellationToken)
    {
        Guid app = ManagementSql.Uuid(applicationId, nameof(applicationId));
        Guid position = after is null ? Guid.Empty : ManagementSql.Uuid(after, nameof(after));
        Page(take);
        string table = Table(trigger ? "scheduler_trigger" : "scheduler_task");
        string column = trigger ? "trigger_id" : "task_id";
        return RunCoreAsync<IReadOnlyList<string>>(async (context, _, token) => await context.UseAdoNetAsync(async (connection, transaction, next) =>
        {
            await RequireSchedulerSelectedAsync(connection, transaction, next);
            var ids = new List<string>();
            await using DbCommand command = ManagementSql.Command(connection, transaction,
                $"SELECT {column} FROM {table} WHERE application_id=@app AND {column}>@after ORDER BY {column} LIMIT @take",
                ("app", app), ("after", position), ("take", take + 1));
            await using DbDataReader reader = await command.ExecuteReaderAsync(next);
            while (await reader.ReadAsync(next))
            {
                ids.Add(reader.GetGuid(0).ToString("D"));
            }
            bool more = ids.Count > take;
            return Candidate<IReadOnlyList<string>>.Existing(Array.AsReadOnly(ids.Take(take).ToArray()), more);
        }, token), cancellationToken, requireReady: true, requireCleanRead: true);
    }
}
