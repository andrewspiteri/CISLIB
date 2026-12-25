using Microsoft.Extensions.DependencyInjection;

namespace CIS.Operations.PostgreSql;

/// <summary>Trusted versioned deployment binding. Only validated identifiers enter the installer. Installation is explicit.</summary>
public sealed class PostgreSqlAtomicContract
{
    // The deployed routine and native permission checks share this closed set of refusal codes.
    // Unknown SQL states must propagate. Lock conflicts have distinct RM-03 dispositions.
    private static readonly Dictionary<string, PostgreSqlAtomicFailure> AtomicRefusals = new(StringComparer.Ordinal)
    {
        ["CA001"] = PostgreSqlAtomicFailure.Stale,
        ["CA002"] = PostgreSqlAtomicFailure.Protection,
        ["CA003"] = PostgreSqlAtomicFailure.Capacity,
        ["CA004"] = PostgreSqlAtomicFailure.Incompatible,
        ["42883"] = PostgreSqlAtomicFailure.Incompatible,
        ["42501"] = PostgreSqlAtomicFailure.Denied
    };

    internal static bool TryClassifyRefusal(string state, out PostgreSqlAtomicFailure failure)
        => AtomicRefusals.TryGetValue(state, out failure);

    /// <summary>Captures the operation alias, RM-02 and native database names, deployed schemas, typed function, login and generation.</summary>
    /// <remarks>Change the generation when the application contract changes. The default mutation limit is one MiB.</remarks>
    public PostgreSqlAtomicContract(string operationName, string databaseName, string physicalDatabase, string operationSchema,
        string messagingSchema, string participantSchema, string participantFunction, string runtimeLogin, Guid generation,
        string? eventRoute = null, int maximumMutationBytes = 1_048_576)
        : this(operationName, databaseName, physicalDatabase, operationSchema, messagingSchema, participantSchema,
            participantFunction, runtimeLogin, generation, eventRoute, maximumMutationBytes, null)
    {
    }

    /// <summary>Registers a bounded deployment. Supplying both native phases selects the v2 routine.</summary>
    /// <remarks>The v2 envelope may hold up to 24 MiB including the document, framing and proof.
    /// The v1 limit remains 20 MiB. Both use the same finite Messaging admission budget.</remarks>
    public PostgreSqlAtomicContract(string operationName, string databaseName, string physicalDatabase, string operationSchema,
        string messagingSchema, string participantSchema, string participantFunction, string runtimeLogin, Guid generation,
        string? eventRoute, int maximumMutationBytes, PostgreSqlAtomicPhases? phases)
    {
        Phases = phases;
        OperationName = OperationText.Alias(operationName, nameof(operationName));
        DatabaseName = OperationText.Alias(databaseName, nameof(databaseName));
        PhysicalDatabase = PostgreSqlOperationSettings.SchemaName(physicalDatabase);
        OperationSchema = PostgreSqlOperationSettings.SchemaName(operationSchema);
        MessagingSchema = PostgreSqlOperationSettings.SchemaName(messagingSchema);
        ParticipantSchema = PostgreSqlOperationSettings.SchemaName(participantSchema);
        ParticipantFunction = PostgreSqlOperationSettings.SchemaName(participantFunction);
        RuntimeLogin = PostgreSqlOperationSettings.SchemaName(runtimeLogin);
        EventRoute = eventRoute is null ? null : OperationText.Alias(eventRoute, nameof(eventRoute));
        int limit = phases is null ? 20_971_520 : 25_165_824;
        if (generation == Guid.Empty || participantFunction.Length > 50 || maximumMutationBytes < 1 || maximumMutationBytes > limit)
        {
            throw new ArgumentException($"Supply a deployment generation, a function name up to 50 characters and a mutation limit of 1 to {limit} bytes.");
        }

        Generation = generation;
        MaximumMutationBytes = maximumMutationBytes;
    }

    /// <summary>Gets the exact registered operation.</summary>
    public string OperationName
    {
        get;
    }

    /// <summary>Gets the registered transaction store alias.</summary>
    public string DatabaseName
    {
        get;
    }

    /// <summary>Gets the expected database on the application-owned data source.</summary>
    public string PhysicalDatabase
    {
        get;
    }

    /// <summary>Gets the existing lifecycle journal schema.</summary>
    public string OperationSchema
    {
        get;
    }

    /// <summary>Gets the existing outbox schema.</summary>
    public string MessagingSchema
    {
        get;
    }

    /// <summary>Gets the deployment-owned application schema.</summary>
    public string ParticipantSchema
    {
        get;
    }

    /// <summary>Gets the application function implementing the fixed v1 conditional signature.</summary>
    public string ParticipantFunction
    {
        get;
    }

    /// <summary>Gets the runtime login allowed to invoke this installed adapter.</summary>
    public string RuntimeLogin
    {
        get;
    }

    /// <summary>Gets the deployment fence, independent of protection generations.</summary>
    public Guid Generation
    {
        get;
    }

    /// <summary>Gets the only eligible registered event route, or null for a receipt-only deployment.</summary>
    public string? EventRoute
    {
        get;
    }

    /// <summary>Gets the independent encoded domain mutation limit.</summary>
    public int MaximumMutationBytes
    {
        get;
    }

    /// <summary>Gets the required v2 owner and final proof functions, or null for a v1 participant.</summary>
    public PostgreSqlAtomicPhases? Phases
    {
        get;
    }

    internal string Routine => $"\"{ParticipantSchema}\".\"cis_apply_v{(Phases is null ? 1 : 2)}_{ParticipantFunction}\"";

    /// <summary>Returns the additive invoker routine. Execute with deployment credentials in a transaction after the base installers.</summary>
    public string GetInstallationSql() => PostgreSqlOperationSchema.AtomicSql(this);
}

/// <summary>Passive, keyed registration of one typed conditional participant on the existing operations stack.</summary>
public static class PostgreSqlAtomicRegistration
{
    /// <summary>Registers a scoped adapter keyed by the operation name. The encoder must return bounded deterministic domain evidence.</summary>
    public static IServiceCollection AddCisPostgreSqlAtomicOperation<TRequest, TMutation, TResult, TEvent>(
        this IServiceCollection services, PostgreSqlAtomicContract contract, Func<TMutation, byte[]> encodeMutation)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(encodeMutation);
        if (services.Any(item => item.ServiceType == typeof(PostgreSqlAtomicContract) && Equals(item.ServiceKey, contract.OperationName)))
        {
            throw new ArgumentException("An operation can have only one native participant.", nameof(contract));
        }

        services.AddKeyedSingleton(contract.OperationName, contract);
        services.AddKeyedScoped<PostgreSqlAtomicOperation<TRequest, TMutation, TResult, TEvent>>(contract.OperationName,
            (provider, _) => new(provider, contract, encodeMutation));
        return services;
    }
}

public static partial class PostgreSqlOperationSchema
{
    // Expand once so a validated identifier that happens to contain a template token remains literal.
    internal static string AtomicSql(PostgreSqlAtomicContract contract)
    {
        var substitutions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["__ROUTINE__"] = contract.Routine,
            ["__CHECKPHASES__"] = contract.Phases?.Verify(contract.ParticipantSchema, contract.RuntimeLogin) ?? "",
            ["__LOCKOWNER__"] = contract.Phases?.LockOwner(contract.ParticipantSchema) ?? "",
            ["__FINALPROOF__"] = contract.Phases?.FinalizeOriginal(contract.ParticipantSchema) ?? "",
            ["__PARTICIPANT__"] = contract.ParticipantSchema,
            ["__DOMAIN__"] = $"\"{contract.ParticipantSchema}\".\"{contract.ParticipantFunction}\"",
            ["__OPS__"] = $"\"{contract.OperationSchema}\"",
            ["__MSG__"] = $"\"{contract.MessagingSchema}\"",
            ["__SCHEMA__"] = contract.OperationSchema,
            ["__LOGIN__"] = contract.RuntimeLogin,
            ["__DATABASE__"] = contract.PhysicalDatabase,
            ["__ALIAS__"] = contract.DatabaseName,
            ["__OPERATION__"] = contract.OperationName,
            ["__GENERATION__"] = contract.Generation.ToString(),
            ["__ROUTE__"] = contract.EventRoute ?? "",
            ["__LIMIT__"] = contract.MaximumMutationBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        return System.Text.RegularExpressions.Regex.Replace(ReadResource("atomic-v1.sql"), "__[A-Z]+__",
            token => substitutions[token.Value]);
    }
}
