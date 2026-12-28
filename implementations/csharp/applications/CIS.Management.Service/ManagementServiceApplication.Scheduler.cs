using CIS.Hosting;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Operations.Hosting;
using CIS.Security;
using CIS.Messaging.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CIS.Management.Service;

public static partial class ManagementServiceApplication
{
    static partial void ConfigureScheduler(CISApplicationBuilder builder, ManagementServiceOptions options)
    {
        builder.Services.AddScoped<ManagementSchedulerTarget>();
        builder.Services.AddScoped<ManagementSchedulerService>();
        builder.Services.TryAddScoped<IManagementSchedulerBackend>(root => root.GetRequiredService<PostgreSqlManagementBackend>());
        if (options.Scheduler is not null)
        {
            builder.Services.AddCisMessageRoute(ManagementSchedulerWorkNotifications.Route());
            builder.Services.AddCisOperation(ManagementSchedulerOperationDefinitions.Trigger());
            builder.Services.AddCisOperation(ManagementSchedulerOperationDefinitions.Task());
            builder.Services.AddCisOperation(ManagementSchedulerOperationDefinitions.Run());
        }
        ConfigureSchedulerCalendar(builder, options);
    }

    static partial void ConfigureSchedulerSecurity(SecurityOptions policy, ManagementServiceOptions options)
    {
        if (options.Scheduler is not null)
        {
            foreach (string capability in SchedulerAuthority.Capabilities)
            {
                if (!policy.Capabilities.Contains(capability))
                {
                    policy.Capabilities.Add(capability);
                }
            }
        }
    }
}
