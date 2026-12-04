namespace CIS.Operations.PostgreSql;

/// <summary>Explicit versioned installation and migration SQL. Registration and journal construction perform no I/O.</summary>
public static partial class PostgreSqlOperationSchema
{
    /// <summary>Gets the ordinary schema version used when lifecycle retention is not selected.</summary>
    public const int Version = 1;

    /// <summary>Gets the schema version that supports lifecycle-aware retention.</summary>
    public const int LifecycleVersion = 2;

    /// <summary>Returns the packaged v1 SQL with one validated, quoted schema identifier.</summary>
    /// <remarks>Run deliberately using application-controlled deployment credentials. This API never opens a connection.</remarks>
    public static string GetInstallationSql(string schema = "cis_operations") =>
        ReadSql("install-v1.sql", schema);

    /// <summary>Returns the complete SQL for a new lifecycle-aware installation.</summary>
    /// <remarks>Run once in an application-controlled deployment transaction. Use the migration for an installed v1 journal.</remarks>
    public static string GetLifecycleInstallationSql(string schema = "cis_operations") =>
        GetInstallationSql(schema) + "\n" + GetLifecycleMigrationSql(schema);

    /// <summary>Returns the atomic lifecycle migration for an installed version 1 journal.</summary>
    /// <remarks>Drain all old users before applying this script through deployment credentials. There is no downgrade script.</remarks>
    public static string GetLifecycleMigrationSql(string schema = "cis_operations") =>
        ReadSql("migrate-v2.sql", schema);

    private static string ReadSql(string resource, string schema)
    {
        string selected = PostgreSqlOperationSettings.SchemaName(schema);
        return ReadResource(resource).Replace("__CIS_OPERATIONS_SCHEMA__", $"\"{selected}\"", StringComparison.Ordinal);
    }

    private static string ReadResource(string resource)
    {
        using Stream source = typeof(PostgreSqlOperationSchema).Assembly.GetManifestResourceStream(
            $"CIS.Operations.PostgreSql.{resource}")
            ?? throw new InvalidOperationException("The Core package is missing its versioned operation schema SQL.");
        using var reader = new StreamReader(source);
        return reader.ReadToEnd();
    }
}
