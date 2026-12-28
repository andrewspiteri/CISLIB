using CIS.Management.Service.Persistence;

namespace CIS.Management.Service.Backends;

internal sealed partial class PostgreSqlManagementBackend
{
    public async Task<ManagementStoreResult<IReadOnlyList<ManagementCapabilityParticipation>>> ReadSchedulerParticipationAsync(string applicationId,
        ManagementCapabilityQuery? query, string? after, int take, CancellationToken token = default)
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return Refused<IReadOnlyList<ManagementCapabilityParticipation>>("management.scheduler.unselected");
        }
        ManagementStoreResult<ManagementApplication> application = await store.ReadApplicationAsync(applicationId, token);
        if (!application.IsKnownCommitted || application.Value is null)
        {
            return new(default, application.Code ?? "management.scheduler.unavailable", application.AttemptCompletion, false);
        }
        if (!await scheduler.ParticipationAllowed(applicationId, token))
        {
            return Refused<IReadOnlyList<ManagementCapabilityParticipation>>("management.scheduler.not_found");
        }
        ManagementStoreResult<IReadOnlyList<ManagementCapabilityParticipation>> result = await store.ReadSchedulerParticipationAsync(applicationId, query, after,
            take, options.Scheduler!, token);
        return await scheduler.ParticipationAllowed(applicationId, token) ? result
            : Refused<IReadOnlyList<ManagementCapabilityParticipation>>("management.scheduler.not_found");
    }
}
