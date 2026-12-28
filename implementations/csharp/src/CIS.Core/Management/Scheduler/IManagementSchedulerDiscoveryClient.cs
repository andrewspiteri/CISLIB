namespace CIS.Management;

/// <summary>Optional cross-application source discovery under current consumer and publisher authority.</summary>
/// <remarks>Discovery grants no configuration, publication, event submission or execution authority.</remarks>
public interface IManagementSchedulerDiscoveryClient
{
    /// <summary>Lists visible same-environment configured sources, retaining each source's actual application identity.</summary>
    Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerTrigger>>> ListAvailableTriggersAsync(
        string consumerApplicationId, ManagementPageRequest? page = null, ManagementCallOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Lists visible trusted source providers, retaining each publisher's actual application identity.</summary>
    Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerTriggerProviderChoice>>> ListAvailableTriggerProvidersAsync(
        string consumerApplicationId, ManagementPageRequest? page = null, ManagementCallOptions? options = null,
        CancellationToken cancellationToken = default);
}
