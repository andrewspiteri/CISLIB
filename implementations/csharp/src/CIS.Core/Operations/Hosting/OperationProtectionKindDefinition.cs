using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CIS.Operations.Hosting;

/// <summary>Passive application-owned lifecycle policy and authority selection.</summary>
public sealed class OperationProtectionKindOptions
{
    /// <summary>Gets or sets the complete operation alias boundary for this kind.</summary>
    public IReadOnlyList<string> AllowedOperationNames { get; set; } = [];

    /// <summary>Gets or sets kind-specific attachment authority. Empty disables attachment.</summary>
    public IReadOnlyList<string> AttachCapabilities { get; set; } = [];

    /// <summary>Gets or sets authority to release the entire captured operation boundary. Empty disables release.</summary>
    public IReadOnlyList<string> ReleaseCapabilities { get; set; } = [];

    /// <summary>Gets or sets header and member listing authority. Empty disables this inspection.</summary>
    public IReadOnlyList<string> InspectCapabilities { get; set; } = [];

    /// <summary>Gets or sets release-anchor maintenance authority. Empty disables anchoring.</summary>
    public IReadOnlyList<string> MaintenanceCapabilities { get; set; } = [];

    /// <summary>Gets or sets the immutable policy available for new protection identities.</summary>
    public OperationProtectionPolicy? CreationPolicy
    {
        get; set;
    }

    /// <summary>Gets or sets whether this registration permits creation of new protection identities.</summary>
    public bool AcceptNewProtections
    {
        get; set;
    }
}

/// <summary>Immutable bounded lifecycle registration without database access or scoped service resolution.</summary>
public sealed class OperationProtectionKindDefinition
{
    /// <summary>The maximum registered lifecycle protection kinds in one host.</summary>
    public const int MaximumKinds = 16;

    /// <summary>Captures the application-owned authoritative resource policy and immutable creation configuration.</summary>
    /// <remarks>The scope resolver receives the exact kind alias as its first argument.</remarks>
    public OperationProtectionKindDefinition(string kind, string databaseName, Func<IServiceProvider, IOperationScopeResolver> scopeResolver,
        OperationProtectionKindOptions options)
    {
        ArgumentNullException.ThrowIfNull(scopeResolver);
        ArgumentNullException.ThrowIfNull(options);
        Kind = OperationText.Alias(kind, nameof(kind));
        DatabaseName = OperationText.Alias(databaseName, nameof(databaseName));
        ScopeResolver = scopeResolver;

        AllowedOperationNames = CopyAllowedOperations(options.AllowedOperationNames);
        AttachCapabilities = OperationDefinition.CopyCapabilities(options.AttachCapabilities, nameof(options.AttachCapabilities), required: false);
        ReleaseCapabilities = OperationDefinition.CopyCapabilities(options.ReleaseCapabilities, nameof(options.ReleaseCapabilities), required: false);
        InspectCapabilities = OperationDefinition.CopyCapabilities(options.InspectCapabilities, nameof(options.InspectCapabilities), required: false);
        MaintenanceCapabilities = OperationDefinition.CopyCapabilities(options.MaintenanceCapabilities, nameof(options.MaintenanceCapabilities), required: false);

        if (options.AcceptNewProtections && options.CreationPolicy is null)
        {
            throw new ArgumentException("Select an explicit finite captured policy when enabling new protections.", nameof(options));
        }

        CreationPolicy = options.CreationPolicy;
        AcceptNewProtections = options.AcceptNewProtections;
    }

    /// <summary>Gets the registered ordinal kind alias.</summary>
    public string Kind
    {
        get;
    }

    /// <summary>Gets the authoritative registered database alias shared by every allowed operation.</summary>
    public string DatabaseName
    {
        get;
    }

    /// <summary>Gets the complete immutable boundary, in ordinal alias order.</summary>
    public IReadOnlyList<string> AllowedOperationNames
    {
        get;
    }

    /// <summary>Gets authority to attach through this kind.</summary>
    public IReadOnlyList<string> AttachCapabilities
    {
        get;
    }

    /// <summary>Gets authority to release the entire captured boundary.</summary>
    public IReadOnlyList<string> ReleaseCapabilities
    {
        get;
    }

    /// <summary>Gets authority to inspect header and member metadata.</summary>
    public IReadOnlyList<string> InspectCapabilities
    {
        get;
    }

    /// <summary>Gets authority to record the release anchor.</summary>
    public IReadOnlyList<string> MaintenanceCapabilities
    {
        get;
    }

    /// <summary>Gets the configured immutable policy for new identities.</summary>
    public OperationProtectionPolicy? CreationPolicy
    {
        get;
    }

    /// <summary>Gets whether new identities may be created.</summary>
    public bool AcceptNewProtections
    {
        get;
    }

    internal Func<IServiceProvider, IOperationScopeResolver> ScopeResolver
    {
        get;
    }

    private static IReadOnlyList<string> CopyAllowedOperations(IEnumerable<string> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        var copied = new HashSet<string>(StringComparer.Ordinal);
        foreach (string alias in aliases)
        {
            if (copied.Count == OperationsComposition.MaximumOperations || !copied.Add(OperationText.Alias(alias, nameof(aliases))))
            {
                throw new ArgumentException("Supply at most sixteen distinct operation aliases.", nameof(aliases));
            }
        }

        if (copied.Count == 0)
        {
            throw new ArgumentException("Explicitly select the nonempty protected operation boundary.", nameof(aliases));
        }

        return Array.AsReadOnly(copied.Order(StringComparer.Ordinal).ToArray());
    }
}

/// <summary>Registers lifecycle participation on the existing selected Operations journal.</summary>
public static class OperationProtectionServiceCollectionExtensions
{
    /// <summary>Adds one passive kind definition and enables resolution of the explicit protection service and maintenance ports.</summary>
    /// <remarks>No schema installation, database work or worker is selected at registration.</remarks>
    public static IServiceCollection AddCisOperationProtectionKind(this IServiceCollection services, OperationProtectionKindDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        OperationProtectionKindDefinition[] existing = InspectKinds(services);
        if (existing.Length == OperationProtectionKindDefinition.MaximumKinds || existing.Any(item => item.Kind == definition.Kind))
        {
            throw new ArgumentException("Register at most sixteen distinct protection kinds.", nameof(definition));
        }

        services.AddCisOperations();
        services.AddSingleton(definition);
        services.RemoveAll<OperationProtectionRegistration>();
        services.AddSingleton(new OperationProtectionRegistration([.. existing, definition]));

        services.TryAddScoped<OperationProtectionService>(provider =>
        {
            OperationRegistrationSnapshot operations = provider.GetRequiredService<OperationRegistrationSnapshot>();
            OperationProtectionRegistration protections = provider.GetRequiredService<OperationProtectionRegistration>();
            (OperationDefinition[] definitions, OperationsComposition? composition) = OperationServiceCollectionExtensions.InspectRegistration(services);
            if (!ReferenceEquals(composition, operations.Composition)
                || !definitions.SequenceEqual(operations.Definitions, ReferenceEqualityComparer.Instance)
                || !InspectKinds(services).SequenceEqual(protections.Definitions, ReferenceEqualityComparer.Instance))
            {
                throw new InvalidOperationException("Use one immutable Operations and protection registration snapshot per provider.");
            }

            if (protections.Definitions.Any(kind => kind.AllowedOperationNames.Any(alias =>
                !definitions.Any(operation => operation.Name == alias && operation.DatabaseName == kind.DatabaseName))))
            {
                throw new InvalidOperationException("Every allowed operation must be registered on the protection's authoritative database.");
            }

            return new OperationProtectionService(provider, operations.Definitions, protections.Definitions,
                provider.GetRequiredService<Security.LocalApplicationIdentity>(),
                provider.GetRequiredService<Security.ICapabilityAuthorizer>(),
                provider.GetRequiredService<Security.ICallerContextAccessor>(),
                provider.GetRequiredService<IOperationJournal>(),
                provider.GetRequiredService<Transactions.ILocalTransactionFactory>());
        });
        services.TryAddScoped<IOperationProtectionService>(provider => provider.GetRequiredService<OperationProtectionService>());
        services.TryAddScoped<IOperationProtectionMaintenance>(provider => provider.GetRequiredService<OperationProtectionService>());
        return services;
    }

    private static OperationProtectionKindDefinition[] InspectKinds(IServiceCollection services)
    {
        var kinds = new List<OperationProtectionKindDefinition>();
        foreach (ServiceDescriptor descriptor in services.Where(item => item.ServiceType == typeof(OperationProtectionKindDefinition)))
        {
            if (descriptor.IsKeyedService || descriptor.ImplementationInstance is not OperationProtectionKindDefinition definition
                || kinds.Count == OperationProtectionKindDefinition.MaximumKinds || kinds.Any(item => item.Kind == definition.Kind))
            {
                throw new InvalidOperationException("Use passive registration for each distinct bounded lifecycle protection kind.");
            }

            kinds.Add(definition);
        }

        return kinds.ToArray();
    }

    private sealed record OperationProtectionRegistration(OperationProtectionKindDefinition[] Definitions);
}
