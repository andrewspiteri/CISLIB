using System.Data.Common;
using System.Text.RegularExpressions;
using CIS.Transactions;

namespace CIS.Persistence.PostgreSql;

/// <summary>One immutable PostgreSQL migration definition, contributed by its owning module.</summary>
/// <param name="Id">Stable identity within the module.</param>
/// <param name="Content">Canonical, configuration-independent migration content used for the checksum.</param>
/// <param name="Apply">Applies the migration or reconciles a recoverable nontransactional step.</param>
public sealed record PostgreSqlMigrationStep(string Id, string Content,
    Func<PostgreSqlMigrationContext, CancellationToken, Task> Apply)
{
    /// <summary>Whether the step and its history must use the same transaction.</summary>
    public bool Transactional { get; init; } = true;

    /// <summary>Recognized legacy baselines already containing this step's effect.</summary>
    public IReadOnlyList<string> AdoptFrom { get; init; } = [];

    /// <summary>Checks actual state, throwing on a missing or inconsistent effect.</summary>
    public Func<PostgreSqlMigrationContext, CancellationToken, Task>? Verify
    {
        get; init;
    }

    /// <summary>Applies one transactional batch. Return true to run another batch, or false when reconciled.</summary>
    public Func<PostgreSqlMigrationContext, CancellationToken, Task<bool>>? Batch
    {
        get; init;
    }
}

/// <summary>Packaged storage definition and requirements selected for a target release.</summary>
/// <param name="Name">Stable module identity.</param>
/// <param name="Schema">Application-selected PostgreSQL namespace.</param>
/// <param name="Contract">Exact compatible read/write contract, independent of physical revisions.</param>
/// <param name="Installation">Fresh installation definition.</param>
/// <param name="Recognize">Verifies recognized pre-history installations. Returns null for a fresh schema.</param>
/// <param name="Verify">Verifies the required physical layout and persistent identities.</param>
/// <param name="Steps">Ordered upgrades and requirements owned by the module.</param>
public sealed record PostgreSqlMigrationModule(string Name, string Schema, string Contract,
    PostgreSqlMigrationStep Installation, Func<PostgreSqlMigrationContext, CancellationToken, Task<string?>> Recognize,
    Func<PostgreSqlMigrationContext, CancellationToken, Task> Verify, IReadOnlyList<PostgreSqlMigrationStep> Steps)
{
    /// <summary>Required module names, resolved before this module.</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = [];

    /// <summary>Checks the effective runtime role and its required access.</summary>
    public Func<PostgreSqlMigrationContext, CancellationToken, Task>? VerifyRuntime
    {
        get; init;
    }

    /// <summary>Grants the selected runtime login access to newly installed objects owned by this module.</summary>
    public Func<PostgreSqlMigrationContext, string, CancellationToken, Task>? GrantRuntime
    {
        get; init;
    }

    /// <summary>Performs an explicitly selected semantic activation after physical preparation.</summary>
    public Func<PostgreSqlMigrationContext, CancellationToken, Task>? Activate
    {
        get; init;
    }

    /// <summary>Checks selected activation prerequisites without changing them.</summary>
    public Func<PostgreSqlMigrationContext, CancellationToken, Task>? VerifyActivation
    {
        get; init;
    }
}

/// <summary>Independent acquisition, execution and batch limits for deployment preparation.</summary>
public sealed record PostgreSqlMigrationOptions
{
    /// <summary>Maximum wait per advisory-lock acquisition and PostgreSQL lock wait.</summary>
    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Maximum PostgreSQL statement execution time.</summary>
    public TimeSpan StatementTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Maximum time for each backfill batch.</summary>
    public TimeSpan BatchTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Maximum rows selected by each backfill batch.</summary>
    public int BatchSize { get; init; } = 256;

    /// <summary>Maximum committed batches per step per invocation.</summary>
    public int MaxBatches { get; init; } = 2000;
}

/// <summary>Safe diagnosis explicitly authored by a packaged migration.</summary>
public sealed class PostgreSqlMigrationException(string message) : InvalidOperationException(message);

/// <summary>Current durable outcome of the release preparation or verification.</summary>
public enum PostgreSqlMigrationOutcome
{
    /// <summary>All requirements verified.</summary>
    Succeeded,
    /// <summary>Operation stopped after a known failure.</summary>
    Failed,
    /// <summary>There are pending requirements or an unmet prerequisite.</summary>
    Blocked,
    /// <summary>Durable completion could not be established.</summary>
    Unresolved,
    /// <summary>The caller cancelled the invocation.</summary>
    Cancelled
}

/// <summary>Verified immutable history or pending work for one module.</summary>
public sealed record PostgreSqlMigrationStatus(string Module, string Schema, string Contract,
    IReadOnlyList<PostgreSqlMigrationHistory> Completed, IReadOnlyList<string> Pending);

/// <summary>Recorded migration identity and provenance.</summary>
public sealed record PostgreSqlMigrationHistory(string Id, string Checksum, string Provenance, string Baseline);

/// <summary>Bounded, safe output for an operator or deployment gate.</summary>
public sealed record PostgreSqlMigrationResult(string Target, string? Database, PostgreSqlMigrationOutcome Outcome,
    IReadOnlyList<PostgreSqlMigrationStatus> Modules, string? Step, string? Detail)
{
    /// <summary>True only when the target's required state was verified.</summary>
    public bool Succeeded => Outcome == PostgreSqlMigrationOutcome.Succeeded;
}

/// <summary>The runner-owned connection and transaction during a module callback.</summary>
public sealed partial class PostgreSqlMigrationContext
{
    private readonly int commandTimeout;

    internal PostgreSqlMigrationContext(DbConnection connection, DbTransaction? transaction,
        ILocalTransactionContext? localTransaction, string schema, int batchSize, int commandTimeout, string? runtimeRole = null)
    {
        Connection = connection;
        Transaction = transaction;
        LocalTransaction = localTransaction;
        Schema = schema;
        BatchSize = batchSize;
        this.commandTimeout = commandTimeout;
        RuntimeRole = runtimeRole;
    }

    /// <summary>Borrowed connection for the callback.</summary>
    public DbConnection Connection
    {
        get;
    }

    /// <summary>Borrowed transaction when the callback is transactional.</summary>
    public DbTransaction? Transaction
    {
        get;
    }

    /// <summary>Existing CIS transaction participation for transactional callbacks.</summary>
    public ILocalTransactionContext? LocalTransaction
    {
        get;
    }

    /// <summary>Unquoted validated schema name.</summary>
    public string Schema
    {
        get;
    }

    /// <summary>Configured maximum rows per batch.</summary>
    public int BatchSize
    {
        get;
    }

    /// <summary>Verified target login, supplied to an activation callback.</summary>
    public string? RuntimeRole
    {
        get;
    }

    /// <summary>Creates a command on this callback's connection and transaction.</summary>
    public DbCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        DbCommand command = Connection.CreateCommand();
        command.Transaction = Transaction;
        command.CommandText = sql;
        command.CommandTimeout = commandTimeout;
        foreach ((string name, object value) in parameters)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        return command;
    }

    /// <summary>Quotes a plain deployment identifier.</summary>
    public static string QuoteIdentifier(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!Identifier().IsMatch(value))
        {
            throw new ArgumentException("Expected a PostgreSQL identifier of up to 63 ASCII bytes.", nameof(value));
        }
        return $"\"{value}\"";
    }

    [GeneratedRegex(@"\A[a-zA-Z_][a-zA-Z_0-9]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
}
