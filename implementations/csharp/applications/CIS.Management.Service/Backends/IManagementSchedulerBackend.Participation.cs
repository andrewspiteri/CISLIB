using CIS.Management.Service.Persistence;

namespace CIS.Management.Service.Backends;

public partial interface IManagementSchedulerBackend
{
    /// <summary>Reads independent exact reported version observations; older companions claim no support.</summary>
    Task<ManagementStoreResult<IReadOnlyList<ManagementCapabilityParticipation>>> ReadSchedulerParticipationAsync(string applicationId,
        ManagementCapabilityQuery? query, string? after, int take, CancellationToken token = default)
        => Task.FromResult(new ManagementStoreResult<IReadOnlyList<ManagementCapabilityParticipation>>(null, "management.scheduler.unsupported", null, false));
}
