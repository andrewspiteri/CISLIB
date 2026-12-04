using CIS.Heartbeat;
using CIS.Management.Service.Persistence;
using CIS.Messaging.PostgreSql;
using CIS.Operations.PostgreSql;
using CIS.Startup;
using CIS.Persistence.PostgreSql;
using CIS.Management.Service.Backends;

namespace CIS.Management.Service;

internal sealed class ManagementDatabase(IServiceScopeFactory scopes, ManagementServiceOptions options,
    PostgreSqlManagementAuthority authority, IHeartbeatOwnerFactory heartbeat, TimeProvider? timeProvider = null)
    : IStartable, IHeartbeatSubscriber, IAsyncDisposable
{
    private IHeartbeatOwner? owner;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private long lastCleanup;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using (AsyncServiceScope scope = scopes.CreateAsyncScope())
        {
            PostgreSqlMigrationResult schema = await scope.ServiceProvider.GetRequiredService<PostgreSqlMigrationPlan>()
                .ValidateAsync(scope.ServiceProvider.GetRequiredService<Npgsql.NpgsqlDataSource>(), cancellationToken);
            if (!schema.Succeeded)
            {
                throw new ManagementSchemaException($"Management persistence is not ready ({schema.Step}): {schema.Detail}");
            }
            IManagementBackend backend = scope.ServiceProvider.GetRequiredService<IManagementBackend>();
            backend.Capabilities.Validate(options.Backend.Mode);
            _ = await backend.ProbeAsync(cancellationToken);
        }
        lastCleanup = clock.GetTimestamp();
        IHeartbeatOwner candidate = heartbeat.CreateOwner();
        try
        {
            candidate.Service.Register(this, new()
            {
                Name = "management-authority-and-retention",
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

    public async Task<bool> OnElapsedAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IManagementBackend backend = scope.ServiceProvider.GetRequiredService<IManagementBackend>();
        _ = await backend.ProbeAsync(cancellationToken);
        if (options.Configuration?.Manifest.RuleEngine is { Count: > 0 })
        {
            _ = await scope.ServiceProvider.GetRequiredService<PostgreSqlManagementStore>()
                .ProjectRuleEngineCountersAsync(Math.Min(16, options.Persistence.CleanupBatchSize), cancellationToken);
        }
        if (clock.GetElapsedTime(lastCleanup) >= TimeSpan.FromMinutes(1))
        {
            lastCleanup = clock.GetTimestamp();
            return (await backend.CleanupAsync(options.Persistence.CleanupBatchSize, cancellationToken)).IsKnownCommitted;
        }
        return true;
    }

    // Heartbeat owns the bounded error observation; no repeated module-level error stream is added.
    public Task OnErrorAsync(Exception exception)
    {
        authority.MarkUnavailable();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        authority.StopObserving();
        if (owner is not null)
        {
            await owner.DisposeAsync();
        }
    }

    internal static PostgreSqlMigrationPlan CreatePlan(ManagementServiceOptions options, PostgreSqlMigrationOptions? limits = null)
    {
        PostgreSqlMigrationModule operations = PostgreSqlOperationSchema.GetMigrationModule(options.OperationsSchema);
        PostgreSqlMigrationModule messaging = PostgreSqlMessagingSchema.GetMigrationModule(options.MessagingSchema);
        PostgreSqlMigrationModule management = ManagementSchema.GetMigrationModule(options.Persistence.Schema, options.Backend,
            operations.Name, messaging.Name);
        return new(ManagementServiceApplication.BuildRevision, [management, operations, messaging], limits);
    }
}
