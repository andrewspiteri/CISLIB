namespace CIS.Management.Service.Scheduler;

internal sealed partial class ManagementSchedulerService
{
    internal async ValueTask<bool> ParticipationAllowed(string applicationId, CancellationToken token)
        => (await authorizer.AuthorizeAsync(new[] { SchedulerAuthority.DefinitionsRead, "management.applications.read" },
            new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, "management.application", applicationId), token)).IsAllowed;
}
