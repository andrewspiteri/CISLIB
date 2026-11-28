using CIS.Hosting;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CIS.Management.Service;

public static partial class ManagementServiceApplication
{
    private static void ConfigureSchedulerCalendar(CISApplicationBuilder builder, ManagementServiceOptions options)
    {
        builder.Services.TryAddScoped<IManagementSchedulerCalendarBackend>(provider => provider.GetRequiredService<PostgreSqlManagementBackend>());
        builder.Services.AddSingleton<ManagementSchedulerCalendarRuntime>();
    }
}
