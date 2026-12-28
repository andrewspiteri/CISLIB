using CIS.Management.Service.Persistence;

namespace CIS.Management.Service.Backends;

/// <summary>Optional authoritative calendar preview; existing backends acquire no required members.</summary>
public interface IManagementSchedulerCalendarBackend
{
    Task<ManagementStoreResult<ManagementSchedulerTaskPreview>> PreviewSchedulerCalendarAsync(string applicationId,
        ManagementSchedulerCalendarPreviewCommand command, CancellationToken token = default);
}
