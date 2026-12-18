using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CIS.Management.Service.Persistence;
using CIS.Persistence.PostgreSql;
using CIS.Management.Service.Security;
using CIS.Management.Service.Metadata;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Configuration;

namespace CIS.Management.Service;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        bool migrate = args.Contains("--migrate", StringComparer.Ordinal);
        bool installTopology = args.Contains("--install-topology", StringComparer.Ordinal);
        bool inspectMigration = args.Contains("--migration-status", StringComparer.Ordinal);
        bool validateSchema = args.Contains("--validate-schema", StringComparer.Ordinal);
        bool deploymentAction = migrate || inspectMigration || validateSchema;
        if (new[] { migrate, installTopology, inspectMigration, validateSchema }.Count(selected => selected) > 1)
        {
            throw new ArgumentException("Select one explicit deployment action per invocation.");
        }
        string[] configurationArgs = args.Where(argument => argument is not ("--migrate" or "--install-topology" or "--migration-status" or "--validate-schema")).ToArray();
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(configurationArgs).Build();
        string? settingsFile = configuration["settings"];
        if (settingsFile is not null)
        {
            if (!Path.IsPathFullyQualified(settingsFile))
            {
                throw new ArgumentException("Select an absolute deployment settings file.");
            }
            configuration = new ConfigurationBuilder().AddJsonFile(settingsFile, optional: false, reloadOnChange: false)
                .AddEnvironmentVariables().AddCommandLine(configurationArgs).Build();
        }
        if (installTopology)
        {
            ManagementDeliveryOptions topology = ManagementDeliveryOptions.FromConfiguration(configuration.GetSection("Delivery"), setupCredentials: true);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await topology.InstallTopologyAsync(deadline.Token);
            return 0;
        }
        string connectionVariable = configuration["DatabaseConnectionEnvironment"] ?? "CIS_MANAGEMENT_POSTGRES";
        string cursorVariable = configuration["CursorKeyEnvironment"] ?? "CIS_MANAGEMENT_CURSOR_KEY";
        string connection = RequiredEnvironment(connectionVariable);
        byte[] cursorKey = Convert.FromBase64String(RequiredEnvironment(cursorVariable));
        ManagementServiceOptions options;
        try
        {
            options = new(connection, cursorKey, basePath: configuration["BasePath"] ?? "",
                persistence: new ManagementPersistenceOptions(configuration["DatabaseSchemas:Management"] ?? "cis_management"),
                operationsSchema: configuration["DatabaseSchemas:Operations"] ?? "cis_operations",
                messagingSchema: configuration["DatabaseSchemas:Messaging"] ?? "cis_messaging",
                delivery: deploymentAction ? null
                    : ManagementDeliveryOptions.FromConfiguration(configuration.GetSection("Delivery")),
                backend: ManagementBackendOptions.FromConfiguration(configuration.GetSection("Backend")),
                configuration: ManagementConfigurationOptions.FromConfiguration(configuration.GetSection("Configuration")),
                enforceMessagingExpiry: configuration.GetValue("DatabaseContracts:EnforceMessagingExpiry", false));
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(cursorKey);
        }
        if (deploymentAction)
        {
            return await RunSchemaActionAsync(options, configuration, migrate, validateSchema);
        }
        ManagementSecurityOptions security = ManagementSecurityOptions.FromConfiguration(configuration.GetSection("Security"));
        await using var application = ManagementServiceApplication.Create(args, options, security);
        return await application.RunAsync();
    }

    private static async Task<int> RunSchemaActionAsync(ManagementServiceOptions options, IConfiguration configuration, bool migrate, bool validate)
    {
        IConfigurationSection selected = configuration.GetSection("Migrations");
        var limits = new PostgreSqlMigrationOptions
        {
            LockTimeout = TimeSpan.FromMilliseconds(selected.GetValue("LockTimeoutMilliseconds", 2000)),
            StatementTimeout = TimeSpan.FromMilliseconds(selected.GetValue("StatementTimeoutMilliseconds", 60000)),
            BatchTimeout = TimeSpan.FromMilliseconds(selected.GetValue("BatchTimeoutMilliseconds", 5000)),
            BatchSize = selected.GetValue("BatchSize", 256),
            MaxBatches = selected.GetValue("MaxBatches", 2000)
        };
        int timeoutSeconds = selected.GetValue("DeadlineSeconds", 600);
        if (timeoutSeconds is < 1 or > 3600)
        {
            throw new ArgumentOutOfRangeException(nameof(configuration), "Set a deployment deadline between 1 and 3600 seconds.");
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using PosixSignalRegistration? termination = OperatingSystem.IsWindows()
            ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
            {
                signal.Cancel = true;
                deadline.Cancel();
            });
        ConsoleCancelEventHandler interrupt = (_, signal) =>
        {
            signal.Cancel = true;
            deadline.Cancel();
        };
        Console.CancelKeyPress += interrupt;
        try
        {
            PostgreSqlMigrationResult result = migrate
                ? await ManagementServiceApplication.MigrateAsync(RequiredEnvironment(
                    configuration["DeploymentConnectionEnvironment"] ?? "CIS_MANAGEMENT_DEPLOYMENT_POSTGRES"), options, limits, deadline.Token)
                : await ManagementServiceApplication.CheckMigrationAsync(options, validate, limits, deadline.Token);
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            json.Converters.Add(new JsonStringEnumConverter());
            Console.Error.WriteLine(result.Succeeded
                ? $"Management {result.Target} persistence verified."
                : $"Management {result.Target} {result.Outcome} at {result.Step}. {result.Detail}");
            Console.WriteLine(JsonSerializer.Serialize(result, json));
            return result.Succeeded ? 0 : 1;
        }
        finally
        {
            Console.CancelKeyPress -= interrupt;
        }
    }

    private static string RequiredEnvironment(string name)
    {
        if (name.Length is < 1 or > 128 || name.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
        {
            throw new ArgumentException("Select a bounded environment variable name for deployment secrets.");
        }
        return System.Environment.GetEnvironmentVariable(name)
            ?? throw new ArgumentException("A required management deployment secret is absent.");
    }
}
