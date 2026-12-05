using System.Data.Common;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Messaging.PostgreSql;

/// <summary>Explicit one-time installation; runtime registration and store methods never create schema.</summary>
public static partial class PostgreSqlMessagingSchema
{
    /// <summary>The ordinary messaging schema version.</summary>
    public const int Version = 2;

    /// <summary>The messaging schema version that enforces captured delivery expiry.</summary>
    public const int DeliveryExpiryVersion = 3;

    /// <summary>Returns the embedded ordinary version-two installer for one validated schema.</summary>
    public static string GetInstallationSql(string schema = "cis_messaging") => ReadSql("install-v2.sql", schema);

    /// <summary>Returns both install and upgrade steps for a new delivery-expiry version-three schema.</summary>
    public static string GetDeliveryExpiryInstallationSql(string schema = "cis_messaging")
        => GetInstallationSql(schema) + Environment.NewLine + GetDeliveryExpiryMigrationSql(schema);

    /// <summary>Returns the explicit version-two to version-three migration for one validated schema.</summary>
    public static string GetDeliveryExpiryMigrationSql(string schema = "cis_messaging") => ReadSql("migrate-v3.sql", schema);

    private static string ReadSql(string script, string schema)
    {
        string selected = PostgreSqlMessagingSettings.SchemaName(schema);
        return ReadResource(script).Replace("__CIS_MESSAGING_SCHEMA__", $"\"{selected}\"", StringComparison.Ordinal);
    }

    private static string ReadResource(string script)
    {
        using Stream resource = typeof(PostgreSqlMessagingSchema).Assembly.GetManifestResourceStream($"CIS.Messaging.PostgreSql.{script}")
            ?? throw new InvalidOperationException("The Core package is missing its messaging installation SQL.");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    }

    /// <summary>Deliberately installs through a deployment-owned participant; the caller still owns commit and cleanup.</summary>
    public static Task InstallAsync(ILocalTransactionContext context, string schema = "cis_messaging", CancellationToken cancellationToken = default)
        => ExecuteAsync(context, GetInstallationSql(schema), cancellationToken);

    /// <summary>Installs schema version three through the caller's original deployment participant.</summary>
    public static Task InstallDeliveryExpiryAsync(ILocalTransactionContext context, string schema = "cis_messaging",
        CancellationToken cancellationToken = default)
        => ExecuteAsync(context, GetDeliveryExpiryInstallationSql(schema), cancellationToken);

    /// <summary>Migrates a deliberately drained version-two schema and leaves completion to the deployment owner.</summary>
    public static Task MigrateDeliveryExpiryAsync(ILocalTransactionContext context, string schema = "cis_messaging",
        CancellationToken cancellationToken = default)
        => ExecuteAsync(context, GetDeliveryExpiryMigrationSql(schema), cancellationToken);

    private static Task ExecuteAsync(ILocalTransactionContext context, string script, CancellationToken cancellationToken)
    {
        PostgreSqlMessagingStore.ValidateContext(context);
        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 60;
            command.CommandText = script;
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }, cancellationToken);
    }
}
