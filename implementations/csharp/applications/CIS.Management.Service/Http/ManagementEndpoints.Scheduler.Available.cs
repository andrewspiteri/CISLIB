using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Wire;

namespace CIS.Management.Service.Http;

internal static partial class ManagementEndpoints
{
    private static Task<IResult> AvailableSchedulerTriggers(HttpContext context, string consumerAppId,
        IManagementSchedulerBackend backend, IManagementBackend applications, ManagementCursor cursors)
        => AvailableSchedulerPage(context, consumerAppId, backend, applications, cursors, false);

    private static Task<IResult> AvailableSchedulerTriggerProviders(HttpContext context, string consumerAppId,
        IManagementSchedulerBackend backend, IManagementBackend applications, ManagementCursor cursors)
        => AvailableSchedulerPage(context, consumerAppId, backend, applications, cursors, true);

    private static async Task<IResult> AvailableSchedulerPage(HttpContext context, string consumerAppId,
        IManagementSchedulerBackend backend, IManagementBackend applications, ManagementCursor cursors, bool provider)
    {
        if (!ManagementWire.IsUuid(consumerAppId) || !SchedulerAdminPage(context, [], out int take, out string? raw, out _))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        // Resolve native environment without requiring application-list visibility. The selected
        // Scheduler backend separately checks the consumer and every disclosed source/provider.
        ManagementStoreResult<ManagementApplication> consumer = await applications.ReadApplicationAsync(consumerAppId, context.RequestAborted);
        if (!consumer.IsKnownCommitted || consumer.Value is null)
        {
            return SchedulerAdminResult(context, backend, consumer);
        }
        string actor = SchedulerHistoryScope(context, consumerAppId + ":" + consumer.Value.Environment);
        string endpoint = provider ? "scheduler.available-providers" : "scheduler.available-triggers";
        if (!cursors.TryDecodeAvailableScheduler(raw, endpoint, actor, take, provider, out string? after))
        {
            return SchedulerHistoryProblem(context, backend);
        }
        if (provider)
        {
            ManagementStoreResult<IReadOnlyList<ManagementSchedulerTriggerProviderChoice>> result =
                await backend.ReadAvailableSchedulerTriggerProvidersAsync(consumerAppId, after, take, context.RequestAborted);
            return AvailableSchedulerPageResult(context, backend, cursors, endpoint, actor, take, result, item =>
                PostgreSqlManagementStore.AvailableSchedulerProviderPosition(item.ApplicationId,
                    PostgreSqlManagementBackend.AvailableSchedulerProviderDigest(item.Definition, backend.SchedulerWireLimits)), true);
        }
        ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>> triggers =
            await backend.ReadAvailableSchedulerTriggersAsync(consumerAppId, after, take, context.RequestAborted);
        return AvailableSchedulerPageResult(context, backend, cursors, endpoint, actor, take, triggers,
            PostgreSqlManagementStore.AvailableSchedulerTriggerPosition, false);
    }

    private static IResult AvailableSchedulerPageResult<T>(HttpContext context, IManagementSchedulerBackend backend,
        ManagementCursor cursors, string endpoint, string actor, int take, ManagementStoreResult<IReadOnlyList<T>> result,
        Func<T, string> position, bool provider) where T : class
    {
        if (!result.IsKnownCommitted || result.Value is not { } rows)
        {
            return SchedulerAdminResult(context, backend, result);
        }
        string? next = result.HasMore && rows.Count != 0
            ? cursors.EncodeAvailableScheduler(endpoint, actor, take, position(rows[^1]), provider) : null;
        return ManagementSchedulerHttp.Json(new ManagementPage<T>(rows, next), backend.SchedulerWireLimits);
    }
}
