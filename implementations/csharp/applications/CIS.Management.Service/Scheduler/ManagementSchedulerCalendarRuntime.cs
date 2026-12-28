using CIS.Heartbeat;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Security;
using CIS.Security;
using CIS.Security.Hosting;

namespace CIS.Management.Service.Scheduler;

/// <summary>One selected, joined Heartbeat owner; authoritative SQL alone decides whether work is due.</summary>
internal sealed class ManagementSchedulerCalendarRuntime(IServiceProvider root, ManagementServiceOptions options,
    ManagementSecurityOptions security, IHeartbeatOwnerFactory heartbeat) : IHeartbeatSubscriber, IAsyncDisposable
{
    private IHeartbeatOwner? owner;
    private string? after;

    internal async Task StartAsync(CancellationToken token)
    {
        if (options.Scheduler is not { } selected || !selected.Definitions.Any(definition => ManagementSchedulerCalendarProvider.IsCalendar(definition.Key)))
        {
            return;
        }
        if (selected.CalendarAuthentication is null)
        {
            throw new InvalidOperationException("The selected calendar producer requires a genuine native host authentication supplier.");
        }
        await using (SecurityHostContextScope scope = await OpenScopeAsync(selected, token))
        {
            RequireProducer(scope);
        }
        IHeartbeatOwner candidate = heartbeat.CreateOwner();
        try
        {
            candidate.Service.Register(this, new()
            {
                Name = "management-calendar-production",
                Interval = TimeSpan.FromSeconds(5),
                InitialDelay = TimeSpan.FromSeconds(5)
            });
            owner = candidate;
        }
        catch (Exception original)
        {
            try
            {
                await candidate.DisposeAsync();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException(original, cleanup);
            }
            throw;
        }
    }

    public async Task<bool> OnElapsedAsync(CancellationToken token)
    {
        ManagementSchedulerOptions selected = options.Scheduler!;
        await using SecurityHostContextScope scope = await OpenScopeAsync(selected, token);
        RequireProducer(scope);
        PostgreSqlManagementStore store = scope.Services.GetRequiredService<PostgreSqlManagementStore>();
        ManagementStoreResult<IReadOnlyList<SchedulerCalendarSource>> sources = await store.ReadSchedulerCalendarSourcesAsync(
            EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, after, token);
        if (!sources.IsKnownCommitted || sources.Value is null)
        {
            return false;
        }
        ManagementSchedulerService service = scope.Services.GetRequiredService<ManagementSchedulerService>();
        bool complete = true;
        foreach (SchedulerCalendarSource source in sources.Value)
        {
            token.ThrowIfCancellationRequested();
            ManagementSchedulerResponse result = await service.ProduceCalendarAsync(source, token);
            complete &= result.Status == 200 || result.Code == "management.scheduler.fixed_delay_task_unavailable";
            after = source.TriggerId;
        }
        if (sources.Value.Count < 100)
        {
            after = null;
        }
        return complete;
    }

    public Task OnErrorAsync(Exception error) => Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (owner is { } existing)
        {
            owner = null;
            await existing.DisposeAsync();
        }
    }

    private async ValueTask<SecurityHostContextScope> OpenScopeAsync(ManagementSchedulerOptions selected, CancellationToken token)
    {
        Microsoft.AspNetCore.Authentication.AuthenticateResult authentication = await selected.CalendarAuthentication!(root, token);
        return await SecurityHostContextScope.CreateAsync(root, security.Profile, authentication, token);
    }

    private static void RequireProducer(SecurityHostContextScope scope)
    {
        if (scope.Caller is not { ActorKind: SecurityActorKind.Application } caller
            || caller.Application != EnvironmentOptions.ApplicationName || caller.Environment != EnvironmentOptions.EnvironmentName)
        {
            throw new InvalidOperationException("Calendar production requires a currently authenticated Management workload identity.");
        }
    }
}
