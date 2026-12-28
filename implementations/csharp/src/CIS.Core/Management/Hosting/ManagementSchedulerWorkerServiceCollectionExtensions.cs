using CIS.Heartbeat;
using CIS.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Management.Hosting;

/// <summary>Selects the optional worker within the existing managed registration and Jobs owners.</summary>
public static class ManagementSchedulerWorkerServiceCollectionExtensions
{
    /// <summary>Composes one native alias, passive installed bindings and bounded Heartbeat rescan; it performs no I/O.</summary>
    /// <remarks>Select the actual managed registration, Jobs catalog/runtime and native Scheduler client first.
    /// The existing sequential managed bootstrap reconciles this module while closed before dispatch becomes eligible.</remarks>
    public static IServiceCollection AddCisManagementSchedulerWorker(this IServiceCollection services,
        string clientName, ManagementSchedulerWorkerOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientName);
        ArgumentNullException.ThrowIfNull(options);
        var lifetime = services.SingleOrDefault(item => item.ServiceType == typeof(ManagementRegistrationLifetime))
            ?.ImplementationInstance as ManagementRegistrationLifetime
            ?? throw new InvalidOperationException("Select the existing managed registration before its optional Scheduler worker.");
        if (services.Any(item => item.ServiceType == typeof(ManagementSchedulerWorker)
            || item.ServiceType == typeof(IJobRunSource)))
        {
            throw new InvalidOperationException("Select one complete Scheduler source and worker for this Jobs runtime.");
        }
        services.AddSingleton(root => ManagementSchedulerJobRunSource.CreateUnbound(
            root.GetRequiredKeyedService<IManagementSchedulerWorkerClient>(clientName), options.ApplicationVersion,
            options.SourceRevision, root.GetService<TimeProvider>()));
        services.AddSingleton<IJobRunSource>(root => root.GetRequiredService<ManagementSchedulerJobRunSource>());
        services.AddSingleton(root =>
        {
            using IDisposable construction = lifetime.EnterConstruction();
            var worker = new ManagementSchedulerWorker(
                root.GetRequiredKeyedService<IManagementSchedulerWorkerClient>(clientName),
                root.GetRequiredKeyedService<IManagementSchedulerWorkerObservationClient>(clientName),
                root.GetRequiredService<IJobCatalog>(), root.GetRequiredService<JobRuntime>(),
                root.GetRequiredService<ManagementSchedulerJobRunSource>(), root.GetRequiredService<IManagedWorkAdmission>(),
                root.GetRequiredService<IHeartbeatOwnerFactory>(), options);
            lifetime.BindSchedulerWorker(worker);
            return worker;
        });
        services.AddSingleton<IManagedStateReconciler>(root => root.GetRequiredService<ManagementSchedulerWorker>());
        return services;
    }
}
