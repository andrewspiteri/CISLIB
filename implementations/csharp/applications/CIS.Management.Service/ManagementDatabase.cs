using System.Data.Common;
using CIS.Heartbeat;
using CIS.Management.Service.Metadata;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;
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
    private long lastExpiryCleanup;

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
        lastExpiryCleanup = lastCleanup;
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
        if (options.EnforceMessagingExpiry && clock.GetElapsedTime(lastExpiryCleanup) >= ManagementDeliveryOptions.ExpiryMaintenance.Cadence)
        {
            lastExpiryCleanup = clock.GetTimestamp();
            if (!await MaintainMessagingExpiryAsync(scope.ServiceProvider, cancellationToken))
            {
                return false;
            }
        }
        if (clock.GetElapsedTime(lastCleanup) >= TimeSpan.FromMinutes(1))
        {
            lastCleanup = clock.GetTimestamp();
            return (await backend.CleanupAsync(options.Persistence.CleanupBatchSize, cancellationToken)).IsKnownCommitted;
        }
        return true;
    }

    private async Task<bool> MaintainMessagingExpiryAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        MessageDeliveryExpiryMaintenance maintenance = ManagementDeliveryOptions.ExpiryMaintenance;
        using var limit = new CancellationTokenSource(maintenance.Timeout, clock);
        using var selected = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        LocalApplicationIdentity identity = services.GetRequiredService<LocalApplicationIdentity>();
        var request = new MessageMaintenanceRequest(identity.Application, identity.Environment, new(), maintenance.MaximumRecords)
        {
            StoreAlias = ManagementDeliveryOptions.StoreAlias
        };
        await using ILocalTransaction owner = await services.GetRequiredService<ILocalTransactionFactory>()
            .BeginAsync(ManagementSql.DatabaseAlias, selected.Token);
        _ = await authority.ReadAsync(owner.Context, true, selected.Token);
        _ = await services.GetRequiredService<IMessagingStore>().MaintainAsync(owner.Context, request, selected.Token);
        TransactionCompletion completion = await owner.CommitAsync(selected.Token);
        return completion.Outcome == TransactionOutcome.Committed && completion.CleanupErrors.Count == 0;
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
        PostgreSqlMigrationModule messaging = SelectMessagingContract(options);
        PostgreSqlMigrationModule management = ManagementSchema.GetMigrationModule(options.Persistence.Schema, options.Backend,
            operations.Name, messaging.Name);
        return new(ManagementServiceApplication.BuildRevision, [management, operations, messaging], limits);
    }

    private static PostgreSqlMigrationModule SelectMessagingContract(ManagementServiceOptions options)
    {
        PostgreSqlMigrationModule module = PostgreSqlMessagingSchema.GetMigrationModule(options.MessagingSchema,
            requireFeature: options.EnforceMessagingExpiry);
        return module with
        {
            Recognize = async (context, token) =>
            {
                string? baseline = await module.Recognize(context, token);
                if (baseline is not null && !options.EnforceMessagingExpiry)
                {
                    await RequireOrdinaryMessagingLayoutAsync(context, token);
                }
                return baseline;
            },
            Installation = module.Installation with
            {
                Verify = async (context, token) =>
                {
                    if (module.Installation.Verify is { } verify)
                    {
                        await verify(context, token);
                    }
                    if (!options.EnforceMessagingExpiry)
                    {
                        await RequireOrdinaryMessagingLayoutAsync(context, token);
                    }
                }
            },
            VerifyRuntime = async (context, token) =>
            {
                if (module.VerifyRuntime is { } verify)
                {
                    await verify(context, token);
                }
                await VerifyMessagingOwnerAsync(context, options.EnforceMessagingExpiry, token);
            }
        };
    }

    private static async Task RequireOrdinaryMessagingLayoutAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        await using DbCommand marker = context.Command($"SELECT version FROM {ManagementSql.Table(context.Schema, "schema_version")} WHERE singleton");
        if (await marker.ExecuteScalarAsync(cancellationToken) is not PostgreSqlMessagingSchema.Version)
        {
            throw new PostgreSqlMigrationException("The selected Messaging layout requires Management's retained expiry enforcement.");
        }
    }

    private static async Task VerifyMessagingOwnerAsync(PostgreSqlMigrationContext context, bool enforceExpiry, CancellationToken cancellationToken)
    {
        await using (DbCommand exists = context.Command("SELECT pg_catalog.to_regclass(@name) IS NOT NULL",
            ("name", ManagementSql.Table(context.Schema, "delivery_expiry_activation"))))
        {
            if (await exists.ExecuteScalarAsync(cancellationToken) is not true)
            {
                return;
            }
        }
        LocalApplicationIdentity identity = LocalApplicationIdentity.Capture();
        await using DbCommand permission = context.Command($"""
            SELECT {ManagementSql.Table(context.Schema, "permits_expiry_owner")}(@application,@environment,false)
                OR (@enforce AND {ManagementSql.Table(context.Schema, "expiry_owner_matches_role")}(@application,@environment,session_user::text))
            """, ("application", identity.Application), ("environment", identity.Environment), ("enforce", enforceExpiry));
        if (await permission.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new PostgreSqlMigrationException("This Management Messaging owner requires its compatible login and retained expiry enforcement.");
        }
    }

}
