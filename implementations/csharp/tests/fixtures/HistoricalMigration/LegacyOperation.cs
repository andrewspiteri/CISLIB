using System.Data.Common;
using System.Globalization;
using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

internal static class LegacyOperation
{
    internal static async Task<int> RunAsync(string[] args, string connectionString)
    {
        string mode = args[1];
        string schema = args[2];
        string application = args[3];
        string environment = args[4];
        string scope = args[5];
        string key = args[6];
        await using NpgsqlDataSource data = NpgsqlDataSource.Create(connectionString);
        if (mode == "denied")
        {
            try
            {
                await using NpgsqlConnection denied = await data.OpenConnectionAsync();
                return 3;
            }
            catch (PostgresException rejected) when (rejected.SqlState is "28000" or "28P01")
            {
                return 0;
            }
        }
        if (mode is not ("round-trip" or "hold"))
        {
            return 2;
        }

        Environment.SetEnvironmentVariable("CORE_SERVICE_NAME", application);
        Environment.SetEnvironmentVariable("CORE_ENVIRONMENT", environment);
        var journal = new PostgreSqlOperationJournal(new() { Schema = schema });
        var services = new ServiceCollection();
        services.AddCisAdoNetDatabase("Legacy", _ => data, new AdoNetDatabaseOptions
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
        services.AddSingleton<IOperationJournal>(journal);
        services.AddSingleton<ICapabilityAuthorizer, PermitProbe>();
        services.AddSingleton<ICallerContextAccessor, ProbeCaller>();
        services.AddCisOperations();
        services.AddCisOperation(new OperationDefinition<string, string>("Historical", "Legacy", new("historical", 1),
            new ProbeNormalizer(), new ProbeCodec(), _ => new ProbeScope(), new()
            {
                ExecuteCapabilities = ["test.execute"],
                LookupCapabilities = ["test.read"],
                MaintenanceCapabilities = ["test.maintenance"]
            }));
        services.AddCisPostgreSqlOperationRetentionMaintenance();
        await using ServiceProvider provider = services.BuildServiceProvider();
        ILocalTransactionFactory factory = provider.GetRequiredService<ILocalTransactionFactory>();

        var fingerprint = new OperationFingerprint(new("historical", 1), new byte[32]);
        byte[] expected = "original"u8.ToArray();
        var result = new OperationStoredResult(new("historical-result", 1), OperationBusinessDecision.Succeeded, expected);
        var identity = new OperationIdentity(application, environment, scope, "Historical", key);
        if (mode == "hold")
        {
            long gate = long.Parse(args[7], NumberStyles.Integer, CultureInfo.InvariantCulture);
            await using ILocalTransaction admitted = await factory.BeginAsync("Legacy");
            if (!await StageAsync(admitted, journal, identity, fingerprint, result, new()))
            {
                return 9;
            }
            await admitted.Context.UseAdoNetAsync(async (connection, transaction, token) =>
            {
                await using DbCommand wait = connection.CreateCommand();
                wait.Transaction = transaction;
                wait.CommandText = "SELECT pg_advisory_xact_lock(@gate)";
                DbParameter keyParameter = wait.CreateParameter();
                keyParameter.ParameterName = "gate";
                keyParameter.Value = gate;
                wait.Parameters.Add(keyParameter);
                await wait.ExecuteNonQueryAsync(token);
            });
            return (await admitted.CommitAsync()).Outcome == TransactionOutcome.Committed ? 0 : 10;
        }
        if (!await WriteAsync(factory, journal, identity, fingerprint, result, new()))
        {
            return 4;
        }

        await using (ILocalTransaction replay = await factory.BeginAsync("Legacy"))
        {
            OperationClaim duplicate = await journal.TryClaimAsync(replay.Context, identity, fingerprint);
            if (duplicate.Disposition != OperationClaimDisposition.Existing
                || duplicate.Existing?.Result?.Value is not { } retained || !retained.Span.SequenceEqual(expected))
            {
                return 5;
            }
            if ((await replay.CommitAsync()).Outcome != TransactionOutcome.Committed)
            {
                return 6;
            }
        }

        var expiring = new OperationIdentity(application, environment, scope, "Historical", key + "-expired");
        TimeSpan shortBase = TimeSpan.FromTicks(1);
        if (!await WriteAsync(factory, journal, expiring, fingerprint, result, new(shortBase, shortBase)))
        {
            return 7;
        }

        await using AsyncServiceScope lease = provider.CreateAsyncScope();
        IOperationRetentionMaintenance maintenance = lease.ServiceProvider.GetRequiredService<IOperationRetentionMaintenance>();
        OperationMaintenanceResult cleanup = await maintenance.RunAsync(new("Historical", scope));
        return cleanup.ConfirmedRowsDeleted == 1 ? 0 : 8;
    }

    private static async Task<bool> WriteAsync(ILocalTransactionFactory factory, PostgreSqlOperationJournal journal,
        OperationIdentity identity, OperationFingerprint fingerprint, OperationStoredResult result, OperationRetentionPolicy retention)
    {
        await using ILocalTransaction owner = await factory.BeginAsync("Legacy");
        return await StageAsync(owner, journal, identity, fingerprint, result, retention)
            && (await owner.CommitAsync()).Outcome == TransactionOutcome.Committed;
    }

    private static async Task<bool> StageAsync(ILocalTransaction owner, PostgreSqlOperationJournal journal,
        OperationIdentity identity, OperationFingerprint fingerprint, OperationStoredResult result, OperationRetentionPolicy retention)
    {
        if ((await journal.TryClaimAsync(owner.Context, identity, fingerprint)).Disposition != OperationClaimDisposition.Acquired)
        {
            return false;
        }
        await journal.WriteCompletedAsync(owner.Context, identity, fingerprint, result, retention);
        return true;
    }

    private sealed class PermitProbe : ICapabilityAuthorizer
    {
        public ValueTask<AuthorizationDecision> AuthorizeAsync(IReadOnlyList<string> capabilities, CapabilityTarget target,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow);
    }

    private sealed class ProbeCaller : ICallerContextAccessor
    {
        public CallerContext? Current => null;
    }

    private sealed class ProbeScope : IOperationScopeResolver
    {
        public ValueTask<OperationScope> ResolveAsync(string operationName, string requestedScope, CallerContext? caller,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new OperationScope(requestedScope, "fixture", requestedScope));
    }

    private sealed class ProbeNormalizer : IOperationRequestNormalizer<string>
    {
        public NormalizedOperationInput<string> Normalize(string input, OperationScope scope) =>
            new(input, [new(new("historical", 1), OperationCanonicalValue.Text(input))]);
    }

    private sealed class ProbeCodec : IOperationResultCodec<string>
    {
        public OperationContract CurrentContract { get; } = new("historical-result", 1);

        public IReadOnlyList<OperationContract> ReadableContracts => [CurrentContract];

        public byte[] Encode(string? value) => System.Text.Encoding.UTF8.GetBytes(value ?? "");

        public bool TryDecode(OperationContract contract, ReadOnlyMemory<byte> value, out string? decoded)
        {
            decoded = System.Text.Encoding.UTF8.GetString(value.Span);
            return contract == CurrentContract;
        }
    }
}
