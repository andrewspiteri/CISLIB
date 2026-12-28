using System.Security.Cryptography;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Backends;

internal sealed partial class PostgreSqlManagementBackend
{
    public Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTrigger>>> ReadAvailableSchedulerTriggersAsync(
        string consumerApplicationId, string? after, int take, CancellationToken token = default)
        => ReadAvailableSchedulerObjects<ManagementSchedulerTrigger>(consumerApplicationId, after, take, false,
            async candidate =>
            {
                ManagementStoreResult<ManagementSchedulerTrigger> result = await store.ReadSchedulerTriggerAsync(
                    candidate.ApplicationId, candidate.TriggerId!, token);
                return result.IsKnownCommitted && result.Value is { } trigger
                    ? result with
                    {
                        Value = await scheduler!.ProjectTrigger(trigger, token)
                    } : result;
            }, token);

    public Task<ManagementStoreResult<IReadOnlyList<ManagementSchedulerTriggerProviderChoice>>> ReadAvailableSchedulerTriggerProvidersAsync(
        string consumerApplicationId, string? after, int take, CancellationToken token = default)
        => ReadAvailableSchedulerObjects<ManagementSchedulerTriggerProviderChoice>(consumerApplicationId, after, take, true,
            async candidate =>
            {
                ManagementStoreResult<ManagementCapabilityDefinition> result = await store.ReadSchedulerDefinitionAsync(
                    candidate.ApplicationId, candidate.Provider!, token);
                if (!result.IsKnownCommitted || result.Value is not { } definition)
                {
                    return new ManagementStoreResult<ManagementSchedulerTriggerProviderChoice>(null,
                        result.Code ?? "management.scheduler.unavailable", result.AttemptCompletion, false);
                }
                string digest = AvailableSchedulerProviderDigest(definition, SchedulerWireLimits);
                if (digest != candidate.Digest || definition.Key != candidate.Provider)
                {
                    return Refused<ManagementSchedulerTriggerProviderChoice>("management.scheduler.definition_integrity");
                }
                return new(new(candidate.ApplicationId, definition), null, result.AttemptCompletion, true);
            }, token);

    internal static string AvailableSchedulerProviderDigest(ManagementCapabilityDefinition definition, ManagementSchedulerWireLimits limits)
        => Convert.ToHexStringLower(SHA256.HashData(ManagementSchedulerWire.EncodeResponse(definition, limits)));

    private async Task<ManagementStoreResult<IReadOnlyList<T>>> ReadAvailableSchedulerObjects<T>(string consumerApplicationId,
        string? after, int take, bool provider,
        Func<PostgreSqlManagementStore.AvailableSchedulerCandidate, Task<ManagementStoreResult<T>>> read,
        CancellationToken token) where T : class
    {
        if (!SchedulerSelected || scheduler is null)
        {
            return Refused<IReadOnlyList<T>>("management.scheduler.unselected");
        }
        if (take is < 1 or > ManagementSchedulerLimits.MaximumPageSize || !ManagementWire.IsUuid(consumerApplicationId)
            || !PostgreSqlManagementStore.TryAvailableSchedulerPosition(after, provider, out _, out _))
        {
            throw new ArgumentException("Retain the exact bounded published Scheduler page position.");
        }
        if (!await scheduler.Allowed(SchedulerAuthority.DefinitionsRead, "management.application", consumerApplicationId, token))
        {
            return Refused<IReadOnlyList<T>>("management.scheduler.not_found");
        }
        ManagementStoreResult<ManagementApplication> consumer = await store.ReadApplicationAsync(consumerApplicationId, token);
        if (!consumer.IsKnownCommitted || consumer.Value is null)
        {
            return new(default, consumer.Code ?? "management.scheduler.unavailable", consumer.AttemptCompletion, false);
        }
        var visible = new List<T>();
        int maximumItems = Math.Min(take, SchedulerWireLimits.MaximumPageSize);
        int remaining = SchedulerWireLimits.MaximumBodyBytes - 4096;
        string? position = after;
        int scanned = 0;
        while (true)
        {
            ManagementStoreResult<IReadOnlyList<PostgreSqlManagementStore.AvailableSchedulerCandidate>> candidates =
                await store.ReadAvailableSchedulerCandidatesAsync(consumer.Value.Environment, position, 128, provider, token);
            if (!candidates.IsKnownCommitted || candidates.Value is null)
            {
                return new(default, candidates.Code ?? "management.scheduler.unavailable", candidates.AttemptCompletion, false);
            }
            bool more = false;
            foreach (PostgreSqlManagementStore.AvailableSchedulerCandidate candidate in candidates.Value)
            {
                position = candidate.Position;
                if (++scanned > 100_000)
                {
                    return Refused<IReadOnlyList<T>>("management.scheduler.read_bound_exceeded");
                }
                string capability = provider ? SchedulerAuthority.DefinitionsRead : SchedulerAuthority.TriggerRead;
                string resourceType = provider ? "management.application" : SchedulerAuthority.TriggerResource;
                string resource = provider ? candidate.ApplicationId : SchedulerAuthority.Resource(candidate.ApplicationId, candidate.TriggerId!);
                if (!await scheduler.Allowed(capability, resourceType, resource, token))
                {
                    continue;
                }
                ManagementStoreResult<T> item = await read(candidate);
                if (!item.IsKnownCommitted || item.Value is null)
                {
                    return new(default, item.Code ?? "management.scheduler.unavailable", item.AttemptCompletion, false);
                }
                if (!await scheduler.Allowed(capability, resourceType, resource, token))
                {
                    continue;
                }
                int bytes = ManagementSchedulerWire.EncodeResponse(item.Value, SchedulerWireLimits).Length + 32;
                if (visible.Count >= maximumItems || bytes > remaining)
                {
                    if (visible.Count == 0)
                    {
                        return Refused<IReadOnlyList<T>>("management.scheduler.response_too_large");
                    }
                    more = true;
                    break;
                }
                visible.Add(item.Value);
                remaining -= bytes;
            }
            if (more || !candidates.HasMore)
            {
                if (!await scheduler.Allowed(SchedulerAuthority.DefinitionsRead, "management.application", consumerApplicationId, token))
                {
                    return Refused<IReadOnlyList<T>>("management.scheduler.not_found");
                }
                return new(visible.AsReadOnly(), null, candidates.AttemptCompletion, true, HasMore: more);
            }
            if (candidates.Value.Count == 0)
            {
                return Refused<IReadOnlyList<T>>("management.scheduler.unavailable");
            }
        }
    }
}
