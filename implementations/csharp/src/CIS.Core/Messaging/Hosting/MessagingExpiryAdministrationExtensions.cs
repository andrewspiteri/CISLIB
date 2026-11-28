using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CIS.Messaging.Hosting;

/// <summary>Selects the existing authorized Messaging administration for an independently operated finite store.</summary>
public static class MessagingExpiryAdministrationExtensions
{
    /// <summary>Registers the bounded administration scope without resolving a broker, publication runtime, or background worker.</summary>
    /// <remarks>Use this on the external maintenance owner. The application operates the configured cadence and owns
    /// the authoritative credentials, data source, and all scoped calls through their actual settlement.</remarks>
    public static IServiceCollection AddCisMessagingExpiryAdministration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        MessagingSnapshot snapshot = MessageDefinitionServiceCollectionExtensions.InspectRegistration(services);
        snapshot.Validate();
        if (snapshot.Settings.DeliveryExpiryMaintenance is null)
        {
            throw new InvalidOperationException("Explicitly select the finite delivery maintenance settings for this operator.");
        }
        if (services.Any(item => item.ServiceType == typeof(MessagingComposition) || item.ServiceType == typeof(IMessageAdministration)))
        {
            throw new InvalidOperationException("Select one independent Messaging administration or hosted Messaging runtime per provider.");
        }

        services.AddSingleton(new MessagingComposition(snapshot, administrationOnly: true));
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton(_ => LocalApplicationIdentity.Capture());
        services.TryAddSingleton(_ => new MessagingResourceBudget(snapshot.Settings, snapshot.Requests.Count != 0));
        services.TryAddSingleton(root => new MessagingInstrumentation(snapshot,
            root.GetService<TimeProvider>(), root.GetService<ILoggerFactory>()));
        services.AddScoped<IMessageAdministration>(root =>
        {
            if (!ReferenceEquals(snapshot, root.GetRequiredService<MessagingSnapshot>()))
            {
                throw new InvalidOperationException("Register the complete Messaging snapshot before selecting its independent administration.");
            }

            IMessagingStore store = root.GetRequiredService<IMessagingStore>();
            LocalApplicationIdentity identity = root.GetRequiredService<LocalApplicationIdentity>();
            _ = snapshot.ValidateDeliveryExpiryStore(store, identity)
                ?? throw new InvalidOperationException("The external expiry operator requires a finite-aware messaging store.");

            return new MessageAdministration(snapshot, store, root.GetRequiredService<ILocalTransactionFactory>(),
                identity, root.GetRequiredService<ICapabilityAuthorizer>(),
                root.GetRequiredService<ICallerContextAccessor>(), root.GetRequiredService<ISecurityAuditSink>(),
                root.GetRequiredService<MessagingResourceBudget>(),
                instrumentation: root.GetRequiredService<MessagingInstrumentation>(), timeProvider: root.GetRequiredService<TimeProvider>());
        });
        return services;
    }
}
