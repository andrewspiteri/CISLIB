using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Persistence.PostgreSql;

/// <summary>Resolves module-owned storage requirements for one application release and database.</summary>
public sealed partial class PostgreSqlMigrationPlan
{
    private readonly string target;
    private readonly PostgreSqlMigrationModule[] modules;
    private readonly PostgreSqlMigrationOptions options;

    /// <summary>Creates a passive release plan. No connections are opened until invoked.</summary>
    public PostgreSqlMigrationPlan(string target, IEnumerable<PostgreSqlMigrationModule> modules, PostgreSqlMigrationOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(modules);
        this.target = target.Length <= 160 ? target : throw new ArgumentOutOfRangeException(nameof(target));
        this.options = options ?? new();
        if (this.options.LockTimeout < TimeSpan.FromMilliseconds(1) || this.options.LockTimeout > TimeSpan.FromMinutes(2)
            || this.options.StatementTimeout < this.options.LockTimeout || this.options.StatementTimeout > TimeSpan.FromHours(1)
            || this.options.BatchTimeout < TimeSpan.FromMilliseconds(1) || this.options.BatchTimeout > this.options.StatementTimeout
            || this.options.BatchSize is < 1 or > 10000 || this.options.MaxBatches is < 1 or > 100000)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid migration execution bounds.");
        }
        this.modules = Resolve(modules);
    }

    /// <summary>Prepares the exact target and verifies it through the separate runtime data source.</summary>
    public async Task<PostgreSqlMigrationResult> PrepareAsync(DbDataSource deployment, DbDataSource runtime,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(runtime);
        RejectAmbientTransaction();
        var state = new RunState(target) { Step = "database/identity" };
        try
        {
            await using DbConnection observer = await OpenAsync(runtime, cancellationToken).ConfigureAwait(false);
            try
            {
                await PrepareDatabaseAsync(deployment, observer, state, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return state.Result(PostgreSqlMigrationOutcome.Succeeded);
            }
            catch (UnknownCompletionException)
            {
                // Deployment has settled. Take fresh reads through the runtime session that proved database identity.
                // A new connection from the data source could now reach a different database.
                using var freshBudget = new CancellationTokenSource(options.StatementTimeout);
                var freshState = new RunState(target) { Database = state.Database };
                PostgreSqlMigrationResult observed = await ObserveConnectionAsync(observer, freshState, validateRuntime: true,
                    freshBudget.Token).ConfigureAwait(false);
                if (observed.Succeeded && !cancellationToken.IsCancellationRequested)
                {
                    return observed with
                    {
                        Detail = "Commit acknowledgement was lost. Fresh verification confirmed the target."
                    };
                }

                return state.Result(PostgreSqlMigrationOutcome.Unresolved,
                    "Commit acknowledgement was lost. Rerun the same preparation to reconcile durable state.",
                    observed.Modules.Count == 0 ? null : MergeObserved(state, observed));
            }
        }
        catch (Exception error) when (TransactionText.IsOrdinary(error))
        {
            return Failure(state, error, cancellationToken);
        }
    }

    /// <summary>Validates history, physical layout, required activation and runtime access. Performs no DDL or history writes.</summary>
    public Task<PostgreSqlMigrationResult> ValidateAsync(DbDataSource runtime, CancellationToken cancellationToken = default)
        => ObserveAsync(runtime, validateRuntime: true, cancellationToken);

    /// <summary>Reports recorded and pending work without applying any migration.</summary>
    public Task<PostgreSqlMigrationResult> InspectAsync(DbDataSource source, CancellationToken cancellationToken = default)
        => ObserveAsync(source, validateRuntime: false, cancellationToken);

    private async Task<PostgreSqlMigrationResult> ObserveAsync(DbDataSource source, bool validateRuntime, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        RejectAmbientTransaction();
        var state = new RunState(target);
        try
        {
            await using DbConnection connection = await OpenAsync(source, token).ConfigureAwait(false);
            state.Database = connection.Database;
            return await ObserveConnectionAsync(connection, state, validateRuntime, token).ConfigureAwait(false);
        }
        catch (Exception error) when (TransactionText.IsOrdinary(error))
        {
            return Failure(state, error, token);
        }
    }

    private async Task<PostgreSqlMigrationResult> ObserveConnectionAsync(DbConnection connection, RunState state,
        bool validateRuntime, CancellationToken token)
    {
        try
        {
            await VerifyTargetAsync(connection, state, validateRuntime, token).ConfigureAwait(false);
            return state.Result(PostgreSqlMigrationOutcome.Succeeded);
        }
        catch (Exception error) when (TransactionText.IsOrdinary(error))
        {
            return Failure(state, error, token);
        }
    }

    private async Task PrepareDatabaseAsync(DbDataSource deployment, DbConnection observer, RunState state, CancellationToken token)
    {
        await using DbConnection session = await OpenAsync(deployment, token).ConfigureAwait(false);
        DatabaseIdentity database = await IdentityAsync(session, token).ConfigureAwait(false);
        state.Database = database.Name;
        DatabaseIdentity runtime = await IdentityAsync(observer, token).ConfigureAwait(false);
        try
        {
            await VerifyDatabasePairAsync(session, observer, database, runtime, token).ConfigureAwait(false);
            foreach (string schema in modules.Select(module => module.Schema).Distinct().Order(StringComparer.Ordinal))
            {
                state.Step = $"{schema}/lock";
                await AcquireAsync(session, schema, token).ConfigureAwait(false);
            }

            // Preflight every selected module before any mutation, including existing checksums and adoption.
            var legacy = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (PostgreSqlMigrationModule module in modules)
            {
                state.Step = $"{module.Name}/preflight";
                PostgreSqlMigrationContext context = Context(session, module.Schema);
                List<PostgreSqlMigrationHistory> history = await ReadHistoryAsync(context, module, token).ConfigureAwait(false);
                state.Set(module, history);
                if (history.Count == 0)
                {
                    legacy.Add(module.Name, await module.Recognize(context, token).ConfigureAwait(false));
                }
                await VerifyRecordedAsync(context, module, history, token).ConfigureAwait(false);
            }
            foreach (PostgreSqlMigrationModule module in modules)
            {
                state.Step = $"{module.Name}/{module.Installation.Id}";
                await PrepareModuleAsync(session, state, module, legacy.GetValueOrDefault(module.Name),
                    runtime.Role, token).ConfigureAwait(false);
            }
            if (modules.Any(module => module.Activate is not null))
            {
                await VerifyTargetAsync(observer, state, validateRuntime: true, token, verifyActivation: false).ConfigureAwait(false);
                foreach (PostgreSqlMigrationModule module in modules)
                {
                    if (module.Activate is { } activate)
                    {
                        state.Step = $"{module.Name}/activation";
                        await TransactAsync(session, module.Schema, false, activate, token, runtime.Role)
                            .ConfigureAwait(false);
                    }
                }
            }
            await VerifyTargetAsync(observer, state, validateRuntime: true, token).ConfigureAwait(false);
        }
        finally
        {
            await ReleaseAsync(session).ConfigureAwait(false);
        }
    }

    private async Task VerifyTargetAsync(DbConnection connection, RunState state, bool validateRuntime, CancellationToken token,
        bool verifyActivation = true)
    {
        if (validateRuntime)
        {
            state.Step = "database/runtime";
            await RequireWritablePrimaryAsync(connection, token).ConfigureAwait(false);
        }

        foreach (PostgreSqlMigrationModule module in modules)
        {
            state.Step = $"{module.Name}/verification";
            PostgreSqlMigrationContext context = Context(connection, module.Schema);
            List<PostgreSqlMigrationHistory> history = await ReadHistoryAsync(context, module, token).ConfigureAwait(false);
            state.Set(module, history);
            await VerifyRecordedAsync(context, module, history, token).ConfigureAwait(false);
        }
        foreach (PostgreSqlMigrationModule module in modules)
        {
            state.Step = $"{module.Name}/verification";
            if (state.Modules[module.Name].Pending.Count != 0)
            {
                throw new PrerequisiteException("The selected target still has pending migration steps.");
            }
            PostgreSqlMigrationContext context = Context(connection, module.Schema);
            await module.Verify(context, token).ConfigureAwait(false);
            if (validateRuntime)
            {
                await RequireReadOnlyHistoryAsync(context, token).ConfigureAwait(false);
                if (module.VerifyRuntime is { } verifyRuntime)
                {
                    await verifyRuntime(context, token).ConfigureAwait(false);
                }
            }
            if (verifyActivation && module.VerifyActivation is { } verifySelectedActivation)
            {
                state.Step = $"{module.Name}/activation";
                await verifySelectedActivation(context, token).ConfigureAwait(false);
            }
        }
    }

    private async Task PrepareModuleAsync(DbConnection connection, RunState state, PostgreSqlMigrationModule module,
        string? legacy, string runtimeRole, CancellationToken token)
    {
        PostgreSqlMigrationContext context = Context(connection, module.Schema);
        if (state.Modules[module.Name].Completed.Count == 0)
        {
            string baseline = legacy ?? "fresh";
            await TransactAsync(connection, module.Schema, false, async (current, ct) =>
            {
                if (legacy is null)
                {
                    await module.Installation.Apply(current, ct).ConfigureAwait(false);
                }
                await VerifyStepAsync(current, module.Installation, ct).ConfigureAwait(false);
                await CreateHistoryAsync(current, ct).ConfigureAwait(false);
                await RecordAsync(current, module, module.Installation, legacy is null ? "installed" : "adopted", baseline, ct)
                    .ConfigureAwait(false);
                await GrantHistoryAsync(current, runtimeRole, ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            state.Record(module, module.Installation, legacy is null ? "installed" : "adopted", baseline);
        }
        else
        {
            await GrantHistoryAsync(context, runtimeRole, token).ConfigureAwait(false);
        }

        string installedBaseline = state.Modules[module.Name].Completed.Single(item => item.Id == module.Installation.Id).Baseline;
        foreach (PostgreSqlMigrationStep step in module.Steps)
        {
            if (!state.Modules[module.Name].Pending.Contains(step.Id, StringComparer.Ordinal))
            {
                continue;
            }
            state.Step = $"{module.Name}/{step.Id}";
            await ApplyStepAsync(connection, context, module, step, installedBaseline, token).ConfigureAwait(false);
            state.Record(module, step, step.AdoptFrom.Contains(installedBaseline, StringComparer.Ordinal) ? "adopted" : "applied",
                installedBaseline);
        }

        await module.Verify(context, token).ConfigureAwait(false);
        if (module.GrantRuntime is { } grantRuntime)
        {
            state.Step = $"{module.Name}/runtime-access";
            await TransactAsync(connection, module.Schema, false, (current, ct) => grantRuntime(current, runtimeRole, ct), token)
                .ConfigureAwait(false);
        }
    }

    private async Task ApplyStepAsync(DbConnection connection, PostgreSqlMigrationContext context, PostgreSqlMigrationModule module,
        PostgreSqlMigrationStep step, string baseline, CancellationToken token)
    {
        bool adopted = step.AdoptFrom.Contains(baseline, StringComparer.Ordinal);
        if (step.Batch is { } batch && !adopted)
        {
            for (int count = 0; count < options.MaxBatches; count++)
            {
                bool more = false;
                await TransactAsync(connection, module.Schema, true, async (current, ct) =>
                {
                    more = await batch(current, ct).ConfigureAwait(false);
                    if (!more)
                    {
                        await VerifyStepAsync(current, step, ct).ConfigureAwait(false);
                        await RecordAsync(current, module, step, "applied", baseline, ct).ConfigureAwait(false);
                    }
                }, token).ConfigureAwait(false);
                if (!more)
                {
                    return;
                }
            }
            throw new PrerequisiteException("The backfill reached its per-invocation batch limit. Rerun preparation to resume.");
        }

        if (!step.Transactional && !adopted)
        {
            await step.Apply(context, token).ConfigureAwait(false);
        }
        await TransactAsync(connection, module.Schema, false, async (current, ct) =>
        {
            if (step.Transactional && !adopted)
            {
                await step.Apply(current, ct).ConfigureAwait(false);
            }
            await VerifyStepAsync(current, step, ct).ConfigureAwait(false);
            await RecordAsync(current, module, step, adopted ? "adopted" : "applied", baseline, ct).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    private async Task TransactAsync(DbConnection connection, string schema, bool batch,
        Func<PostgreSqlMigrationContext, CancellationToken, Task> work, CancellationToken token, string? runtimeRole = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(batch ? options.BatchTimeout : options.StatementTimeout);
        DbTransaction native = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, budget.Token).ConfigureAwait(false);
        await using var owner = new AdoNetLocalTransaction("migration", TransactionIsolation.ReadCommitted, connection, native,
            options.LockTimeout, TimeProvider.System, NullTransactionObservation.Instance, ownsConnection: false);
        var context = new PostgreSqlMigrationContext(connection, native, owner.Context, schema, options.BatchSize,
            CommandSeconds(batch ? options.BatchTimeout : options.StatementTimeout), runtimeRole);
        try
        {
            if (batch)
            {
                await SetTimeoutAsync(context, "statement_timeout", options.BatchTimeout, local: true, budget.Token).ConfigureAwait(false);
            }
            await work(context, budget.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (TransactionText.IsOrdinary(error))
        {
            TransactionCompletion aborted = await owner.RollbackAsync().ConfigureAwait(false);
            if (!aborted.RollbackConfirmed || aborted.CleanupErrors.Count != 0)
            {
                throw new UnknownCompletionException();
            }
            throw;
        }
        TransactionCompletion completion = await owner.CommitAsync(budget.Token).ConfigureAwait(false);
        if (completion.Outcome == TransactionOutcome.Unknown
            || (completion.Outcome == TransactionOutcome.Committed && completion.CleanupErrors.Count != 0))
        {
            throw new UnknownCompletionException();
        }
        if (completion.Outcome != TransactionOutcome.Committed)
        {
            token.ThrowIfCancellationRequested();
            throw new PostgreSqlMigrationException("The current migration transaction did not commit.");
        }
    }

    private static async Task VerifyRecordedAsync(PostgreSqlMigrationContext context, PostgreSqlMigrationModule module,
        List<PostgreSqlMigrationHistory> history, CancellationToken token)
    {
        foreach (PostgreSqlMigrationStep step in module.Steps.Prepend(module.Installation))
        {
            if (history.Any(item => item.Id == step.Id))
            {
                await VerifyStepAsync(context, step, token).ConfigureAwait(false);
            }
        }
    }

    private static Task VerifyStepAsync(PostgreSqlMigrationContext context, PostgreSqlMigrationStep step, CancellationToken token)
        => step.Verify?.Invoke(context, token) ?? Task.CompletedTask;

    private static int CommandSeconds(TimeSpan timeout) => (int)Math.Ceiling(timeout.TotalSeconds) + 1;

    private PostgreSqlMigrationContext Context(DbConnection connection, string schema = "pg_catalog")
        => new(connection, null, null, schema, options.BatchSize, CommandSeconds(options.StatementTimeout));

    private static void RejectAmbientTransaction()
    {
        if (System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("PostgreSQL preparation cannot run inside an ambient transaction.");
        }
    }

    private static PostgreSqlMigrationResult Failure(RunState state, Exception error, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return state.Result(PostgreSqlMigrationOutcome.Cancelled, "Preparation or verification was cancelled.");
        }
        return error switch
        {
            PrerequisiteException => state.Result(PostgreSqlMigrationOutcome.Blocked, error.Message),
            PostgreSqlMigrationException => state.Result(PostgreSqlMigrationOutcome.Failed, error.Message),
            DbException { SqlState: "55P03" } => state.Result(PostgreSqlMigrationOutcome.Blocked, "PostgreSQL lock acquisition exceeded its limit."),
            DbException { SqlState: "57014" } or OperationCanceledException or TimeoutException
                => state.Result(PostgreSqlMigrationOutcome.Blocked, "The active migration operation exceeded its execution limit."),
            DbException database => state.Result(PostgreSqlMigrationOutcome.Failed, $"PostgreSQL rejected the operation (SQLSTATE {database.SqlState ?? "unknown"})."),
            _ => state.Result(PostgreSqlMigrationOutcome.Failed, $"Migration operation failed ({error.GetType().Name}).")
        };
    }

    private static IReadOnlyList<PostgreSqlMigrationStatus> MergeObserved(RunState state, PostgreSqlMigrationResult observed)
    {
        foreach (PostgreSqlMigrationStatus module in observed.Modules)
        {
            state.Modules[module.Module] = module;
        }
        return [.. state.Modules.Values];
    }

    private static string Checksum(PostgreSqlMigrationStep step)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(step.Content.Replace("\r\n", "\n", StringComparison.Ordinal))));

    private sealed class UnknownCompletionException : Exception;

    private sealed class PrerequisiteException(string message) : Exception(message);

    private sealed class RunState(string target)
    {
        internal string? Database
        {
            get; set;
        }

        internal string? Step
        {
            get; set;
        }

        internal Dictionary<string, PostgreSqlMigrationStatus> Modules { get; } = new(StringComparer.Ordinal);

        internal void Set(PostgreSqlMigrationModule module, List<PostgreSqlMigrationHistory> history)
        {
            string[] pending = module.Steps.Prepend(module.Installation)
                .Where(step => !history.Any(item => item.Id == step.Id)).Select(step => step.Id).ToArray();
            Modules[module.Name] = new(module.Name, module.Schema, module.Contract, history.AsReadOnly(), Array.AsReadOnly(pending));
        }

        internal void Record(PostgreSqlMigrationModule module, PostgreSqlMigrationStep step, string provenance, string baseline)
            => Set(module, [.. Modules[module.Name].Completed, new(step.Id, Checksum(step), provenance, baseline)]);

        internal PostgreSqlMigrationResult Result(PostgreSqlMigrationOutcome outcome, string? detail = null,
            IReadOnlyList<PostgreSqlMigrationStatus>? observed = null)
            => new(target, Database, outcome, observed ?? [.. Modules.Values], outcome == PostgreSqlMigrationOutcome.Succeeded ? null : Step, detail);
    }
}
