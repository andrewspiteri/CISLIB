using System.Globalization;
using System.Text.Json;
using CIS.Operations;
using CIS.Operations.Hosting;

namespace CIS.Examples.CountryData.Coordination;

/// <summary>One app-owned durable prefix receipt in the existing Operations journal, not a new checkpoint store.</summary>
public sealed record CustomerDormancyCheckpoint(string RunId, string OriginalAttemptId, string OriginalKey,
    string PartitionId, DateOnly InactiveBefore, string Cursor, int ChangedCustomers);

public static class CountryDormancyOperations
{
    /// <summary>The resolver must bind the actual independently authorized Job resource; input text grants no authority.</summary>
    public static OperationDefinition<CustomerDormancyInput, CustomerDormancyResult> Original(
        Func<IServiceProvider, IOperationScopeResolver> resolver)
        => new(CountryMaintenanceJobs.CustomerJob, CountryMaintenanceJobs.Database, new("country.customer-dormancy.input", 1),
            new InputNormalizer(), new ResultCodec(), resolver, Permissions());

    public static OperationDefinition<CustomerDormancyInput, CustomerDormancyCheckpoint> Prefix(
        Func<IServiceProvider, IOperationScopeResolver> resolver)
        => new(CountryScheduler.CheckpointOperation, CountryMaintenanceJobs.Database, new("country.customer-dormancy.input", 1),
            new InputNormalizer(), new CheckpointCodec(), resolver, Permissions());

    private static OperationDefinitionOptions Permissions() => new()
    {
        ExecuteCapabilities = ["customer.mark.dormant", "customer.dormancy.read"],
        LookupCapabilities = ["customer.dormancy.read"]
    };

    private sealed class InputNormalizer : IOperationRequestNormalizer<CustomerDormancyInput>
    {
        public NormalizedOperationInput<CustomerDormancyInput> Normalize(CustomerDormancyInput input, OperationScope scope)
        {
            _ = new CustomerDormancyCodec().Encode(input);
            if (scope.ResourceIdentifier != input.PartitionId)
            {
                throw new ArgumentException("The native scope resolver must bind this complete customer partition.");
            }
            return new(new(input.PartitionId, input.InactiveBefore), [new(new("country.customer-dormancy.input", 1),
                OperationCanonicalValue.Sequence([OperationCanonicalValue.Text(scope.Scope), OperationCanonicalValue.Text(scope.ResourceIdentifier),
                    OperationCanonicalValue.Text(input.InactiveBefore.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))]))]);
        }
    }

    public sealed class ResultCodec : IOperationResultCodec<CustomerDormancyResult>
    {
        public OperationContract CurrentContract { get; } = new(CountryScheduler.ResultContract.Name, CountryScheduler.ResultContract.Version);
        public IReadOnlyList<OperationContract> ReadableContracts => [CurrentContract];
        public byte[] Encode(CustomerDormancyResult? value)
            => value is { ChangedCustomers: >= 0 } ? JsonSerializer.SerializeToUtf8Bytes(value)
                : throw new ArgumentException("Retain a finite nonnegative original result.");
        public bool TryDecode(OperationContract contract, ReadOnlyMemory<byte> value, out CustomerDormancyResult? decoded)
        {
            decoded = null;
            if (contract != CurrentContract || value.Length > 4096)
            {
                return false;
            }
            try
            {
                decoded = JsonSerializer.Deserialize<CustomerDormancyResult>(value.Span);
                return decoded is { ChangedCustomers: >= 0 };
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }

    public sealed class CheckpointCodec : IOperationResultCodec<CustomerDormancyCheckpoint>
    {
        public OperationContract CurrentContract { get; } = new(CountryScheduler.CheckpointContract.Name, CountryScheduler.CheckpointContract.Version);
        public IReadOnlyList<OperationContract> ReadableContracts => [CurrentContract];
        public byte[] Encode(CustomerDormancyCheckpoint? value)
        {
            if (value is null || !Guid.TryParseExact(value.RunId, "D", out _) || !Guid.TryParseExact(value.OriginalAttemptId, "D", out _)
                || value.OriginalKey != value.RunId || value.ChangedCustomers < 0 || value.Cursor is not { Length: >= 1 and <= 128 })
            {
                throw new ArgumentException("Retain one bounded actual guarded prefix and its original run/attempt.");
            }
            _ = new CustomerDormancyCodec().Encode(new(value.PartitionId, value.InactiveBefore));
            return JsonSerializer.SerializeToUtf8Bytes(value);
        }
        public bool TryDecode(OperationContract contract, ReadOnlyMemory<byte> value, out CustomerDormancyCheckpoint? decoded)
        {
            decoded = null;
            if (contract != CurrentContract || value.Length > 4096)
            {
                return false;
            }
            try
            {
                CustomerDormancyCheckpoint? candidate = JsonSerializer.Deserialize<CustomerDormancyCheckpoint>(value.Span);
                _ = Encode(candidate);
                decoded = candidate;
                return true;
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                return false;
            }
        }
    }
}
