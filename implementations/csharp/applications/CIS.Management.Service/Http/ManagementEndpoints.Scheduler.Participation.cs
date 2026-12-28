using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Http;

internal static partial class ManagementEndpoints
{
    private static readonly ManagementFeature[] SchedulerParticipationFeatures =
    [new("getApplicationCapabilityParticipation", 1, "GET", "/applications/{applicationId}/capability-participation",
        [SchedulerAuthority.DefinitionsRead, "management.applications.read"])];

    private static void MapSchedulerParticipation(RouteGroupBuilder group, ManagementServiceOptions options)
    {
        if (options.Scheduler is not null)
        {
            group.MapGet("/applications/{applicationId}/capability-participation", SchedulerParticipation);
        }
    }

    private static async Task<IResult> SchedulerParticipation(HttpContext context, string applicationId,
        IManagementSchedulerBackend backend, ManagementCursor cursors)
    {
        if (!ManagementWire.IsUuid(applicationId) || !SchedulerAdminPage(context,
            ["kind", "executionScope", "definitionId", "definitionVersion"], out int take, out string? raw, out Dictionary<string, string> values))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        var query = new ManagementCapabilityQuery(values.GetValueOrDefault("kind"), values.GetValueOrDefault("executionScope"),
            values.GetValueOrDefault("definitionId"), values.GetValueOrDefault("definitionVersion"));
        try
        {
            _ = ManagementSchedulerWire.EncodeRequest(query);
        }
        catch (ArgumentException)
        {
            return SchedulerHistoryProblem(context, backend);
        }
        const string endpoint = "scheduler.participation";
        string actor = SchedulerHistoryScope(context, applicationId + ":" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(query))));
        if (!cursors.TryDecodeSchedulerParticipation(raw, endpoint, actor, take, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        ManagementStoreResult<IReadOnlyList<ManagementCapabilityParticipation>> result = await backend.ReadSchedulerParticipationAsync(applicationId, query, after, take, context.RequestAborted);
        if (!result.IsKnownCommitted || result.Value is not { } rows)
        {
            return SchedulerAdminResult(context, backend, result);
        }
        string? next = result.HasMore && rows.Count != 0 ? cursors.EncodeSchedulerParticipation(endpoint, actor, take,
            PostgreSqlManagementStore.SchedulerParticipationPosition(rows[^1])) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<ManagementCapabilityParticipation>(rows, next), backend.SchedulerWireLimits);
    }
}
