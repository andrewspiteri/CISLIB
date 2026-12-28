using System.Data.Common;
using System.Globalization;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Scheduler;

public sealed record ManagementSchedulerDataResponse<T>(int Status, T? Value = null, string? Code = null, bool HasMore = false)
    where T : class;

internal sealed partial class ManagementSchedulerService
{
    internal Task<ManagementSchedulerDataResponse<ManagementSchedulerRunDetail>> ReadRunAsync(string applicationId,
        string runId, CancellationToken token)
        => ReadSchedulerHistoryAsync<ManagementSchedulerRunDetail>(async context =>
        {
            ManagementSchedulerRunDetail? value = await store.ReadSchedulerRunDetailAsync(context, applicationId,
                runId, options.Scheduler!, token);
            if (value is null || !await RunReadable(value.Run, token))
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            bool captured = await CanReadCapturedRun(value.Run, token);
            bool expired = SchedulerAttemptDetailExpired(value);
            IReadOnlyList<ManagementSchedulerAttempt> attempts = expired ? []
                : captured ? value.Attempts : value.Attempts.Select(RedactAttemptResult).ToArray();
            return new(200, new ManagementSchedulerRunDetail(await ProjectRun(value.Run, token), attempts,
                !captured ? "redacted" : expired ? "unavailable" : value.Capsule is not null ? "allowed" : value.CapturedContentAccess,
                captured && !expired ? value.Capsule : null, expired ? null : value.NextAttemptCursor)
            {
                OriginalEffectProvenance = value.OriginalEffectProvenance
            });
        }, token);

    internal Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerRun>>> ReadRunsAsync(string applicationId,
        ManagementSchedulerHistoryQuery query, string? after, int take, CancellationToken token)
        => ReadSchedulerHistoryAsync<IReadOnlyList<ManagementSchedulerRun>>(async context =>
        {
            ManagementSchedulerWire.EncodeRequest(query, options.Scheduler!.WireLimits);
            bool selector = query.TaskId is { } task
                ? await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.TaskResource,
                    SchedulerAuthority.Resource(applicationId, task), token)
                : query.EventId is not null
                    ? await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.TriggerResource,
                        SchedulerAuthority.Resource(query.TriggerApplicationId!, query.TriggerId!), token)
                    : await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.JobResource,
                        SchedulerAuthority.JobResourceId(applicationId, query.ExecutionScope!, query.JobId!), token);
            if (!selector)
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            var visible = new List<ManagementSchedulerRun>();
            int remaining = options.Scheduler.WireLimits.MaximumBodyBytes - 8192;
            string? position = after;
            int scanned = 0;
            while (true)
            {
                IReadOnlyList<ManagementSchedulerRun> rows = await store.ReadSchedulerRunsAsync(context, applicationId,
                    query, position, 128, options.Scheduler, token);
                foreach (ManagementSchedulerRun row in rows)
                {
                    position = row.RunId;
                    if (++scanned > 100_000)
                    {
                        return new(503, Code: "management.scheduler.read_bound_exceeded");
                    }
                    if (!await RunReadable(row, token))
                    {
                        continue;
                    }
                    ManagementSchedulerRun disclosed = await ProjectRun(row, token);
                    int bytes = ManagementSchedulerWire.EncodeResponse(disclosed, options.Scheduler.WireLimits).Length + 32;
                    if (visible.Count >= take || bytes > remaining)
                    {
                        return visible.Count == 0 ? new(503, Code: "management.scheduler.response_too_large")
                            : new(200, visible.AsReadOnly(), HasMore: true);
                    }
                    remaining -= bytes;
                    visible.Add(disclosed);
                }
                if (rows.Count < 128)
                {
                    return new(200, visible.AsReadOnly());
                }
            }
        }, token);

    internal Task<ManagementSchedulerDataResponse<IReadOnlyList<ManagementSchedulerAttempt>>> ReadAttemptsAsync(
        string applicationId, string runId, string? after, int take, CancellationToken token)
        => ReadSchedulerHistoryAsync<IReadOnlyList<ManagementSchedulerAttempt>>(async context =>
        {
            ManagementSchedulerRunDetail? detail = await store.ReadSchedulerRunDetailAsync(context, applicationId,
                runId, options.Scheduler!, token);
            if (detail is null || !await RunReadable(detail.Run, token))
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            if (SchedulerAttemptDetailExpired(detail))
            {
                return new(410, Code: "management.scheduler.history_expired");
            }
            IReadOnlyList<ManagementSchedulerAttempt> rows = await store.ReadSchedulerAttemptsAsync(context, applicationId,
                runId, after, take + 1, options.Scheduler!, token);
            bool captured = await CanReadCapturedRun(detail.Run, token);
            var visible = new List<ManagementSchedulerAttempt>();
            int remaining = options.Scheduler!.WireLimits.MaximumBodyBytes - 8192;
            foreach (ManagementSchedulerAttempt row in rows)
            {
                ManagementSchedulerAttempt disclosed = captured ? row : RedactAttemptResult(row);
                int bytes = ManagementSchedulerWire.EncodeResponse(disclosed, options.Scheduler.WireLimits).Length + 32;
                if (visible.Count >= take || bytes > remaining)
                {
                    return visible.Count == 0 ? new(503, Code: "management.scheduler.response_too_large")
                        : new(200, visible.AsReadOnly(), HasMore: true);
                }
                remaining -= bytes;
                visible.Add(disclosed);
            }
            return new(200, visible.AsReadOnly());
        }, token);

    // Status access is not permission to disclose a registered business result payload.
    // Reuse the existing exact Run/Task captured-content grant; no new grant is introduced.
    private async Task<bool> CanReadCapturedRun(ManagementSchedulerRun run, CancellationToken token)
        => await Allowed(SchedulerAuthority.RunCapturedRead, SchedulerAuthority.RunResource,
            SchedulerAuthority.Resource(run.ApplicationId, run.RunId), token)
            || await Allowed(SchedulerAuthority.RunCapturedRead, SchedulerAuthority.TaskResource,
                SchedulerAuthority.Resource(run.ApplicationId, run.TaskId), token);

    private static ManagementSchedulerAttempt RedactAttemptResult(ManagementSchedulerAttempt attempt)
        => attempt with
        {
            SummaryJson = null
        };

    // The store supplies one coherent complete internal snapshot, before public byte paging.
    // A smaller retained set therefore means cleanup has already expired some real history,
    // even while a bounded cleanup batch still owns the remaining physical detail/capsule.
    private static bool SchedulerAttemptDetailExpired(ManagementSchedulerRunDetail detail)
        => long.Parse(detail.Run.AttemptCount, CultureInfo.InvariantCulture) > detail.Attempts.Count;

    internal Task<ManagementSchedulerDataResponse<ManagementSchedulerEvent>> ReadEventAsync(string applicationId,
        string triggerId, string eventId, CancellationToken token)
        => ReadSchedulerHistoryAsync<ManagementSchedulerEvent>(async context =>
        {
            if (!await Allowed(SchedulerAuthority.EventRead, SchedulerAuthority.TriggerResource,
                SchedulerAuthority.Resource(applicationId, triggerId), token))
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            ManagementSchedulerEvent? value = await store.ReadSchedulerEventAsync(context, applicationId, triggerId,
                eventId, options.Scheduler!, token);
            if (value is null || !await Allowed(SchedulerAuthority.EventRead, SchedulerAuthority.TriggerResource,
                SchedulerAuthority.Resource(applicationId, triggerId), token))
            {
                return new(404, Code: "management.scheduler.not_found");
            }
            bool payload = await Allowed(SchedulerAuthority.EventPayloadRead, SchedulerAuthority.TriggerResource,
                SchedulerAuthority.Resource(applicationId, triggerId), token);
            return new(200, payload ? value : value with
            {
                PayloadAccess = "redacted",
                PayloadJson = null,
                SourceSettings = null
            });
        }, token);

    private async Task<bool> RunReadable(ManagementSchedulerRun run, CancellationToken token)
        => await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.RunResource,
            SchedulerAuthority.Resource(run.ApplicationId, run.RunId), token)
            || await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.TaskResource,
                SchedulerAuthority.Resource(run.ApplicationId, run.TaskId), token)
            || await Allowed(SchedulerAuthority.RunRead, SchedulerAuthority.JobResource,
                SchedulerAuthority.JobResourceId(run.ApplicationId, run.Job.ExecutionScope, run.Job.DefinitionId), token);

    private async Task<ManagementSchedulerDataResponse<T>> ReadSchedulerHistoryAsync<T>(
        Func<ILocalTransactionContext, Task<ManagementSchedulerDataResponse<T>>> read, CancellationToken token) where T : class
    {
        if (options.Scheduler is null)
        {
            return new(503, Code: "management.scheduler.unselected");
        }
        try
        {
            await using ILocalTransaction owner = await transactions.BeginAsync("management", token);
            _ = await authority.ReadAsync(owner.Context, false, token);
            ManagementSchedulerDataResponse<T> value = await read(owner.Context);
            TransactionCompletion completion = await owner.RollbackAsync();
            if (completion.CleanupErrors.Count != 0)
            {
                authority.MarkUnavailable();
                return new(503, Code: "management.scheduler.unavailable");
            }
            return value;
        }
        catch (DbException)
        {
            authority.MarkUnavailable();
            return new(503, Code: "management.scheduler.unavailable");
        }
        catch (ManagementBackendException error)
        {
            return new(503, Code: error.Code);
        }
    }
}
